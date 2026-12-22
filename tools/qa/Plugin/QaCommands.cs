using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Qa;

/// <summary>What the commands reach, as delegates so tests can drive them over the real controller with fakes.</summary>
internal sealed class QaHost
{
    public required string Module { get; init; }
    public required string Instance { get; init; }
    public required int Build { get; init; }
    public required string Version { get; init; }
    public required LeaseStore Leases { get; init; }
    public required QaGameState Game { get; init; }
    public required IQaGameValues Values { get; init; }
    public required QaLogTee Log { get; init; }
    public required Func<ControllerSnapshot> Snapshot { get; init; }
    public required Action<EditCommand> PostEdit { get; init; }
    public required Action<PlaybackCommand> PostPlayback { get; init; }
    public required Func<bool> WindowOpen { get; init; }
    public required Action<bool> SetWindow { get; init; }
    public required Func<PreviewState> Preview { get; init; }
    /// <summary>The sound, character and camera readings. Framework thread.</summary>
    public required Func<JsonObject> Sound { get; init; }
    /// <summary>Runs an action on the framework thread after so many ticks.</summary>
    public required Func<Action, int, Task> OnFramework { get; init; }
    public required Func<TimeSpan> Clock { get; init; }
    public required Func<QaShotRequest, CancellationToken, Task<JsonNode?>> Screenshot { get; init; }
}

/// <summary>
/// The harness's operations. Every change needs the lease and the plugin load it deployed, goes through the same commands
/// the window posts, and is refused while a song the harness didn't start is playing.
/// </summary>
internal sealed class QaCommands
{
    public const int MaxSongs = 200;
    private const int CameraTicks = 30;
    private const float OutsideDistance = 6;
    private static readonly TimeSpan OwnTrigger = TimeSpan.FromSeconds(2);

    private readonly QaHost host;
    private readonly SemaphoreSlim changes = new(1, 1);   // one change at a time: a command, or the watchdog's restore
    private readonly object gate = new();
    private bool wasPlaying;
    private bool ours;              // the song that's on was started by the harness (or by autoplay after it)
    private bool leftOn;            // our song ended with the window closed: Cue-cumber stops the queue then, and leaves the song on, until one plays again
    private TimeSpan? postedAt;     // the harness's last transport command

    public QaCommands(QaHost host)
    {
        this.host = host;
        host.Log.OnLine = NoteTrigger;
    }

    public async Task<JsonNode?> HandleAsync(QaRequest r, CancellationToken token)
    {
        switch (r.Op)
        {
            case "hello": return Hello();
            case "state": return await StateAsync(0);
            case "songs": return Songs(r);
            case "sound": return await SoundAsync();
            case "dances": return Dances();
            case "log":
                var (last, lines) = host.Log.Since(r.Get<long>("since"));
                return new JsonObject { ["last"] = last, ["lines"] = new JsonArray(lines.Select(l => (JsonNode)l).ToArray()) };
        }
        await changes.WaitAsync(token);
        try
        {
            switch (r.Op)
            {
                case "restore":
                    if (host.Leases.Live() is { } live && live.Owner != r.Owner) throw new QaException(QaError.NoLease, $"{live.Owner} has the lease");
                    return await RestoreAsync(token);
                case "queue-add": Check(r); return await QueueAddAsync(r);
                case "queue-dance": Check(r); return await QueueDanceAsync(r);
                case "delay":
                    Check(r);
                    double wait = r.Get<double?>("seconds") ?? throw new QaException(QaError.BadRequest, "'seconds' is missing");
                    if (!double.IsFinite(wait) || wait < 0 || wait > 60) throw new QaException(QaError.BadRequest, "'seconds' is out of range");
                    return await EditAsync(r, new EditCommand.SetDelay((float)wait));
                case "queue-clear": Check(r); return await EditAsync(r, new EditCommand.ClearQueue());
                case "play":
                    Check(r, transport: true);
                    return await PlayAsync(r, new PlaybackCommand.Play(Entry(r)));
                case "next": Check(r, transport: true); return await PlayAsync(r, new PlaybackCommand.Next());
                case "prev": Check(r, transport: true); return await PlayAsync(r, new PlaybackCommand.Previous());
                case "stop": Check(r, transport: true); return await PlayAsync(r, new PlaybackCommand.Stop());
                case "seek":
                    Check(r, transport: true);
                    if (host.Snapshot().Playback is not { State: PlaybackState.Playing, CurrentEntryId: { } playing })
                        throw new QaException(QaError.Refused, "nothing is playing");
                    double at = r.Get<double?>("seconds") ?? throw new QaException(QaError.BadRequest, "'seconds' is missing");
                    if (!double.IsFinite(at) || at < 0 || at > 24 * 3600) throw new QaException(QaError.BadRequest, "'seconds' is out of range");
                    return await PlayAsync(r, new PlaybackCommand.Seek(playing, TimeSpan.FromSeconds(at)));
                case "window":
                    Check(r);
                    bool open = r.Flag("open");
                    Note(r);
                    await host.OnFramework(() => host.SetWindow(open), 0);
                    return await StateAsync(2);
                case "set": Check(r); return await SetAsync(r);
                case "screenshot":
                    Check(r);
                    Note(r);
                    return await host.Screenshot(new QaShotRequest(r.Owner!, r.Get<string>("window"), r.Get<string>("tab"), r.Get<bool>("tall")), token);
                case "camera": Check(r); return await CameraAsync(r);
                default: throw new QaException(QaError.UnknownOp, $"no operation '{r.Op}'");
            }
        }
        finally { changes.Release(); }
    }

