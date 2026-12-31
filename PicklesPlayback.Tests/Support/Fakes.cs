using PicklesPlayback.Emotes;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests.Support;

internal sealed class FakeClock : IClock
{
    public TimeSpan Now { get; set; }
    public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

internal sealed class FakeGameState : IGameState
{
    public bool PlayerPresent { get; set; } = true;
    public bool LoggedIn { get; set; } = true;
}

internal sealed class FakeLog : ILogSink
{
    public List<(string Level, string Text)> Lines { get; } = new();
    public void Debug(string message) => Lines.Add(("Debug", message));
    public void Info(string message) => Lines.Add(("Info", message));
    public void Warning(string message) => Lines.Add(("Warning", message));
    public void Error(string message) => Lines.Add(("Error", message));
}

/// <summary>
/// An in-memory Penumbra: holds per-mod settings, applies set calls to them, records every call, and can be scripted
/// to fail. Option names are matched ordinally, like Penumbra. Writes are temporary: each mod's state before the first
/// one is kept, and RestoreSavedSettings brings it back.
/// </summary>
internal sealed class FakePenumbra : IPenumbraService
{
    public PenumbraStatus NextStatus { get; set; } = PenumbraStatus.Available;
    public PenumbraEvents PendingEvents { get; set; }
    public string? Root { get; set; } = "C:/mods";
    public Dictionary<string, string>? List { get; set; } = new();
    public Dictionary<string, IReadOnlyDictionary<string, (string[] Options, int Type)>?> Available { get; } = new();
    public int Refreshes { get; private set; }

    public void Refresh()
    {
        Refreshes++;
        Status = NextStatus;
    }

    public HashSet<string> EditedMods { get; } = new();

    public List<ModEvent> ModEvents { get; } = new();

    public IReadOnlyList<ModEvent> TakeModEvents()
    {
        var list = ModEvents.ToList();
        ModEvents.Clear();
        return list;
    }

    public IReadOnlyCollection<string> TakeEditedMods()
    {
        var list = EditedMods.ToList();
        EditedMods.Clear();
        return list;
    }

    public PenumbraEvents TakeEvents()
    {
        var e = PendingEvents;
        PendingEvents = PenumbraEvents.None;
        return e;
    }

    public int RootAsks { get; private set; }
    public string? ModDirectory() { RootAsks++; return Root; }

    public IReadOnlyDictionary<string, string>? ModList() => List;

    public IReadOnlyDictionary<string, (string[] Options, int Type)>? AvailableSettings(string modDirectory, string modName)
    {
        Calls.Add($"Available {modDirectory}");
        return Available.TryGetValue(modDirectory, out var a) ? a : null;
    }

    public static readonly Guid Collection = new("11111111-2222-3333-4444-555555555555");

    public PenumbraStatus Status { get; set; } = PenumbraStatus.Available;
    public CollectionLookup Lookup { get; set; } = CollectionLookup.Found(Collection);
    public List<string> Calls { get; } = new();
    public Dictionary<string, ModState?> Mods { get; } = new();
    public Dictionary<string, int> FailSetOption { get; } = new(); // option name -> error code
    public Dictionary<string, int> FailRead { get; } = new();      // mod dir -> error code
    public Dictionary<string, int> FailEnable { get; } = new();    // mod dir -> error code
    public bool RedrawOk { get; set; } = true;
    public int Redraws => Calls.Count(c => c == "Redraw");

    public CollectionLookup PlayerCollection()
    {
        Calls.Add("Collection");
        return Lookup;
    }

    public SettingsRead CurrentSettings(Guid collection, string modDirectory, string modName)
    {
        Calls.Add($"Read {modDirectory}");
        if (FailRead.TryGetValue(modDirectory, out int code)) return new SettingsRead(new IpcResult(code), null);
        return SettingsRead.Of(Mods.TryGetValue(modDirectory, out var s) ? s : null);
    }

