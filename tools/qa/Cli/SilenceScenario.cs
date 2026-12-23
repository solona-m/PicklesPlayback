using System.Text.Json.Nodes;

namespace PicklesPlayback.Qa;

internal sealed record SilenceOptions(int Switches, bool Autoplay, bool Natural, string? Camera, IReadOnlyList<string> Ids,
                                      bool Dances = false, double? Delay = null);

/// <summary>
/// The silence bug's scenario: play a song, switch N times, and after each start ask three things that can disagree: does
/// the bar move, does the game have the dance's sound, and does this PC hear the game. Always puts the game back and
/// always returns a report, however it ends.
/// </summary>
internal sealed class SilenceScenario(IQaClient game, IAudioMeter meter, Func<bool> keepLease, Func<TimeSpan, Task>? delay = null, CancellationToken stop = default,
                                      Action<string>? say = null, TimeSpan? userWait = null)
{
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1), Settle = TimeSpan.FromSeconds(4), SettleFromStop = TimeSpan.FromSeconds(10),
                                     Listen = TimeSpan.FromSeconds(3), ListenAgain = TimeSpan.FromSeconds(10), StartLimit = TimeSpan.FromSeconds(60);
    private const double AutoplayTail = 8;

    private readonly Func<TimeSpan, Task> delay = delay ?? (t => Task.Delay(t, stop));
    private readonly TimeSpan userWait = userWait ?? TimeSpan.FromMinutes(2);
    private readonly JsonArray rows = [];
    private readonly Dictionary<string, float> thresholds = [];
    private string? module, instance;
    private bool closeWindow;

    private sealed class Abort(string why) : Exception(why);

    public async Task<JsonObject> RunAsync(SilenceOptions o)
    {
        string mode = !o.Autoplay ? "Next" : o.Natural ? "autoplay (songs played out)" : "autoplay (jump near the end)";
        string conditions = $"{mode}, camera {o.Camera ?? "left as it was"}" + (o.Dances ? ", a new dance each song" : "") + (o.Delay is { } wait ? FormattableString.Invariant($", delay {wait} s") : "");
        var report = new JsonObject { ["started"] = DateTimeOffset.Now.ToString("o"), ["mode"] = mode, ["camera"] = o.Camera, ["rows"] = rows };
        long log = 0;
        string? aborted = null;
        try
        {
            var hello = await Send("hello");
            (module, instance) = ((string?)hello["module"], (string?)hello["instance"]);
            report["build"] = hello["build"]?.DeepClone();
            log = (long?)(await Send("log"))["last"] ?? 0;
            await SetUp(o, report);
            await Switches(o);
        }
        catch (Abort e) { aborted = e.Message; }
        catch (QaException e) { aborted = $"{e.Error}: {e.Message}"; }
        catch (QaUnreachableException e) { aborted = "unreachable: " + e.Message; }
        catch (OperationCanceledException) { aborted = "cancelled"; }
        catch (Exception e) { aborted = $"error: {e.GetType().Name}: {e.Message}"; }   // an unplugged audio device, say: what was measured still counts
        finally
        {
            try { report["restore"] = await game.SendAsync("restore"); }
            catch (Exception e) when (e is QaException or QaUnreachableException) { report["restore"] = "failed: " + e.Message; }
            try { if (closeWindow) await game.SendAsync("window", new JsonObject { ["open"] = false }); }
            catch (Exception e) when (e is QaException or QaUnreachableException) { report["window"] = "left open: " + e.Message; }
            try { report["log"] = (await game.SendAsync("log", new JsonObject { ["since"] = log }))?["lines"]?.DeepClone(); }
            catch (Exception e) when (e is QaException or QaUnreachableException) { report["log"] = "failed: " + e.Message; }
        }
        var (reproduced, summary) = HearingRules.Conclude(rows.Select(r => ((string?)r!["camera"], (string)r["verdict"]!)).ToList(), Views(o.Camera), conditions);
        report["reproduced"] = reproduced;
        report["aborted"] = aborted;
        report["summary"] = aborted == null ? summary : $"stopped early ({aborted}); so far: {summary}";
        return report;
    }

    private async Task SetUp(SilenceOptions o, JsonObject report)
    {
        var state = await Send("state");
        NoPreview(state);
        closeWindow = (bool?)state["windowOpen"] == false;
        if ((bool?)state["transportEnabled"] != true) throw new Abort("Penumbra or the character isn't ready");
        if ((string?)state["engine"] is "Playing" or "Switching") { await Send("stop"); await Until(s => (string?)s["engine"] == "Idle", StartLimit, "the song didn't stop"); }
        await Send("window", new() { ["open"] = true });   // autoplay runs only while it's open
        await Send("set", new() { ["name"] = "game-background-sound", ["value"] = true });
        // The zone music stays on: the song plays through the same channel, so muting it silences the song too. If the user has it
        // muted, it's unmuted for the run. A song has to be clearly louder than the zone music.
        await Send("set", new() { ["name"] = "game-bgm-muted", ["value"] = false });

        var ids = o.Ids.ToList();
        if (ids.Count == 0)
        {
            var songs = await Send("songs", new() { ["random"] = true, ["minLength"] = 60, ["limit"] = o.Switches + 1 });
            ids = songs["songs"]!.AsArray().Select(s => (string)s!["id"]!).ToList();
        }
        if (ids.Count < 2) throw new Abort("fewer than two songs to switch between");
        while (ids.Count < o.Switches + 1) ids.AddRange(ids.Take(o.Switches + 1 - ids.Count).ToList());
        report["ids"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray());
        await Send("queue-clear");
        await Send("queue-add", new() { ["ids"] = new JsonArray(ids.Select(i => (JsonNode)i).ToArray()) });

        if (o.Delay is { } seconds) await Send("delay", new() { ["seconds"] = seconds });
        if (o.Dances) await PickDances(report);

        // Each camera view gets its own floor: what the game's sound is heard from can move with it.
        foreach (var view in Views(o.Camera))
        {
            await Look(view);
            await CleanFloor();
            NoPreview(await Send("state"));
            var floor = await Hear(Listen);
            NoPreview(await Send("state"));
            if (floor.Sessions == 0) throw new Abort("Windows shows no audio session for the game");
            thresholds[view ?? ""] = HearingRules.Threshold(floor.Peaks);
        }
        report["thresholds"] = new JsonObject(thresholds.Select(t => KeyValuePair.Create(t.Key.Length == 0 ? "any" : t.Key, (JsonNode?)t.Value)));
    }

    // Every song gets another dance than the one before it, from the group with the most dances. All of them replace the same
    // animation file: a dance for another emote would leave this one without a song.
    private async Task PickDances(JsonObject report)
    {
        var group = (await Send("dances"))["groups"]!.AsArray().Where(g => (string?)g!["type"] == "Single").MaxBy(g => With(g!).Count);
        var options = group == null ? [] : With(group).OrderBy(_ => Random.Shared.Next()).ToList();
        if (options.Count < 2) throw new Abort("no dance group with two dances to switch between");
        var queue = (await Send("state"))["queue"]!.AsArray();
        for (int i = 0; i < queue.Count; i++)
            await Send("queue-dance", new() { ["entry"] = (string?)queue[i]!["entry"], ["mod"] = (string?)group!["mod"], ["group"] = (string?)group["group"], ["option"] = options[i % options.Count] });
        report["dances"] = new JsonArray(queue.Select((_, i) => (JsonNode)options[i % options.Count]).ToArray());

        static List<string> With(JsonNode g) => g["options"]!.AsArray().SelectMany(x => x!["dances"]!.AsArray().Select(d => (File: (string)d!, Name: (string)x["name"]!)))
            .GroupBy(x => x.File, x => x.Name).MaxBy(x => x.Count())?.ToList() ?? [];
    }

    private static IReadOnlyList<string?> Views(string? camera) => camera == "alternate" ? ["toward", "away"] : [camera];

    // An idle engine doesn't mean silence: a song can play on after a reload or a closed window. Play then Stop redraws it away.
    private async Task CleanFloor()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (!EmitterPlaying(await Send("sound"))) return;
            if (attempt == 1) break;
            await Send("play");
            await Until(s => (string?)s["engine"] == "Playing", StartLimit, "the song didn't start");
            await delay(Second);
            await Send("stop");
            await Until(s => (string?)s["engine"] == "Idle", StartLimit, "the song didn't stop");
            await delay(Settle);
        }
        throw new Abort("floor-not-clean: a song still plays with cue stopped");
    }

    private async Task Switches(SilenceOptions o)
    {
        string? entry = null;
        for (int i = 0; i <= o.Switches; i++)
        {
            var views = Views(o.Camera);
            string? view = views[i % views.Count];
            await Look(view);
            var before = await Send("sound");
            string trigger = i == 0 ? "play" : o.Autoplay ? "autoplay" : "next";
            var limit = StartLimit;
            if (i == 0)
            {
                var queue = (await Send("state"))["queue"]!.AsArray();
                await Send("play", new() { ["entry"] = (string?)queue[0]!["entry"] });
            }
            else if (!o.Autoplay) await Send("next");
            else
            {
                var now = await Send("state");
                if ((double?)now["length"] is not { } length) { rows.Add(Row(i, trigger, view, now, "skipped-unknown-length")); await Send("next"); trigger = "next"; }
                else
                {
                    if (!o.Natural) await Send("seek", new() { ["seconds"] = Math.Max(0, length - AutoplayTail) });
                    limit += TimeSpan.FromSeconds(length - (double)now["elapsed"]!);
                }
            }
            string? last = entry;
            // An autoplay switch comes some time after `before` was read (a whole song, played out): keep the latest reading
            // that was certainly still the old song, so what the user or the jump did meanwhile isn't blamed on the switch.
            JsonNode? unconfirmed = null;
            var started = await Until(s => (string?)s["engine"] == "Playing" && (string?)s["entry"] != last, limit, null, trigger != "autoplay" ? null : async s =>
            {
                if ((string?)s["engine"] != "Playing" || (string?)s["entry"] != last) { unconfirmed = null; return; }
                before = unconfirmed ?? before;
                unconfirmed = await Send("sound");
            });
            if (started == null)
            {
                var stuck = await Send("state");
                rows.Add(Row(i, trigger, view, stuck, "not-started"));
                entry = (string?)stuck["entry"];
                continue;
            }
            entry = (string?)started["entry"];
            await delay(i == 0 ? SettleFromStop : Settle);
            rows.Add(await Sample(i, trigger, view, before));
            say?.Invoke($"{i}/{o.Switches} {trigger}: {rows[^1]!["verdict"]}");
        }
    }

    private async Task<JsonObject> Sample(int i, string trigger, string? view, JsonNode before)
    {
        float threshold = thresholds[view ?? ""];
        var first = await Send("state");
        NoPreview(first);
        var sound = await Send("sound");
        string? audioError = null;
        var heard = await TryHear(Listen);
        if (HearingRules.Judge(heard.Peaks, threshold) != Heard.Yes) heard = await TryHear(ListenAgain);   // a quiet intro isn't silence
        var second = await Send("state");
        NoPreview(second);   // started while listening: what was heard may have been that
        var after = await Send("sound");
        bool? wanted = view == null ? null : view == "toward";
        var facts = new SwitchFacts
        {
            BarMoves = (string?)second["engine"] == "Playing" && (string?)first["entry"] == (string?)second["entry"] && (double?)second["elapsed"] > (double?)first["elapsed"],
            Heard = HearingRules.Judge(heard.Peaks, threshold),
            DancingBefore = i == 0 ? null : (bool?)before["character"]?["emoteLoop"],
            DancingAfter = (bool?)after["character"]?["emoteLoop"],
            HasDrawObject = (bool?)after["character"]?["drawObject"],
            Blocked = Blocked(after, heard),
            HooksReady = (string?)after["hooks"] == "Ready",
            EmitterPlaying = EmitterPlaying(after),
            ConditionHeld = wanted == null || (OnScreen(before) == wanted && OnScreen(sound) == wanted && OnScreen(after) == wanted),
        };
        var row = Row(i, trigger, view, second, HearingRules.Verdict(facts));
        row["level"] = new JsonObject
        {
            ["median"] = HearingRules.Percentile(heard.Peaks, 0.5), ["p90"] = HearingRules.Percentile(heard.Peaks, 0.9),
            ["max"] = heard.Peaks.Count == 0 ? 0 : heard.Peaks.Max(), ["threshold"] = threshold,
        };
        row["dancingBefore"] = facts.DancingBefore;
        row["dancingAfter"] = facts.DancingAfter;
        row["onScreen"] = OnScreen(after);
        row["blocked"] = facts.Blocked;
        row["audioError"] = audioError;
        row["sound"] = after.DeepClone();
        return row;

        // A meter that failed measured nothing: unclear, not silent.
        async Task<Listening> TryHear(TimeSpan time)
        {
            try { return await Hear(time); }
            catch (Exception e) when (e is not (Abort or OperationCanceledException))
            {
                audioError = e.GetType().Name + ": " + e.Message;
                await delay(time);   // so the bar still gets its time to move
                return new Listening([], 1, false, 1);
            }
        }
    }

    private static JsonObject Row(int i, string trigger, string? view, JsonNode state, string verdict) => new()
    {
        ["switch"] = i, ["trigger"] = trigger, ["camera"] = view, ["verdict"] = verdict, ["at"] = DateTimeOffset.Now.ToString("HH:mm:ss"),
        ["song"] = state["song"]?["name"]?.DeepClone(), ["id"] = state["song"]?["id"]?.DeepClone(), ["engine"] = state["engine"]?.DeepClone(),
        ["elapsed"] = state["elapsed"]?.DeepClone(), ["message"] = state["message"]?.DeepClone(), ["warnings"] = state["warnings"]?.DeepClone(),
    };

    /// <summary>A sound setting that explains silence by itself. The IsSnd* options are mutes: true is off.</summary>
    internal static string? Blocked(JsonNode sound, Listening heard)
    {
        var config = sound["config"];
        var manager = sound["manager"];
        if (heard.Sessions == 0) return "the game has no Windows audio session";
        if (heard.MixerMuted || heard.MixerVolume == 0) return "the game is muted in the Windows volume mixer";
        if ((bool?)config?["IsSndMaster"] == true || (uint?)config?["SoundMaster"] == 0) return "the game's master volume is off";
        if ((bool?)config?["IsSndBgm"] == true || (uint?)config?["SoundBgm"] == 0) return "the game's music (BGM) is off, and the song plays through it";
        if ((uint?)config?["SoundPlayer"] == 0) return "the game's volume for your own character's sounds is 0";
        if ((bool?)manager?["windowInactive"] == true && ((bool?)config?["IsSoundAlways"] == false || (bool?)config?["IsSoundBgmAlways"] == false))
            return "the game is in the background and is set not to play music there";
        return null;
    }

    internal static bool EmitterPlaying(JsonNode sound) => sound["emitters"] is JsonArray list && list.Any(e => (bool?)e?["playing"] == true);

    private static bool? OnScreen(JsonNode sound) => (bool?)sound["character"]?["onScreen"];

    private void NoPreview(JsonNode state)
    {
        if ((string?)state["preview"] is not ("Playing" or "Loading")) return;
        closeWindow = false;   // closing it would stop the user's preview
        throw new Abort("preview-playing: Headphone mode is on, and it would be heard as the song");
    }

    private async Task Look(string? view)
    {
        if (view == null) return;
        bool wanted = view == "toward";
        if (OnScreen(await Send("sound")) == wanted) return;
        try { await Send("camera", new() { ["to"] = view }); return; }
        catch (QaException e) when (e.Error is QaError.Refused or QaError.NotReady)
        {
            say?.Invoke(wanted ? "Please turn the camera so your character is on screen." : "Please scroll all the way in to first person (your character off screen).");
        }
        for (var waited = TimeSpan.Zero; waited < userWait; waited += Second)
        {
            await delay(Second);
            if (OnScreen(await Send("sound")) == wanted) return;
        }
        throw new Abort($"condition-not-met: the camera never went {view}");
    }

    private async Task<Listening> Hear(TimeSpan time)
    {
        Beat();
        return await meter.ListenAsync(time);
    }

    private async Task<JsonNode?> Until(Func<JsonNode, bool> met, TimeSpan limit, string? orElse, Func<JsonNode, Task>? meanwhile = null)
    {
        for (var waited = TimeSpan.Zero; waited <= limit; waited += Second / 2)
        {
            var state = await Send("state");
            if (met(state)) return state;
            if (meanwhile != null) await meanwhile(state);
            await delay(Second / 2);
        }
        return orElse == null ? null : throw new Abort(orElse);
    }

    private async Task<JsonNode> Send(string op, JsonObject? args = null)
    {
        Beat();
        var reply = await game.SendAsync(op, args) ?? new JsonObject();
        if (op == "state" && instance != null && ((string?)reply["instance"] != instance || (string?)reply["module"] != module))
            throw new Abort("build-changed: another build of the plugin was loaded during the run");
        return reply;
    }

    private void Beat()
    {
        stop.ThrowIfCancellationRequested();
        if (!keepLease()) throw new Abort("lease-lost");
    }
}