    /// <summary>A song is on that the harness didn't start. A user's Play or Next during a session makes the song theirs.</summary>
    public bool UserPlaying => SongActive && !Ours;

    public bool SongActive => host.Snapshot().Playback is { Stopping: false, State: PlaybackState.Playing or PlaybackState.Switching };

    private bool JustPosted => postedAt is { } at && host.Clock() - at <= OwnTrigger;

    /// <summary>A song of the harness's that Cue-cumber left on.</summary>
    public bool LeftOn { get { lock (gate) return leftOn; } }

    private bool Ours { get { lock (gate) return ours; } }

    /// <summary>Each framework tick: a set that has ended is nobody's, and a song the engine says it left on is noted.</summary>
    public void Tick()
    {
        var now = host.Snapshot().Playback;
        lock (gate)
        {
            bool playing = now.State == PlaybackState.Playing;
            if (playing) leftOn = false;
            else if (wasPlaying && ours && now.State == PlaybackState.Idle && now.Message == Strings.Msg.StoppedWhileClosed) leftOn = true;
            wasPlaying = playing;
            if (ours && !JustPosted && !SongActive) ours = false;
        }
    }

    /// <summary>The watchdog, once the agent is gone: its song stops and the game's settings go back. Leaves the user's own song alone.</summary>
    public async Task<bool> RestoreAbandonedAsync(CancellationToken token)
    {
        await changes.WaitAsync(token);
        try
        {
            if (host.Leases.Live() != null || (!host.Game.Pending && !Ours)) return false;
            await RestoreAsync(token);
            return true;
        }
        finally { changes.Release(); }
    }

    /// <summary>At load: game settings an earlier load never put back (it crashed, or was replaced while it couldn't answer).</summary>
    public async Task RestoreLeftoversAsync(CancellationToken token)
    {
        await changes.WaitAsync(token);
        try
        {
            if (host.Game.Pending) await host.OnFramework(() => host.Game.Restore(), 0);
        }
        finally { changes.Release(); }
    }

    // ------------------------------------------------------------------ gates

    private void Check(QaRequest r, bool transport = false)
    {
        if (string.IsNullOrEmpty(r.Owner)) throw new QaException(QaError.NoLease, "no owner given");
        if (host.Leases.Live() is not { } lease) throw new QaException(QaError.NoLease, "no lease is in force: acquire, then deploy");
        if (lease.Owner != r.Owner) throw new QaException(QaError.NoLease, $"{lease.Owner} has the lease until {lease.Expires:HH:mm:ss}");
        if (lease.Instance != host.Instance) throw new QaException(QaError.NoSession, "this isn't the plugin load your deploy confirmed: run deploy");
        if (UserPlaying) throw new QaException(QaError.UserPlaying, "the user is playing a song; ask them, or wait until it ends");
        if (transport && !host.Snapshot().TransportEnabled)
            throw new QaException(QaError.NotReady, $"Penumbra: {host.Snapshot().Status}, collection: {host.Snapshot().Collection}");
    }