    public IpcResult SetModEnabled(Guid collection, string modDirectory, string modName)
    {
        Calls.Add($"Enable {modDirectory}");
        if (FailEnable.TryGetValue(modDirectory, out int code)) return new IpcResult(code);
        savedBefore.TryAdd(modDirectory, Mods.TryGetValue(modDirectory, out var before) ? before : null);
        var cur = Mods.TryGetValue(modDirectory, out var s) && s != null ? s.Selected : new Dictionary<string, IReadOnlyList<string>>();
        Mods[modDirectory] = new ModState(true, cur, Priority: s?.Priority ?? 0);
        return IpcResult.Success;
    }

    public IpcResult SetOption(Guid collection, string modDirectory, string modName, string group, string option)
    {
        Calls.Add($"Set {modDirectory}/{group}={option}");
        if (FailSetOption.TryGetValue(option, out int code)) return new IpcResult(code);
        savedBefore.TryAdd(modDirectory, Mods.TryGetValue(modDirectory, out var before) ? before : null);
        var cur = Mods.TryGetValue(modDirectory, out var s) && s != null
            ? new Dictionary<string, IReadOnlyList<string>>(s.Selected)
            : new Dictionary<string, IReadOnlyList<string>>();
        cur[group] = new[] { option };
        Mods[modDirectory] = new ModState(s?.Enabled ?? false, cur, Priority: s?.Priority ?? 0);
        return IpcResult.Success;
    }

    /// <summary>SetOptions answers with this code for a mod (refused).</summary>
    public Dictionary<string, int> FailSetOptions { get; } = new();
    public Action? OnSetOptions { get; set; }
    /// <summary>The state a mod goes back to when its temporary setting is removed (captured at the first SetOptions).</summary>
    public Dictionary<string, ModState?> SavedMods { get; } = new();
    /// <summary>Whose temporary setting each mod has (SetOptions makes it Cue-cumber's).</summary>
    public Dictionary<string, string> TempSource { get; } = new();
    /// <summary>RemoveOwnTemporary answers this instead of the model for a mod.</summary>
    public Dictionary<string, TempRemoval> RemovalOverride { get; } = new();
    public List<(string Mod, IReadOnlyDictionary<string, IReadOnlyList<string>?> Groups, bool? Enabled)> OptionWrites { get; } = new();

    public IpcResult SetOptions(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled)
    {
        Calls.Add($"SetOptions {modDirectory} " + string.Join(";", groups.Select(g => g.Key + "=" + (g.Value == null ? "<default>" : string.Join(",", g.Value))))
                  + (enabled is { } e ? $" enabled={e}" : ""));
        OptionWrites.Add((modDirectory, groups, enabled));
        OnSetOptions?.Invoke();
        if (FailSetOptions.TryGetValue(modDirectory, out int code)) return new IpcResult(code);
        Mods.TryGetValue(modDirectory, out var s);
        if (!TempSource.ContainsKey(modDirectory)) SavedMods[modDirectory] = s;
        TempSource[modDirectory] = "Cue-cumber";
        var cur = s != null ? new Dictionary<string, IReadOnlyList<string>>(s.Selected) : new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (g, v) in groups)
        {
            if (v == null) cur.Remove(g);
            else cur[g] = v.ToArray();
        }
        Mods[modDirectory] = new ModState(enabled ?? s?.Enabled ?? false, cur, true, s?.Priority ?? 0);
        return IpcResult.Success;
    }

    public (TempRemoval Outcome, IpcResult Result) RemoveOwnTemporary(Guid collection, string modDirectory, string modName)
    {
        Calls.Add($"Remove {modDirectory}");
        if (RemovalOverride.TryGetValue(modDirectory, out var o)) return (o, o == TempRemoval.Failed ? IpcResult.Failed : IpcResult.Success);
        if (!TempSource.TryGetValue(modDirectory, out var source)) return (TempRemoval.NoneThere, IpcResult.Success);
        if (source != "Cue-cumber") return (TempRemoval.NotOurs, IpcResult.Success);
        Mods[modDirectory] = SavedMods.GetValueOrDefault(modDirectory);
        TempSource.Remove(modDirectory);
        SavedMods.Remove(modDirectory);
        return (TempRemoval.Removed, IpcResult.Success);
    }

