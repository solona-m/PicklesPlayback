using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Sound;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using GameObjectStruct = FFXIVClientStructs.FFXIV.Client.Game.Object.GameObject;

namespace PicklesPlayback.Interop;

// Based on Suterusu's experimental music code for PlayerSync, which builds on Penumbra's sound hook by Ottermandias.
// Penumbra: Interop/Hooks/Animation/ApricotListenerSoundPlay.cs (ApricotListenerSoundPlayCaller) and
// Interop/VolatileOffsets.cs. The signatures and field offsets below are taken from those sources; the code is our own.
// docs/design/song-swap.md explains the swap.

/// <summary>
/// The game side of the song swap: two hooks (the AVFX sound emitter's cue-play and its destructor) feed a
/// <see cref="SongEmitterRegistry"/> with the local player's bpm*.scd emitters, and the raw emitter fields are read and
/// written here. No hook exists until the setting is first turned on; detours never throw and always call the original.
/// </summary>
internal sealed unsafe class GameSongEmitter : ISongEmitter, IEmitterMemory
{
    // Emitter layout (Penumbra's VolatileOffsets and the shared code). The signatures below contain these offsets, so a
    // patch that moves one makes the scan fail (Unavailable, the swap redraws) instead of writing the wrong field.
    private const int InstanceOffset = 0x1F8;      // the AVFX instance
    private const int DefinitionOffset = 0x238;    // the sound definition (path at +0x38)
    private const int PlayTimeOffset = 0x254;      // the cue timer: negative skips playback
    private const int ClipOffset = 0x300;          // the playing sound, stopped by the destructor
    private const int DefinitionPathOffset = 0x38;
    private const int InstanceFlagsOffset = 0x4A8; // bit 13: the instance has an owner to look up
    private const int InstanceListenerOffset = 0x270;

    // The cue-play function's signature pins 0x254, 0x1F8, 0x4A8, 0x270, 0x238 and the definition's +0x30/+0x38.
    internal const string PlayCueSignature =
        "4C 8B DC 56 48 81 EC ?? ?? ?? ?? F3 0F 10 89 54 02 00 00 0F 57 C0 0F 2F C8 48 8B F1 0F 82 ?? ?? ?? ?? 48 8B 81 F8 01 00 00 "
        + "F3 0F 5C CA F3 0F 11 89 54 02 00 00 0F B7 90 A8 04 00 00 66 C1 EA 0D F6 C2 01 0F 84 ?? ?? ?? ?? 49 89 5B 10 49 89 7B 20 4D 89 63 F0 4D 89 6B E8 4D 89 73 E0 E8 ?? ?? ?? ?? "
        + "48 8B 86 F8 01 00 00 48 8B BE 58 02 00 00 48 8B 98 70 02 00 00 48 8B 86 38 02 00 00 44 8B 60 30 4C 8B 68 38";

    // The destructor's signature pins the clip at 0x300.
    internal const string DestroySignature =
        "40 53 48 83 EC 20 48 8D 05 ?? ?? ?? ?? 48 8B D9 48 89 01 E8 ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 83 B8 90 2B 00 00 00 74 ?? 48 89 7C 24 30 48 8B BB 00 03 00 00";

    private delegate nint PlayCueDelegate(nint emitter, nint context, float elapsed);
    private delegate nint DestroyEmitterDelegate(nint emitter);

    private readonly IGameInteropProvider interop;
    private readonly IClientState clientState;
    private readonly IObjectTable objects;
    private readonly ILogSink log;
    private readonly IClock clock;
    private readonly SongEmitterRegistry registry;
    private readonly DrawObjectWindow drawWindow = new();

    private Hook<PlayCueDelegate>? playCue;
    private Hook<DestroyEmitterDelegate>? destroy;
    private bool scanTried, warned;
    private volatile bool fault;
    private volatile bool capturedOnCurrent;

    // The local player, cached each framework tick for the detours (no object table access off the framework thread).
    private volatile nint player, playerDrawObject, previousDrawObject;
    private uint lastTerritory;
    private bool lastLoggedIn;
    private int lastCount;

    public GameSongEmitter(IGameInteropProvider interop, IClientState clientState, IObjectTable objects, ILogSink log, IClock clock)
    {
        this.interop = interop;
        this.clientState = clientState;
        this.objects = objects;
        this.log = log;
        this.clock = clock;
        registry = new SongEmitterRegistry(this);
    }

    public SongEmitterStatus Status { get; private set; } = SongEmitterStatus.Off;

    public void Update(bool enabled)
    {
        RefreshPlayer();
        if (fault)
        {
            Disable();
            Status = SongEmitterStatus.Unavailable;
            if (!warned) { warned = true; log.Warning("[Pickles] Song swap turned off: its game hook hit an error. Songs switch with a redraw."); }
            return;
        }
        if (!enabled)
        {
            if (Status != SongEmitterStatus.Off) Disable();
            Status = SongEmitterStatus.Off;
            scanTried = false;   // a new try after the setting goes off and on again
            return;
        }
        if (Status == SongEmitterStatus.Ready || scanTried) { LogCount(); return; }
        scanTried = true;
        try
        {
            playCue ??= interop.HookFromSignature<PlayCueDelegate>(PlayCueSignature, OnPlayCue);
            destroy ??= interop.HookFromSignature<DestroyEmitterDelegate>(DestroySignature, OnDestroyEmitter);
            destroy.Enable();
            playCue.Enable();
            Status = SongEmitterStatus.Ready;
            log.Debug("[Pickles] Song swap: the dance sound hooks are ready.");
        }
        catch (Exception e)
        {
            Status = SongEmitterStatus.Unavailable;
            playCue?.Disable();
            destroy?.Disable();
            log.Warning($"[Pickles] Song swap unavailable: the game functions it needs weren't found ({LogText.Describe(e)}). Songs switch with a redraw.");
        }
    }