    private void Note(QaRequest r) => host.Log.Info($"[Pickles] QA harness: {r.Owner} {r.Op} {LogText.StripPaths(r.Args.ToJsonString())}");

    // The change log names every transport action, in the frame it is applied. One the harness didn't just post came from
    // the user. (Later lines, like the silent song check's, repeat the trigger and don't count.)
    private void NoteTrigger(string line)
    {
        if (!line.StartsWith("[Pickles] Penumbra change", StringComparison.Ordinal)) return;
        int at = line.IndexOf("Trigger: ", StringComparison.Ordinal);
        if (at < 0) return;
        string what = line[(at + 9)..];
        if (!new[] { "Play ", "Next ", "Previous ", "/pickles " }.Any(p => what.StartsWith(p, StringComparison.Ordinal))) return;
        lock (gate)
            if (!JustPosted) ours = false;
    }

    // ------------------------------------------------------------------ changes

    private async Task<JsonNode?> EditAsync(QaRequest r, EditCommand edit)
    {
        Note(r);
        host.PostEdit(edit);
        return await StateAsync(2);
    }

    private async Task<JsonNode?> PlayAsync(QaRequest r, PlaybackCommand command)
    {
        Note(r);
        lock (gate)
        {
            postedAt = host.Clock();
            if (command is not PlaybackCommand.Stop) ours = true;
        }
        host.PostPlayback(command with { Source = CommandSource.None });
        var state = await StateAsync(2);
        if (command is (PlaybackCommand.Play or PlaybackCommand.Next or PlaybackCommand.Previous) && (string?)state!["engine"] == "Idle")
            throw new QaException(QaError.Refused, "no song started: " + ((string?)state["message"] ?? "there is none to go to"));
        return state;
    }

    private Guid? Entry(QaRequest r)
    {
        if (r.Get<string>("entry") is not { } text) return null;
        if (Guid.TryParse(text, out var id) && host.Snapshot().Queue.Any(q => q.EntryId == id)) return id;
        throw new QaException(QaError.BadRequest, "'entry' isn't an entry in the queue: state lists them");
    }

    private Task<JsonNode?> QueueAddAsync(QaRequest r)
    {
        if (r.Args["ids"] is not JsonArray { Count: > 0 and <= MaxSongs } ids) throw new QaException(QaError.BadRequest, $"'ids' must hold 1 to {MaxSongs} song ids");
        var byId = host.Snapshot().Library.Songs.ToLookup(s => IdOf(s.Key), StringComparer.OrdinalIgnoreCase);
        var keys = new List<SongKey>();
        foreach (var node in ids)
        {
            string id = node is JsonValue v && v.TryGetValue(out string? s) ? s : "";
            var found = byId[id].ToList();
            if (found.Count != 1) throw new QaException(QaError.BadRequest, found.Count == 0 ? $"no song '{id}'" : $"'{id}' matches {found.Count} songs");
            keys.Add(found[0].Key);
        }
        return EditAsync(r, new EditCommand.AddToQueue(keys));
    }

    /// <summary>The dance groups of the ticked dance mods: what queue-dance can set.</summary>
    private JsonNode Dances() => new JsonObject
    {
        ["groups"] = new JsonArray(host.Snapshot().Cues.Catalog.DanceGroups.Select(g => (JsonNode)new JsonObject
        {
            ["mod"] = g.Mod, ["group"] = g.Name, ["type"] = g.Type.ToString(),
            ["options"] = new JsonArray(g.Options.Select(o => (JsonNode)new JsonObject { ["name"] = o.Name, ["files"] = o.HasFiles, ["dances"] = new JsonArray(o.DancePaths.Select(p => p[(p.LastIndexOf('/') + 1)..]).Distinct().Select(p => (JsonNode)p).ToArray()) }).ToArray()),
        }).ToArray()),
    };

    /// <summary>Gives a queued song a dance, as picking one in the Dances &amp; VFX panel does.</summary>
    private Task<JsonNode?> QueueDanceAsync(QaRequest r)
    {
        var entry = Entry(r) ?? throw new QaException(QaError.BadRequest, "'entry' is missing");
        string mod = r.Text("mod"), name = r.Text("group"), option = r.Text("option");
        var group = host.Snapshot().Cues.Catalog.DanceGroups.FirstOrDefault(g => g.Mod == mod && g.Name == name);
        if (group?.Option(option) == null) throw new QaException(QaError.BadRequest, "no such dance: dances lists them");
        return EditAsync(r, new EditCommand.EditCue([entry], new CueEdit.Set(new CueChange(mod, name, [option]))));
    }