    /// <summary>SetOptionsIfOurs: the ownership query fails for these mods (otherwise NotOurs when TempSource isn't Cue-cumber).</summary>
    public HashSet<string> QueryFails { get; } = new(StringComparer.Ordinal);

    /// <summary>Penumbra dropped Cue-cumber's song setting on the mod (a reload): no temporary setting left.</summary>
    public void ForgetSongWrite(string modDirectory) { savedBefore.Remove(modDirectory); TempSource.Remove(modDirectory); }

    public (TempWrite Outcome, IpcResult Result) SetOptionsIfOurs(Guid collection, string modDirectory, string modName, IReadOnlyDictionary<string, IReadOnlyList<string>?> groups, bool? enabled)
    {
        Calls.Add($"Query {modDirectory}");
        if (QueryFails.Contains(modDirectory)) return (TempWrite.QueryFailed, IpcResult.Failed);
        if (TempSource.TryGetValue(modDirectory, out var source))
        {
            if (source != "Cue-cumber") return (TempWrite.NotOurs, IpcResult.Success);
        }
        else if (!savedBefore.ContainsKey(modDirectory)) return (TempWrite.NoneThere, IpcResult.Success);   // no song write either
        var r = SetOptions(collection, modDirectory, modName, groups, enabled);
        return (r.Ok ? TempWrite.Written : TempWrite.WriteFailed, r);
    }

    /// <summary>Runs inside an accepted Redraw (the game re-creating the dance's emitter); null by default, set per rig.</summary>
    public Action? OnRedraw { get; set; }

    public bool Redraw()
    {
        Calls.Add("Redraw");
        if (RedrawOk) OnRedraw?.Invoke();
        return RedrawOk;
    }

    // Each mod's state before Cue-cumber's first write: the saved layer a removal brings back.
    private readonly Dictionary<string, ModState?> savedBefore = new(StringComparer.Ordinal);
    public int? FailRestore { get; set; }
    public IReadOnlyCollection<string> TemporaryMods => savedBefore.Keys;

    public IpcResult RestoreSavedSettings(Guid collection)
    {
        Calls.Add("Restore");
        if (FailRestore is int code) return new IpcResult(code);
        // Every Cue-cumber temporary setting goes, the dances & VFX ones too; another source's stays.
        var ours = TempSource.Where(t => t.Value == "Cue-cumber").Select(t => t.Key).ToList();
        bool any = savedBefore.Count > 0 || ours.Count > 0;
        foreach (var dir in ours)
        {
            if (!savedBefore.ContainsKey(dir))
            {
                var saved = SavedMods.GetValueOrDefault(dir);
                if (saved == null) Mods.Remove(dir); else Mods[dir] = saved;
            }
            TempSource.Remove(dir);
            SavedMods.Remove(dir);
        }
        DropTemporary();
        return new IpcResult(any ? 0 : 1);
    }

    /// <summary>Records "RestoreAll"; answers as <see cref="RestoreSavedSettings"/>.</summary>
    public IpcResult RestoreSavedSettingsEverywhere()
    {
        var r = RestoreSavedSettings(Collection);
        Calls[^1] = "RestoreAll";
        return r;
    }

    /// <summary>The saved layer back without a call: Penumbra dropping the temporary settings itself.</summary>
    public void DropTemporary()
    {
        foreach (var (dir, saved) in savedBefore)
            if (saved == null) Mods.Remove(dir); else Mods[dir] = saved;
        savedBefore.Clear();
    }

    // ------------------------------------------------------------------ seek temporary mod
    // SetSeekRedirect records "SeekRemove" then (unless the remove failed) "SeekSet"; RemoveSeekRedirects records "SeekClear".

    /// <summary>Collections holding the seek temporary mod, and what it points at.</summary>
    public Dictionary<Guid, IReadOnlyDictionary<string, string>> SeekMods { get; } = new();
    public IReadOnlyCollection<Guid> SeekCollections => SeekMods.Keys;
    /// <summary>The remove before an add answers this code.</summary>
    public int? FailSeekRemove { get; set; }
    /// <summary>The add answers this code (the earlier mod, if any, is gone by then).</summary>
    public int? FailSeekAdd { get; set; }
    /// <summary>The remove answers 0 (something was removed), then the add answers 8.</summary>
    public bool FailSeekAddAfterRemove { get; set; }
    /// <summary>RemoveSeekRedirects answers this code for every tracked collection (they stay tracked).</summary>
    public int? FailSeekClear { get; set; }

