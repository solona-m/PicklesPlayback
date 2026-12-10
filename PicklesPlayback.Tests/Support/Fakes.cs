using PicklesPlayback.Emotes;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Tests.Support;

internal sealed class FakeClock : IClock
{
    public TimeSpan Now { get; set; }
    public void Advance(double seconds) => Now += TimeSpan.FromSeconds(seconds);
}

internal sealed class FakeGameState : IGameState
{
    public bool PlayerPresent { get; set; } = true;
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

    public string? ModDirectory() => Root;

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
        Mods[modDirectory] = new ModState(true, cur);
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
        Mods[modDirectory] = new ModState(s?.Enabled ?? false, cur);
        return IpcResult.Success;
    }

    public bool Redraw()
    {
        Calls.Add("Redraw");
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
        bool any = savedBefore.Count > 0;
        DropTemporary();
        return new IpcResult(any ? 0 : 1);
    }

    /// <summary>The saved layer back without a call: Penumbra dropping the temporary settings itself.</summary>
    public void DropTemporary()
    {
        foreach (var (dir, saved) in savedBefore)
            if (saved == null) Mods.Remove(dir); else Mods[dir] = saved;
        savedBefore.Clear();
    }

    /// <summary>A call that changes Penumbra: every "no write" check counts these, so a stray removal can't slip by.</summary>
    public static bool IsPenumbraWrite(string call) => call.StartsWith("Enable ") || call.StartsWith("Set ") || call == "Restore";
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
        new[] { new EmoteRow(101, "Step Dance", "/stepdance"), new EmoteRow(5, "Dance", "/dance"), new EmoteRow(16, "Wave", "/wave"), new EmoteRow(7, "Bow", "/bow") },
        new (uint, IReadOnlyList<string>)[] { (101, new[] { "/stepdance", "" }), (5, new[] { "/dance" }), (16, new[] { "/wave" }), (7, new[] { "/bow" }) });

    public bool Available { get; set; } = true;
    public bool Unlocked { get; set; } = true;
    public bool CanRun { get; set; } = true;
    public bool PlayResult { get; set; } = true;
    public bool Throw { get; set; }
    public string? ThrowOn { get; set; }
    public List<ushort> Played { get; } = new();
    public int UnlockCalls, CanPlayCalls, PlayCalls, IsDoingCalls, StopIfDoingCalls;
    public int Calls => UnlockCalls + CanPlayCalls + PlayCalls + IsDoingCalls + StopIfDoingCalls;
    public List<ushort> UnlockIds { get; } = new();
    /// <summary>When set, IsUnlocked answers per id; otherwise <see cref="Unlocked"/>.</summary>
    public Func<ushort, bool>? UnlockedFor { get; set; }

    private void MaybeThrow(string method)
    {
        if (Throw || ThrowOn == method) throw new InvalidOperationException("native " + method);
    }

    public bool IsUnlocked(ushort id) { UnlockCalls++; UnlockIds.Add(id); MaybeThrow(nameof(IsUnlocked)); return UnlockedFor?.Invoke(id) ?? Unlocked; }
    public List<ushort> CanPlayIds { get; } = new();
    public bool CanPlay(ushort id) { CanPlayCalls++; CanPlayIds.Add(id); MaybeThrow(nameof(CanPlay)); return CanRun; }
    public bool Play(ushort id) { PlayCalls++; MaybeThrow(nameof(Play)); Played.Add(id); return PlayResult; }
    public List<ushort> Stopped { get; } = new();
    public bool StillDoing { get; set; } = true;
    public bool IsDoing(ushort id) { IsDoingCalls++; MaybeThrow(nameof(IsDoing)); return StillDoing; }
    public bool StopIfDoing(ushort id) { StopIfDoingCalls++; MaybeThrow(nameof(StopIfDoing)); if (!StillDoing) return false; Stopped.Add(id); return true; }
}
