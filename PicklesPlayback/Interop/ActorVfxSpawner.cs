using System;
using System.Runtime.InteropServices;
using System.Text;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Interop;

// The game functions VFXEditor plays effects with (github.com/0ceal0t/Dalamud-VFXEditor, VFXEditor/Interop/Constants.cs
// and Spawn/VfxSpawn.cs): ActorVfxCreate(path, caster, target, -1, 0, 0, 0) returns the effect; ActorVfxRemove(effect, 1)
// takes it off. That remove is the first entry of the effect's vtable, so the game's own removals go through it too (checked
// for each effect at spawn). It is hooked only to learn when the game removed one itself; the hook calls the original first and
// is never turned off until unload.
internal sealed unsafe class ActorVfxSpawner : IVfxSpawner
{
    internal const string ActorVfxCreateSig =
        "40 53 55 56 57 48 81 EC ?? ?? ?? ?? 0F 29 B4 24 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 0F B6 AC 24 ?? ?? ?? ?? 0F 28 F3 49 8B F8";
    internal const string ActorVfxRemoveSig = "0F 11 48 10 48 8D 05";

    private delegate nint ActorVfxRemoveDelegate(nint vfx, byte a2);

    private readonly ISigScanner scanner;
    private readonly IGameInteropProvider interop;
    private readonly IObjectTable objects;
    private readonly ILogSink log;
    private readonly VfxTracker tracker = new();
    private delegate* unmanaged<byte*, nint, nint, float, byte, ushort, byte, nint> create;
    private nint removeAddress;
    private Hook<ActorVfxRemoveDelegate>? hook;
    private bool tried, ready;

    public ActorVfxSpawner(ISigScanner scanner, IGameInteropProvider interop, IObjectTable objects, ILogSink log)
    {
        this.scanner = scanner;
        this.interop = interop;
        this.objects = objects;
        this.log = log;
    }

    public bool Unavailable { get; private set; }

    public int Epoch => tracker.Epoch;

    public int Tracked => tracker.Count;

    public bool EnsureReady()
    {
        if (ready) return true;
        if (tried) return false;
        tried = true;
        try
        {
            nint c = scanner.ScanText(ActorVfxCreateSig);
            nint t = scanner.ScanText(ActorVfxRemoveSig) + 7;
            nint r = Marshal.ReadIntPtr(t + Marshal.ReadInt32(t) + 4);
            if (!InText(c) || !InText(r)) throw new InvalidOperationException("an address is outside the game's code");
            create = (delegate* unmanaged<byte*, nint, nint, float, byte, ushort, byte, nint>)c;
            removeAddress = r;
            hook = interop.HookFromAddress<ActorVfxRemoveDelegate>(r, OnRemove);   // stored before it can run
            hook.Enable();   // before any spawn, so no effect of ours is removed unseen
            ready = true;
            log.Debug("[Pickles] Effect try: the game's effect functions are ready.");
            return true;
        }
        catch (Exception e)
        {
            Unavailable = true;
            hook?.Dispose();   // the field stays set: a detour still in flight calls OriginalDisposeSafe
            create = null;
            removeAddress = 0;
            log.Warning("[Pickles] Trying effects is unavailable: the game functions it needs weren't found (" + LogText.Describe(e) + ").");
            return false;
        }
    }

    // ScanText answers with the game's own addresses, but TextSectionBase is the start of the *search area*: a copy of the
    // game when the scanner searches one, as Dalamud's does. So the game's code range comes from the module's base.
    private bool InText(nint a) => InGameText(a, scanner.Module.BaseAddress, scanner.TextSectionOffset, scanner.TextSectionSize);

    /// <summary>Whether <paramref name="a"/> lies in the game's own .text section (never the scanner's copy of it).</summary>
    internal static bool InGameText(nint a, nint moduleBase, long textOffset, int textSize)
    {
        nint start = (nint)(moduleBase + textOffset);
        return a != 0 && a >= start && a < start + textSize;
    }

    public bool Spawn(string gamePath, PlayerStamp stamp)
    {
        if (!ready || create == null) return false;
        var me = objects.LocalPlayer;
        if (me == null || me.Address != stamp.Address || me.EntityId != stamp.EntityId || stamp.Epoch != tracker.Epoch) return false;
        try
        {
            var bytes = Encoding.UTF8.GetBytes(gamePath + "\0");
            nint vfx;
            fixed (byte* p = bytes) vfx = create(p, me.Address, me.Address, -1f, 0, 0, 0);
            if (vfx == 0) return false;
            bool verified = **(nint**)vfx == removeAddress;
            tracker.Add(vfx, stamp, verified);
            if (!verified) log.Info("[Pickles] Effect try: this effect's remove isn't the hooked one; it will be forgotten at a redraw.");
            return true;
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Effect try: spawning failed (" + e.GetType().Name + ").");
            return false;
        }
    }

    public (int Removed, int Forgotten) RemoveAll(PlayerStamp now)
    {
        var (remove, forgotten) = tracker.Take(now);   // emptied first: the detour, re-entered below, finds nothing
        int removed = 0;
        if (!ready) return (0, forgotten + remove.Count);
        foreach (var vfx in remove)
        {
            try
            {
                ((delegate* unmanaged<nint, byte, nint>)removeAddress)(vfx, 1);
                removed++;
            }
            catch (Exception e) { log.Debug("[Pickles] Effect try: removing failed (" + e.GetType().Name + ")."); }
        }
        return (removed, forgotten);
    }

    public int ForgetAll() => tracker.Forget();

    public int ForgetUnverified() => tracker.ForgetUnverified();

    // The game removed an effect (any effect: most aren't ours). Original first, so the game's removal always happens.
    private nint OnRemove(nint vfx, byte a2)
    {
        var r = hook!.OriginalDisposeSafe(vfx, a2);
        try { tracker.Removed(vfx); }
        catch (Exception) { }
        return r;
    }

    public void Dispose()
    {
        // the effects were removed (or forgotten) by the caller already; what remains is only forgotten
        tracker.Forget();
        hook?.Dispose();
    }
}