    public SeekRedirect SetSeekRedirect(Guid collection, IReadOnlyDictionary<string, string> files)
    {
        Calls.Add("SeekRemove");
        if (FailSeekRemove is int rc) return new SeekRedirect(SeekRedirectOutcome.RemoveFailed, new IpcResult(rc));
        bool removed = SeekMods.Remove(collection) || FailSeekAddAfterRemove;
        Calls.Add("SeekSet");
        if (FailSeekAddAfterRemove || FailSeekAdd is not null)
            return new SeekRedirect(removed ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, new IpcResult(FailSeekAdd ?? 8));
        foreach (var other in SeekMods.Keys.Where(c => c != collection).ToList()) SeekMods.Remove(other);   // a collection change
        SeekMods[collection] = new Dictionary<string, string>(files);
        return new SeekRedirect(SeekRedirectOutcome.Set, IpcResult.Success);
    }

    public IpcResult RemoveSeekRedirects()
    {
        Calls.Add("SeekClear");
        if (SeekMods.Count == 0) return new IpcResult(1);
        if (FailSeekClear is int c) return new IpcResult(c);
        SeekMods.Clear();
        return IpcResult.Success;
    }

    // ------------------------------------------------------------------ dance temporary mod
    // SetDanceRedirect records "DanceSet" (nothing when unchanged); RemoveDanceRedirects records "DanceClear" when one is there.

    /// <summary>What the dance temporary mod maps; null: there is none.</summary>
    public IReadOnlyDictionary<string, string>? DanceMap { get; set; }
    public Guid DanceCollection { get; private set; }
    public Action? AfterDanceSet { get; set; }
    public bool HasDanceRedirect => DanceMap != null;
    public int? FailDanceSet { get; set; }
    /// <summary>With <see cref="FailDanceSet"/>: only for these maps.</summary>
    public Func<IReadOnlyDictionary<string, string>, bool>? FailDanceSetFor { get; set; }
    /// <summary>Every map ever asked for.</summary>
    public List<IReadOnlyDictionary<string, string>> DanceMaps { get; } = new();
    /// <summary>The remove before an add answers this code: the earlier map stays.</summary>
    public int? FailDanceRemove { get; set; }
    public int? FailDanceClear { get; set; }

    public SeekRedirect SetDanceRedirect(Guid collection, IReadOnlyDictionary<string, string> files)
    {
        if (DanceMap is { } now && collection == DanceCollection && now.Count == files.Count && files.All(f => now.GetValueOrDefault(f.Key) == f.Value))
            return new SeekRedirect(SeekRedirectOutcome.Unchanged, IpcResult.Success);
        Calls.Add("DanceSet");
        DanceMaps.Add(new Dictionary<string, string>(files));
        if (FailDanceRemove is int rc) return new SeekRedirect(SeekRedirectOutcome.RemoveFailed, new IpcResult(rc));
        if (FailDanceSet is int c && FailDanceSetFor?.Invoke(files) != false)
        {
            bool had = DanceMap != null;
            DanceMap = null;
            return new SeekRedirect(had ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, new IpcResult(c));
        }
        DanceMap = new Dictionary<string, string>(files);
        DanceCollection = collection;
        AfterDanceSet?.Invoke();
        return new SeekRedirect(SeekRedirectOutcome.Set, IpcResult.Success);
    }

    public IpcResult RemoveDanceRedirects()
    {
        if (DanceMap == null) return new IpcResult(1);
        Calls.Add("DanceClear");
        if (FailDanceClear is int c) return new IpcResult(c);
        DanceMap = null;
        return IpcResult.Success;
    }

