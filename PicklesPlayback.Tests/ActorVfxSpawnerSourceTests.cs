using PicklesPlayback.Interop;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The game spawner can't run outside the game: its bookkeeping is tested, its native rules are pinned in the source.</summary>
public class ActorVfxSpawnerSourceTests
{
    private static string Source() => File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "Interop", "ActorVfxSpawner.cs"));

    private static string Body(string src, string start, string end)
    {
        int s = Needle.At(src, start);
        return src[s..Needle.At(src, end, s)];
    }

    [Fact] // [EDGE-cue-gates-try-effects-54][EDGE-cue-gates-try-effects-36]
    public void Tracker_TakeEmptiesFirst_ReentrantRemoveIsHarmless_OtherStampsForgotten()
    {
        var t = new VfxTracker();
        var me = new PlayerStamp(0, 0x10, 7);
        t.Add(1, me);
        t.Add(2, me);
        t.Add(3, me with { Address = 0x20 });
        t.Removed(2);   // the game took one off itself
        var (remove, forgotten) = t.Take(me);
        Assert.Equal(new nint[] { 1 }, remove);
        Assert.Equal(1, forgotten);
        Assert.Equal(0, t.Count);
        t.Removed(1);   // the detour, re-entered by our own remove: nothing left, no throw
        Assert.Equal(0, t.Count);
        t.Add(4, me);
        Assert.Equal(1, t.Forget());
        Assert.Equal(1, t.Epoch);
        t.Add(5, me);   // an old epoch's stamp is never removed
        Assert.Empty(t.Take(me with { Epoch = 0 }).Remove);
    }

    [Fact] // [EDGE-cue-issues-9]
    public void Tracker_ForgetUnverified_KeepsTheRestAndTheEpoch()
    {
        var t = new VfxTracker();
        var me = new PlayerStamp(0, 0x10, 7);
        t.Add(1, me);
        t.Add(2, me, verified: false);
        t.Add(3, me, verified: false);
        t.Removed(3);
        t.Add(3, me);   // the address used again, by one that is
        Assert.Equal(1, t.ForgetUnverified());
        Assert.Equal(0, t.Epoch);
        Assert.Equal(new nint[] { 1, 3 }, t.Take(me).Remove.Order());
    }

    [Fact] // [EDGE-cue-issues-9]
    public void Spawn_ChecksVtableSlot()
    {
        var spawn = Body(Source(), "public bool Spawn(", "public (int Removed, int Forgotten) RemoveAll(");
        Assert.True(Needle.At(spawn, "if (vfx == 0) return false;") < Needle.At(spawn, "**(nint**)vfx == removeAddress"));
        Assert.Contains("tracker.Add(vfx, stamp, verified);", spawn);
    }

    [Fact] // [EDGE-cue-gates-try-effects-35]
    public void Scan_InATryCatch_AddressesCheckedAgainstText_UnavailableOnFailure()
    {
        var src = Source();
        Assert.Contains("ActorVfxCreateSig", src);
        Assert.Contains("\"0F 11 48 10 48 8D 05\"", src);
        var ready = Body(src, "public bool EnsureReady()", "private bool InText(");
        Assert.True(Needle.At(ready, "try") < Needle.At(ready, "scanner.ScanText(ActorVfxCreateSig)"));
        Assert.Contains("if (!InText(c) || !InText(r)) throw", ready);
        Assert.Contains("catch (Exception e)", ready);
        Assert.Contains("Unavailable = true;", ready);
        Assert.Contains("InGameText(a, scanner.Module.BaseAddress, scanner.TextSectionOffset, scanner.TextSectionSize)", src);
        Assert.DoesNotContain("TextSectionBase", src.Replace("// ScanText answers with the game's own addresses, but TextSectionBase", ""));
    }

    [Fact] // [EDGE-cue-gates-try-effects-55][EDGE-cue-gates-try-effects-64]
    public void Hook_StoredThenEnabledBeforeAnySpawn_NeverToggled_DetourCallsOriginalFirst()
    {
        var src = Source();
        var ready = Body(src, "public bool EnsureReady()", "private bool InText(");
        Assert.True(Needle.At(ready, "hook = interop.HookFromAddress") < Needle.At(ready, "hook.Enable();")
                    && Needle.At(ready, "hook.Enable();") < Needle.At(ready, "ready = true;"));
        Assert.DoesNotContain(".Disable()", src);
        Assert.Equal(1, src.Split(".Enable()").Length - 1);
        var spawn = Body(src, "public bool Spawn(", "public (int Removed, int Forgotten) RemoveAll(");
        Assert.Contains("if (!ready", spawn);
        var detour = Body(src, "private nint OnRemove(", "public void Dispose()");
        Assert.True(Needle.At(detour, "OriginalDisposeSafe(vfx, a2)") < Needle.At(detour, "tracker.Removed(vfx)"));
        Assert.Contains("catch (Exception) { }", detour);
        var remove = Body(src, "public (int Removed, int Forgotten) RemoveAll(", "public int ForgetAll()");
        Assert.True(Needle.At(remove, "tracker.Take(now)") < Needle.At(remove, "foreach"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-35] regression, in game 2026-12-22: "not available with this game version" on every try
    public void InGameText_UsesTheModuleNotTheScannersCopy()
    {
        // Dalamud's scanner searches a copy: ScanText answers with the game's own addresses, TextSectionBase with the copy's.
        nint module = unchecked((nint)0x7FF6_0000_0000L), copy = unchecked((nint)0x1F0_0000_0000L);
        const long textOffset = 0x1000;
        const int textSize = 0x2000000;
        nint found = (nint)(module + textOffset + 0x8592B0 - 0x1000);   // ActorVfxCreate, as ScanText returns it
        Assert.True(ActorVfxSpawner.InGameText(found, module, textOffset, textSize));
        Assert.False(ActorVfxSpawner.InGameText((nint)(copy + textOffset + 0x10), module, textOffset, textSize));   // inside the copy only
        Assert.False(ActorVfxSpawner.InGameText(0, module, textOffset, textSize));
        Assert.False(ActorVfxSpawner.InGameText((nint)(module + textOffset + textSize), module, textOffset, textSize));   // one past the end
        Assert.True(ActorVfxSpawner.InGameText((nint)(module + textOffset), module, textOffset, textSize));
    }
}