    public string? CoveredPath(IReadOnlyCollection<string> gamePaths) => Status == SongEmitterStatus.Ready ? registry.CoveredPath(gamePaths) : null;

    public int Recorded(IReadOnlyCollection<string> gamePaths) => registry.Recorded(gamePaths);

    /// <summary>The known emitters, for diagnostics; none while the hooks are off. Reads only.</summary>
    public IReadOnlyList<SongEmitterInfo> Describe() => Status == SongEmitterStatus.Ready ? registry.Describe() : [];

    public bool Hold() => Status == SongEmitterStatus.Ready && registry.Hold();

    public bool Resume() => registry.Resume();

    public bool Started => registry.Started;

    public void Forget() => registry.Forget();

    public void Dispose()
    {
        if (registry.Holding) registry.Resume();
        registry.Clear();
        playCue?.Dispose();   // the fields stay set: a detour still in flight calls OriginalDisposeSafe on a disposed hook
        destroy?.Dispose();
        Status = SongEmitterStatus.Off;
    }

    private void Disable()
    {
        playCue?.Disable();   // no new captures first, then forget them; the destructor hook goes last
        if (registry.Holding) registry.Resume();
        registry.Clear();
        destroy?.Disable();
    }

    private void RefreshPlayer()
    {
        var now = clock.Now;
        bool loggedIn = clientState.IsLoggedIn;
        uint territory = clientState.TerritoryType;
        if (loggedIn != lastLoggedIn || territory != lastTerritory) registry.Clear();
        lastLoggedIn = loggedIn;
        lastTerritory = territory;

        nint address = 0, draw = 0;
        if (loggedIn && objects.LocalPlayer is { } me)
        {
            address = me.Address;
            if (address != 0) draw = (nint)((GameObjectStruct*)address)->DrawObject;
        }
        if (address != player) registry.Prune(address);
        if (draw != playerDrawObject) drawWindow.Changed(playerDrawObject, now);
        if (capturedOnCurrent) { capturedOnCurrent = false; drawWindow.CapturedOnCurrent(); }
        player = address;
        playerDrawObject = draw;
        previousDrawObject = drawWindow.Previous(now);
    }

    private void LogCount()
    {
        int count = registry.Count;
        if ((count == 0) == (lastCount == 0)) { lastCount = count; return; }
        lastCount = count;
        log.Debug(count > 0 ? "[Pickles] Song swap: the dance's song sound is known." : "[Pickles] Song swap: no dance song sound known.");
    }

    // ------------------------------------------------------------------ detours (game threads)

    private nint OnPlayCue(nint address, nint context, float elapsed)
    {
        try
        {
            Capture(address);
        }
        catch
        {
            fault = true;
        }
        return playCue!.OriginalDisposeSafe(address, context, elapsed);
    }

    private void Capture(nint address)
    {
        if (address == 0 || *(float*)(address + PlayTimeOffset) < 0) return;
        nint instance = *(nint*)(address + InstanceOffset);
        if (instance == 0 || (*(ushort*)(instance + InstanceFlagsOffset) & (1 << 13)) == 0) return;
        nint definition = *(nint*)(address + DefinitionOffset);
        if (definition == 0) return;
        byte* pathPtr = *(byte**)(definition + DefinitionPathOffset);
        if (pathPtr == null) return;
        var path = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(pathPtr);
        if (!SongEmitterRules.IsBpmScd(path)) return;   // filter first: no listener call for other sounds

        nint listener = *(nint*)(instance + InstanceListenerOffset);
        if (listener == 0) return;
        nint caster = (*(delegate* unmanaged<nint, nint>**)listener)[1](listener);
        nint listenerDraw = caster == 0 ? ((nint*)listener)[1] : 0;
        nint me = player, draw = playerDrawObject, previous = previousDrawObject;
        if (!SongEmitterRules.IsLocalCaster(caster, listenerDraw, me, draw, previous)) return;
        if (caster == 0 && listenerDraw == draw) capturedOnCurrent = true;
        registry.OnCue(address, System.Text.Encoding.UTF8.GetString(path), me);
    }

    private nint OnDestroyEmitter(nint address)
    {
        try
        {
            registry.OnDestroy(address);
        }
        catch
        {
            fault = true;
        }
        return destroy!.OriginalDisposeSafe(address);
    }

    // ------------------------------------------------------------------ IEmitterMemory

    public float GetPlayTime(nint emitter) => *(float*)(emitter + PlayTimeOffset);

    public void SetPlayTime(nint emitter, float value) => *(float*)(emitter + PlayTimeOffset) = value;

    public nint GetClip(nint emitter) => *(nint*)(emitter + ClipOffset);

    public void ClearClip(nint emitter) => *(nint*)(emitter + ClipOffset) = 0;

    public bool IsClipActive(nint clip) => ((SoundData*)clip)->IsPlaying() || ((SoundData*)clip)->GetIsLoadingSoundResource();

    public void StopClip(nint clip) => ((SoundData*)clip)->Stop(0);
}