    // ------------------------------------------------------------------ title scroller temporary mods
    // SetTitleVfx records "TitleRemove <old tag>" (when one is tracked there) then "TitleAdd <tag>"; RemoveTitleVfx records
    // "TitleClear"; RemoveTitleVfxTag records "TitleRemoveTag <tag>"; ResolvePlayerPath records "Resolve <path>".

    /// <summary>Collection -> the title mod there (its tag and map), as Penumbra holds it.</summary>
    public Dictionary<Guid, (string Tag, IReadOnlyDictionary<string, string> Map)> TitleMods { get; } = new();
    /// <summary>Title mods Penumbra holds that Cue-cumber doesn't track (a previous session's), by tag.</summary>
    public Dictionary<string, IReadOnlyDictionary<string, string>> UntrackedTitleMods { get; } = new();
    public int? FailTitleRemove { get; set; }
    public int? FailTitleAdd { get; set; }
    public int? FailTitleClear { get; set; }
    public int? FailTitleRemoveTag { get; set; }
    /// <summary>What ResolvePlayerPath answers, overriding the mods (null result: the call failed).</summary>
    public Func<string, string?>? Resolver { get; set; }
    /// <summary>A file another mod maps for a game path; loses to nothing (the title mod's priority is the lowest).</summary>
    public Dictionary<string, string> OtherMappings { get; } = new(StringComparer.Ordinal);
    public bool ResolveThrows { get; set; }

    public TitleVfxSet SetTitleVfx(Guid collection, string tag, IReadOnlyDictionary<string, string> files)
    {
        bool removed = false;
        if (TitleMods.TryGetValue(collection, out var old))
        {
            Calls.Add("TitleRemove " + old.Tag);
            if (FailTitleRemove is int rc) return new TitleVfxSet(SeekRedirectOutcome.RemoveFailed, new IpcResult(rc));
            TitleMods.Remove(collection);
            removed = true;
        }
        Calls.Add("TitleAdd " + tag);
        if (FailTitleAdd is int ac)
            return new TitleVfxSet(removed ? SeekRedirectOutcome.AddFailedAfterRemove : SeekRedirectOutcome.AddFailed, new IpcResult(ac));
        foreach (var other in TitleMods.Keys.Where(c => c != collection).ToList()) TitleMods.Remove(other);   // a collection change
        TitleMods[collection] = (tag, new Dictionary<string, string>(files));
        return new TitleVfxSet(SeekRedirectOutcome.Set, IpcResult.Success);
    }

    public IpcResult RemoveTitleVfx()
    {
        Calls.Add("TitleClear");
        if (TitleMods.Count == 0) return new IpcResult(1);
        if (FailTitleClear is int c) return new IpcResult(c);
        TitleMods.Clear();
        return IpcResult.Success;
    }

    public bool RemoveTitleVfxTag(Guid collection, string tag)
    {
        Calls.Add("TitleRemoveTag " + tag);
        if (FailTitleRemoveTag is not null) return false;
        UntrackedTitleMods.Remove(tag);
        return true;
    }

    public string? ResolvePlayerPath(string gamePath)
    {
        Calls.Add("Resolve " + gamePath);
        if (ResolveThrows) throw new InvalidOperationException("resolve");
        if (DanceMap is { } dance && dance.TryGetValue(gamePath, out var d)) return d;   // above every mod
        if (Resolver != null) return Resolver(gamePath);
        if (OtherMappings.TryGetValue(gamePath, out var other)) return other;   // any real mod beats the lowest priority
        if (TitleMods.TryGetValue(Collection, out var mine) && mine.Map.TryGetValue(gamePath, out var p)) return p;
        foreach (var (_, map) in UntrackedTitleMods)
            if (map.TryGetValue(gamePath, out var q)) return q;
        return gamePath;
    }

    /// <summary>The title calls only.</summary>
    public List<string> TitleCalls => Calls.Where(c => c.StartsWith("Title")).ToList();

    /// <summary>A call that changes Penumbra: every "no write" check counts these, so a stray removal can't slip by.</summary>
    public static bool IsPenumbraWrite(string call) => call.StartsWith("Enable ") || call.StartsWith("Set ") || call is "Restore" or "RestoreAll"
                                                       || call.StartsWith("SetOptions ") || call.StartsWith("Remove ") || call.StartsWith("Seek")
                                                       || call.StartsWith("Title") || call is "DanceSet" or "DanceClear";
    public int WriteCalls => Calls.Count(IsPenumbraWrite);