    private async Task<JsonNode?> SetAsync(QaRequest r)
    {
        string name = r.Text("name");
        bool value = r.Flag("value");
        EditCommand? edit = name switch
        {
            "song-swap" => new EditCommand.SetSongSwap(value),
            "title-scroller" => new EditCommand.SetTitleVfx(value),
            "play-emote" => new EditCommand.SetPlayEmoteEnabled(value),
            _ => null,
        };
        if (edit != null) return await EditAsync(r, edit);
        if (name is not (QaGameState.BgmMuted or QaGameState.BackgroundSound)) throw new QaException(QaError.BadRequest, $"'{name}' can't be set");
        if (host.Preview() is PreviewState.Loading or PreviewState.Playing)
            throw new QaException(QaError.PreviewPlaying, "Headphone mode is playing a song and holds the game's music mute");
        Note(r);
        await ChangeAsync(name, _ => [value ? 1 : 0]);
        // The song seems to be a sound effect to the game, and those have their own "while the window is inactive" setting.
        if (name == QaGameState.BackgroundSound) await ChangeAsync(QaGameState.BackgroundEffects, _ => [value ? 1 : 0]);
        return await StateAsync(2);
    }

    /// <summary>Read, record the original on disk, then write: in that order, so a crash in between loses nothing.</summary>
    private async Task ChangeAsync(string item, Func<float[], float[]> next)
    {
        float[]? current = null;
        await host.OnFramework(() => current = host.Values.Read(item), 0);
        if (current == null) throw new QaException(QaError.NotReady, $"the game doesn't give a value for {item} now");
        var value = next(current);
        host.Game.Record(item, current, value);
        await host.OnFramework(() => host.Values.Write(item, value), 0);
    }

    /// <summary>away: first person, the only view that takes your own character off screen (a third-person camera always
    /// orbits them). toward: third person. Checked after a moment; a view the game doesn't keep is put back.</summary>
    private async Task<JsonNode?> CameraAsync(QaRequest r)
    {
        string to = r.Text("to");
        if (to is not ("away" or "toward" or "restore")) throw new QaException(QaError.BadRequest, "'to' must be away, toward or restore");
        Note(r);
        if (to == "restore")
        {
            await host.OnFramework(() => host.Game.Restore(QaGameState.Camera), 0);
            return await SoundAsync(2);
        }
        float zoom = to == "away" ? 0 : 1;
        // Close up, the view can be inside or past your character: step back.
        await ChangeAsync(QaGameState.Camera, now => [zoom, now.Length < 2 ? 0 : zoom == 1 ? Math.Max(now[1], OutsideDistance) : now[1]]);
        var sound = (await SoundAsync(CameraTicks)).AsObject();
        float[]? held = null;
        await host.OnFramework(() => held = host.Values.Read(QaGameState.Camera), 0);
        bool? onScreen = (bool?)sound["character"]?["onScreen"];
        if (held?[0] == zoom && onScreen == (to == "toward")) return sound;
        await host.OnFramework(() => host.Game.Restore(QaGameState.Camera), 0);
        throw new QaException(QaError.Refused, $"the game didn't keep that view (view {(held == null ? "unknown" : held[0] == 0 ? "first person" : "third person")}, "
                                               + $"character on screen: {onScreen?.ToString() ?? "unknown"}); ask the user to change it");
    }

    private async Task<JsonNode?> RestoreAsync(CancellationToken token)
    {
        bool stopped = false;
        if (SongActive && Ours)
        {
            lock (gate) postedAt = host.Clock();
            host.PostPlayback(new PlaybackCommand.Stop { Source = CommandSource.None });
            for (int i = 0; i < 150 && host.Snapshot().Playback.State != PlaybackState.Idle; i++)
            {
                await host.OnFramework(() => { }, 6);
                token.ThrowIfCancellationRequested();
            }
            stopped = true;
        }
        IReadOnlyDictionary<string, string> items = new Dictionary<string, string>();
        await host.OnFramework(() => items = host.Game.Restore(), 0);
        var result = new JsonObject();
        foreach (var (item, outcome) in items) result[item] = outcome;
        return new JsonObject { ["stopped"] = stopped, ["songLeftOn"] = LeftOn, ["userPlaying"] = UserPlaying, ["game"] = result };
    }