    public string? Selected(string mod, string group) => Mods.TryGetValue(mod, out var s) ? s?.SelectedIn(group) : null;
}

internal sealed class FakeModWatcher : IModWatcher
{
    public bool Changed { get; set; }
    public List<string> Watched { get; } = new();
    public void Watch(string modRoot, IReadOnlyCollection<string> modDirectories) { Watched.Clear(); Watched.AddRange(modDirectories); }
    public bool TakeChanged() { bool c = Changed; Changed = false; return c; }
    public void Dispose() { }
}

internal sealed class FakeMainModSource : IMainModSource
{
    public string? Name { get; set; }
    public int Reads { get; private set; }
    public string? ReadModName() { Reads++; return Name; }
}

/// <summary>Records emote calls; Throw/ThrowOn make a call throw, Available=false is the session kill switch.</summary>
internal sealed class FakeEmotePlayer : IEmotePlayer
{
    public static readonly EmoteCatalog Catalog = EmoteCatalog.Build(
        new[] { new EmoteRow(101, "Step Dance", "/stepdance", LoopTimelineId: 1101, ModeId: 1), new EmoteRow(5, "Dance", "/dance", LoopTimelineId: 1005, ModeId: 1),
                new EmoteRow(16, "Wave", "/wave", LoopTimelineId: 1016), new EmoteRow(7, "Bow", "/bow", LoopTimelineId: 1007) },
        new (uint, IReadOnlyList<string>)[] { (101, new[] { "/stepdance", "" }), (5, new[] { "/dance" }), (16, new[] { "/wave" }), (7, new[] { "/bow" }) });

    public bool Available { get; set; } = true;
    public bool Unlocked { get; set; } = true;
    public bool CanRun { get; set; } = true;
    public bool PlayResult { get; set; } = true;
    public bool Throw { get; set; }
    public string? ThrowOn { get; set; }
    public List<ushort> Played { get; } = new();
    public int UnlockCalls, CanPlayCalls, PlayCalls, IsDoingCalls, StopIfDoingCalls, HasMovedOnCalls, RestartCalls;
    public int Calls => UnlockCalls + CanPlayCalls + PlayCalls + IsDoingCalls + StopIfDoingCalls + HasMovedOnCalls + RestartCalls;
    public List<ushort> UnlockIds { get; } = new();
    /// <summary>When set, IsUnlocked answers per id; otherwise <see cref="Unlocked"/>.</summary>
    public Func<ushort, bool>? UnlockedFor { get; set; }

    private void MaybeThrow(string method)
    {
        if (Throw || ThrowOn == method) throw new InvalidOperationException("native " + method);
    }

    public bool IsUnlocked(ushort id) { UnlockCalls++; UnlockIds.Add(id); MaybeThrow(nameof(IsUnlocked)); return UnlockedFor?.Invoke(id) ?? Unlocked; }
    public List<ushort> CanPlayIds { get; } = new();
    public bool CanPlay(ushort id) { CanPlayCalls++; CanPlayIds.Add(id); MaybeThrow(nameof(CanPlay)); if (BusyAtStop) { BusyAtStop = false; return false; } return CanRun; }
    /// <summary>The next CanPlay says no, once: set while dancing, the On Stop emote can't run at Stop and is tried after the redraw.</summary>
    public bool BusyAtStop { get; set; }
    /// <summary>Runs after each accepted Play (a chosen emote's run can re-create the song's effect).</summary>
    public Action<ushort>? AfterPlay { get; set; }
    public bool Play(ushort id) { PlayCalls++; MaybeThrow(nameof(Play)); Played.Add(id); if (PlayResult) Current = id; if (PlayResult) AfterPlay?.Invoke(id); return PlayResult; }
    public List<ushort> Stopped { get; } = new();
    public bool StillDoing { get; set; } = true;
    /// <summary>On: IsDoing and StopIfDoing are true only for the emote last played, as in the game (<see cref="Current"/>).</summary>
    public bool ById { get; set; }
    public ushort? Current { get; set; }
    private bool Doing(ushort id) => StillDoing && (!ById || Current == id);
    public bool IsDoing(ushort id) { IsDoingCalls++; MaybeThrow(nameof(IsDoing)); return Doing(id); }
    public bool StopIfDoing(ushort id) { StopIfDoingCalls++; MaybeThrow(nameof(StopIfDoing)); if (!Doing(id)) return false; Stopped.Add(id); if (StopEndsDance) StillDoing = false; return true; }
    /// <summary>As in the game: once stopped, the character is no longer dancing.</summary>
    public bool StopEndsDance { get; set; }
    /// <summary>The DJ walked off or did something else after the dance ended.</summary>
    public bool MovedOn { get; set; }
    public bool HasMovedOn(ushort id) { HasMovedOnCalls++; MaybeThrow(nameof(HasMovedOn)); return MovedOn; }
    /// <summary>Each loop restart that went through: (emote id, loop timeline id).</summary>
    public List<(ushort Emote, ushort Loop)> Restarted { get; } = new();
    public bool RestartResult { get; set; } = true;
    public string? RestartRefusal { get; set; }
    /// <summary>Runs after each accepted loop restart.</summary>
    public Action<ushort>? AfterRestart { get; set; }
    public bool RestartLoop(ushort emoteId, ushort loopTimelineId)
    {
        RestartCalls++;
        MaybeThrow(nameof(RestartLoop));
        if (!RestartResult) return false;
        Restarted.Add((emoteId, loopTimelineId));
        AfterRestart?.Invoke(emoteId);
        return true;
    }
}

/// <summary>
/// Seek files in memory. Records, in order: "Cut &lt;option&gt;@&lt;seconds&gt;" (the resolved song's key), "Discard n", "KeepOnly n"
/// (or "KeepOnly null") and "DeleteAll". A cut is ready at once unless <see cref="Hold"/>. It starts 0.1 s before the point asked for (its page start), at 0 under 0.1 s.
/// </summary>
internal sealed class FakeSeekFiles : ISeekFiles
{
    public List<string> Ops { get; } = new();
    public List<Song> CutSongs { get; } = new();
    public SeekFailure? Fail { get; set; }
    private int next;
    public int Cuts => next;

    /// <summary>Cuts stay in the making until this is false again.</summary>
    public bool Hold { get; set; }
    public int CancelAlls { get; private set; }

    public ISeekJob Begin(Song resolved, TimeSpan position) => new Job(this, Cut(resolved, position));

    /// <summary>The cut the unload has to wait for.</summary>
    public Task? Running { get; set; }

    public Task? CancelAll()
    {
        CancelAlls++;
        return Running;
    }

    private sealed class Job(FakeSeekFiles owner, SeekCut cut) : ISeekJob
    {
        private bool cancelled;

        public bool TryTake(out SeekCut result)
        {
            result = cut;
            return !owner.Hold && !cancelled;
        }

        public void Cancel()
        {
            cancelled = true;
            owner.Ops.Add("Cancel " + Name(cut));
        }
    }

    private SeekCut Cut(Song resolved, TimeSpan position)
    {
        Ops.Add($"Cut {resolved.Key.OptionName}@{position.TotalSeconds:0.##}");
        CutSongs.Add(resolved);
        if (Fail is { } f) return SeekCut.Fail(f);
        int n = ++next;
        var start = position - TimeSpan.FromSeconds(0.1);
        return new SeekCut(true, new Dictionary<string, string> { ["sound/bpmsolona.scd"] = $"cut-{n}" },
                           start < TimeSpan.Zero ? TimeSpan.Zero : start, SeekFailure.None);
    }

    public void Discard(SeekCut cut) => Ops.Add("Discard " + Name(cut));
    public void KeepOnly(SeekCut? keep) => Ops.Add("KeepOnly " + (keep == null ? "null" : Name(keep)));
    public void DeleteAll() => Ops.Add("DeleteAll");
    public List<string> Swept { get; } = new();   // not in Ops: the exact-sequence tests stay as they are
    public void SweepLeftovers(string modRoot) => Swept.Add(modRoot);