    // ------------------------------------------------------------------ reads

    public JsonObject Hello() => new()
    {
        ["protocol"] = QaProtocol.Version, ["build"] = host.Build, ["version"] = host.Version, ["module"] = host.Module, ["instance"] = host.Instance,
        ["configSaved"] = false,
    };

    private async Task<JsonNode> SoundAsync(int ticks = 0)
    {
        JsonObject? sound = null;
        await host.OnFramework(() => sound = host.Sound(), ticks);
        sound!["preview"] = host.Preview().ToString();
        return sound;
    }

    private async Task<JsonNode?> StateAsync(int ticks)
    {
        JsonObject? state = null;
        await host.OnFramework(() => state = State(), ticks);
        return state;
    }

    private JsonObject State()
    {
        var s = host.Snapshot();
        var p = s.Playback;
        var o = Hello();
        o["warning"] = QaProtocol.NoSaveWarning;
        o["engine"] = p.State.ToString();
        o["stopping"] = p.Stopping;
        o["swapping"] = p.Swapping;
        o["entry"] = p.CurrentEntryId?.ToString();
        o["song"] = p.Song == null ? null : SongJson(p.Song);
        o["elapsed"] = Math.Round(p.Elapsed.TotalSeconds, 3);
        o["length"] = p.Length?.TotalSeconds;
        o["message"] = p.Message ?? s.EditMessage;
        o["warnings"] = new JsonArray(p.Warnings.Select(w => (JsonNode)w).ToArray());
        o["queue"] = new JsonArray(s.Queue.Select(q => (JsonNode)new JsonObject
        {
            ["entry"] = q.EntryId.ToString(), ["id"] = IdOf(q.Key), ["name"] = q.Shown, ["length"] = q.Length?.TotalSeconds,
            ["status"] = q.Status.ToString(), ["current"] = q.IsCurrent,
        }).ToArray());
        o["penumbra"] = s.Status.ToString();
        o["collection"] = s.Collection.ToString();
        o["transportEnabled"] = s.TransportEnabled;
        o["librarySongs"] = s.Library.Songs.Count;
        o["windowOpen"] = host.WindowOpen();
        o["preview"] = host.Preview().ToString();
        o["userPlaying"] = UserPlaying;
        o["songLeftOn"] = LeftOn;
        o["gameSettingsPending"] = host.Game.Pending;
        o["settings"] = new JsonObject
        {
            ["song-swap"] = s.SongSwapEnabled, ["song-swap-hooks"] = s.SongSwapStatus.ToString(), ["title-scroller"] = s.TitleVfxEnabled,
            ["play-emote"] = s.PlayEmote?.Enabled, ["delay"] = s.DelaySeconds,
        };
        return o;
    }

    private JsonNode Songs(QaRequest r)
    {
        var library = host.Snapshot().Library.Songs.Where(s => s.IsPlayable);
        double min = r.Get<double?>("minLength") ?? 0;
        if (min > 0) library = library.Where(s => s.Parsed.Length?.TotalSeconds >= min);
        var found = (LibraryFilter.None with { Name = r.Get<string>("text") ?? "" }).Apply(library).ToList();
        int limit = Math.Clamp(r.Get<int?>("limit") ?? 50, 1, MaxSongs);
        var picked = r.Get<bool>("random") ? found.OrderBy(_ => Random.Shared.Next()).Take(limit) : found.Take(limit);
        return new JsonObject { ["total"] = found.Count, ["songs"] = new JsonArray(picked.Select(s => (JsonNode)SongJson(s)).ToArray()) };
    }

    private static JsonObject SongJson(Song s) => new()
    {
        ["id"] = IdOf(s.Key), ["name"] = s.Parsed.Base, ["group"] = s.Key.GroupName, ["length"] = s.Parsed.Length?.TotalSeconds, ["bpm"] = s.Parsed.Bpm,
        ["paths"] = new JsonArray(s.GamePaths.Select(p => (JsonNode)p).ToArray()),
    };

    /// <summary>A song's id, the same in every session: the first 8 hex digits of its key's hash.</summary>
    public static string IdOf(SongKey k) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(k.ModDirectory + "\0" + k.GroupName + "\0" + k.OptionName)))[..8].ToLowerInvariant();
}