    private static string Name(SeekCut c) => c.Files.Values.FirstOrDefault()?.Replace("cut-", "") ?? "?";
}

/// <summary>The On Play emote's hooks with no cued dance.</summary>
internal static class PlayEmoteExtensions
{
    public static void OnPlayStarted(this PlayEmote emote, Configuration config) => emote.OnPlayStarted(config, []);
    public static void OnDanceChanged(this PlayEmote emote, Configuration config) => emote.OnDanceChanged(config, []);
}

internal static class SeekFileStoreExtensions
{
    /// <summary>Begins a cut and waits for the worker.</summary>
    public static SeekCut Cut(this SeekFileStore store, Song resolved, TimeSpan position) => Finish(store.Begin(resolved, position));

    public static SeekCut Finish(ISeekJob job)
    {
        SeekCut cut = SeekCut.Fail(SeekFailure.None);
        Assert.True(SpinWait.SpinUntil(() => job.TryTake(out cut), TimeSpan.FromSeconds(20)));
        return cut;
    }
}

/// <summary>Honorific as Cue-cumber sees it: a status, events, and the local title (Set stores it, Clear removes it).</summary>
internal sealed class FakeHonorific : IHonorificService
{
    public HonorificStatus NextStatus { get; set; } = HonorificStatus.Available;
    public HonorificStatus Status { get; set; } = HonorificStatus.Missing;
    public HonorificEvents PendingEvents { get; set; }
    public List<string> Calls { get; } = new();
    public int Refreshes { get; private set; }
    public bool Throw { get; set; }
    public (string Title, bool Above)? Title { get; private set; }

    public void Refresh()
    {
        Refreshes++;
        Calls.Add("Refresh");
        Status = NextStatus;
    }

    public void MarkGone() => Status = HonorificStatus.Missing;

    public HonorificEvents TakeEvents()
    {
        var e = PendingEvents;
        PendingEvents = HonorificEvents.None;
        return e;
    }

    public bool SetLocalTitle(string title, bool above)
    {
        Calls.Add($"Set {title}|{(above ? "above" : "below")}");
        if (Throw) return false;
        Title = (title, above);
        return true;
    }

    public bool ClearLocalTitle()
    {
        Calls.Add("Clear");
        if (Throw) return false;
        Title = null;
        return true;
    }

    /// <summary>Honorific drops every IPC title at logout.</summary>
    public void Logout() => Title = null;

    /// <summary>The Set and Clear calls only.</summary>
    public List<string> Writes => Calls.Where(c => c != "Refresh").ToList();
}

/// <summary>A title texture factory: a small fixed "ATEX" per text, a status to answer with, and the calls made.</summary>
internal sealed class FakeTitleTextures : ITitleTextureFactory
{
    public TitleTextureStatus Status { get; set; } = TitleTextureStatus.Ready;
    public HashSet<string> EmptyFor { get; } = new();
    public List<string> Builds { get; } = new();
    public int Releases { get; private set; }
    public bool Disposed { get; private set; }

    public Exception? Throw { get; set; }

    public TitleTexture Build(string text)
    {
        Builds.Add(text);
        if (Throw != null) throw Throw;
        if (text.Length == 0 || EmptyFor.Contains(text)) return new TitleTexture(TitleTextureStatus.Empty, null);
        return Status == TitleTextureStatus.Ready ? TitleTexture.Of(System.Text.Encoding.UTF8.GetBytes("ATEX:" + text)) : new TitleTexture(Status, null);
    }

    /// <summary>The titles drawn ahead, each once.</summary>
    public List<string> Prepared { get; } = new();

    public void Prepare(string text)
    {
        if (!Prepared.Contains(text)) Prepared.Add(text);
    }

    /// <summary>The drawing the unload has to wait for.</summary>
    public Task? Running { get; set; }

    public Task? CancelAll() => Running;

    public void Release() => Releases++;

    public int Preloads { get; private set; }

    public void Preload() => Preloads++;

    public void Dispose() => Disposed = true;
}
