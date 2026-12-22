using System.Text.Json.Nodes;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

public class QaScenarioTests
{
    /// <summary>A game with a queue, a dance and a camera; <see cref="SilentOn"/> songs start without sound.</summary>
    private sealed class FakeGame : IQaClient, IAudioMeter
    {
        public readonly List<string> Ops = new();
        public readonly HashSet<int> SilentOn = new();
        public Func<double> Length = () => 100;
        public bool CameraWorks = true, Preview, StaleSong, StaleStays, Dancing = true, HearNothing, OnScreen = true;
        public bool Open;
        public string Instance = "one";
        public double Time;
        public Action<FakeGame>? OnNext, OnListen;
        public Action<FakeGame, double>? OnTime;
        public readonly List<string> Dances = new();
        private readonly List<string> queue = new();
        private int index = -1;
        private double startedAt;
        private bool Playing => index >= 0;

        public Task Delay(TimeSpan t)
        {
            Time += t.TotalSeconds;
            OnTime?.Invoke(this, Time - startedAt);
            while (Playing && Time >= startedAt + Length() && index + 1 < queue.Count) Start(index + 1, startedAt + Length());
            return Task.CompletedTask;
        }

        private void Start(int i, double at) { (index, startedAt) = (i, at); StaleSong = false; }

        private bool Sounding => (Playing && !SilentOn.Contains(index)) || StaleSong;

        public Task<Listening> ListenAsync(TimeSpan time)
        {
            Ops.Add("listen");
            OnListen?.Invoke(this);
            float level = Sounding && !HearNothing ? 0.2f : 0.001f;
            Time += time.TotalSeconds;
            return Task.FromResult(new Listening(Enumerable.Repeat(level, 20).ToList(), 1, false, 1));
        }

        public Task<JsonNode?> SendAsync(string op, JsonObject? args = null)
        {
            args = args == null ? null : Wire.Trip(args).AsObject();
            Ops.Add(op + (args is { Count: > 0 } && op is "set" or "camera" or "seek" ? " " + string.Join(" ", args!.Select(a => a.Value?.ToString())) : ""));
            switch (op)
            {
                case "songs": return Reply(new JsonObject { ["songs"] = new JsonArray(Enumerable.Range(0, (int)args!["limit"]!).Select(i => (JsonNode)new JsonObject { ["id"] = "s" + i }).ToArray()) });
                case "queue-clear": queue.Clear(); break;
                case "dances":
                    static JsonNode D(string name, params string[] files) => new JsonObject { ["name"] = name, ["files"] = files.Length > 0, ["dances"] = new JsonArray(files.Select(f => (JsonNode)f).ToArray()) };
                    return Reply(new JsonObject { ["groups"] = new JsonArray(
                        new JsonObject { ["mod"] = "Few", ["group"] = "G", ["type"] = "Single", ["options"] = new JsonArray(D("only", "a.pap")) },
                        new JsonObject { ["mod"] = "Many", ["group"] = "G", ["type"] = "Single", ["options"] = new JsonArray(D("Off"), D("x", "a.pap"), D("y", "a.pap"), D("other emote", "b.pap")) }) });
                case "queue-dance": Dances.Add($"{args!["mod"]}/{args["option"]}@{args["entry"]}"); break;
                case "queue-add": queue.AddRange(args!["ids"]!.AsArray().Select(i => (string)i!)); break;
                case "play": Start(args?["entry"] is { } e ? int.Parse(((string)e!)[1..]) : 0, Time); break;
                case "next": Start(index + 1, Time); OnNext?.Invoke(this); break;
                case "seek": startedAt = Time - (double)args!["seconds"]!; break;
                case "stop": index = -1; StaleSong = StaleStays; break;
                case "camera":
                    if (!CameraWorks) throw new QaException(QaError.Refused, "no");
                    OnScreen = (string)args!["to"]! == "toward";
                    break;
                case "window": Open = (bool)args!["open"]!; break;
                case "restore": index = -1; return Reply(new JsonObject { ["stopped"] = true });
                case "log": return Reply(new JsonObject { ["last"] = 5, ["lines"] = new JsonArray("a line") });
                case "sound":
                    return Reply(new JsonObject
                    {
                        ["hooks"] = "Ready", ["emitters"] = new JsonArray(new JsonObject { ["playing"] = Sounding }),
                        ["config"] = new JsonObject { ["IsSndMaster"] = false, ["SoundMaster"] = 100u, ["SoundPlayer"] = 100u },
                        ["character"] = new JsonObject { ["emoteLoop"] = Dancing && Playing, ["drawObject"] = true, ["onScreen"] = OnScreen },
                    });
            }
            return Reply(new JsonObject
            {
                ["module"] = "m", ["instance"] = Instance, ["windowOpen"] = Open, ["build"] = 1, ["transportEnabled"] = true, ["preview"] = Preview ? "Playing" : "Idle",
                ["engine"] = Playing ? "Playing" : "Idle", ["entry"] = Playing ? "e" + index : null, ["elapsed"] = Playing ? Time - startedAt : 0,
                ["length"] = double.IsNaN(Length()) ? null : Length(), ["song"] = Playing ? new JsonObject { ["name"] = queue[index], ["id"] = queue[index] } : null,
                ["queue"] = new JsonArray(queue.Select((_, i) => (JsonNode)new JsonObject { ["entry"] = "e" + i }).ToArray()),
            });
        }

        private static Task<JsonNode?> Reply(JsonNode n) => Task.FromResult<JsonNode?>(Wire.Trip(n));
    }

    private static Task<JsonObject> Run(FakeGame g, SilenceOptions o, Func<bool>? keep = null, CancellationToken stop = default) =>
        new SilenceScenario(g, g, keep ?? (() => true), g.Delay, stop, userWait: TimeSpan.FromSeconds(3)).RunAsync(o);

    private static SilenceOptions Next(int n = 3, string? camera = null) => new(n, false, false, camera, []);

    [Fact] // [EDGE-song-start-log-18]
    public async Task Dances_EverySongGetsAnotherDanceForTheSameEmote()
    {
        var g = new FakeGame();
        var r = await Run(g, new SilenceOptions(3, true, false, null, [], Dances: true, Delay: 0));
        Assert.Null((string?)r["aborted"]);
        Assert.Contains("a new dance each song, delay 0 s", (string)r["summary"]!);
        Assert.Equal(4, g.Dances.Count);
        Assert.All(g.Dances, d => Assert.Matches("^Many/[xy]@e", d));   // never the Off option, nor another emote's dance
        Assert.All(g.Dances.Zip(g.Dances.Skip(1)), p => Assert.NotEqual(p.First.Split('@')[0], p.Second.Split('@')[0]));
    }

    private static string[] Verdicts(JsonObject r) => r["rows"]!.AsArray().Select(x => (string)x!["verdict"]!).ToArray();

    [Fact] // [AC-qa-harness-8]
    public async Task FlagsTheSilentSwitch_NamesTheConditions_AndPutsTheGameBack()
    {
        var g = new FakeGame();
        g.SilentOn.Add(2);
        var r = await Run(g, Next(3, "alternate"));
        Assert.Equal(new[] { "heard", "heard", "silent-no-emitter", "heard" }, Verdicts(r));
        Assert.Equal(new[] { "toward", "away", "toward", "away" }, r["rows"]!.AsArray().Select(x => (string)x!["camera"]!));
        Assert.True((bool)r["reproduced"]!);
        Assert.Contains("reproduced: 1 of 4", (string)r["summary"]!);
        Assert.Contains("camera alternate", (string)r["summary"]!);
        Assert.Contains("set game-bgm-muted false", g.Ops);   // the song plays through the music channel
        Assert.DoesNotContain("set game-bgm-muted true", g.Ops);
        Assert.Contains("restore", g.Ops);
        Assert.False(g.Open);   // as it was
        Assert.Equal(new[] { "restore", "window", "log" }, g.Ops.TakeLast(3));   // the song stops while the window is still open
        var opened = new FakeGame { Open = true };
        await Run(opened, Next(1));
        Assert.True(opened.Open);
        Assert.Equal("a line", (string)r["log"]![0]!);
        Assert.Equal(4, r["ids"]!.AsArray().Count);

        var clean = await Run(new FakeGame(), Next(2, "toward"));
        Assert.False((bool)clean["reproduced"]!);
        Assert.StartsWith("not reproduced under Next, camera toward", (string)clean["summary"]!);
    }

    [Fact] // [AC-qa-harness-8]
    public async Task NothingHeard_IsInconclusive()
    {
        var r = await Run(new FakeGame { HearNothing = true }, Next());
        Assert.All(Verdicts(r), v => Assert.Equal("silent-emitter-active", v));
        Assert.False((bool)r["reproduced"]!);
        Assert.StartsWith("inconclusive", (string)r["summary"]!);
    }

    [Theory] // [AC-qa-harness-8]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Autoplay_JumpsNearTheEnd_NaturalPlaysOut(bool natural)
    {
        var g = new FakeGame();
        var r = await Run(g, new SilenceOptions(2, true, natural, null, []));
        Assert.Equal(new[] { "heard", "heard", "heard" }, Verdicts(r));
        Assert.DoesNotContain("next", g.Ops);
        Assert.Equal(natural ? 0 : 2, g.Ops.Count(o => o == "seek 92"));
        Assert.Equal(natural, g.Time > 200);
    }

    [Theory] // [AC-qa-harness-8]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADanceThatEndedBeforeTheAutoplaySwitch_IsNotBlamedOnIt(bool before)
    {
        var g = new FakeGame();
        g.SilentOn.Add(1);
        // The user moves halfway through the first song, or the switch itself ends the dance.
        g.OnTime = (x, at) => x.Dancing = before ? x.Time < 60 : x.Time < 100 || at > 50;
        var r = await Run(g, new SilenceOptions(1, true, true, null, []));
        Assert.Equal(before ? "not-dancing" : "silent-dance-lost", Verdicts(r)[1]);
    }

    [Fact] // [EDGE-qa-harness-12]
    public async Task ACameraMovedBeforeTheSwitch_IsConditionNotMet()
    {
        var g = new FakeGame();
        g.OnTime = (x, at) => x.OnScreen = at is not (> 60 and < 100);   // away until the very switch, back after it
        var r = await Run(g, new SilenceOptions(1, true, true, "toward", []));
        Assert.Equal("condition-not-met", Verdicts(r)[1]);
        Assert.Contains("1 couldn't be judged", (string)r["summary"]!);
    }

    [Fact] // [EDGE-qa-harness-14][EDGE-qa-harness-15]
    public async Task PreviewStartedWhileListening_IsNeverHeardAsTheSong_AndADeadDeviceStillReports()
    {
        int n = 0;
        var g = new FakeGame { OnListen = x => x.Preview = ++n == 2 };
        var r = await Run(g, Next());
        Assert.StartsWith("preview-playing", (string)r["aborted"]!);
        Assert.Empty(Verdicts(r));

        n = 0;
        g = new FakeGame { OnListen = _ => { if (++n > 2) throw new System.Runtime.InteropServices.COMException("device gone"); } };
        r = await Run(g, Next());
        Assert.Equal(new[] { "heard", "unclear", "unclear", "unclear" }, Verdicts(r));
        Assert.Contains("device gone", (string)r["rows"]![1]!["audioError"]!);

        g = new FakeGame { OnListen = _ => throw new System.Runtime.InteropServices.COMException("device gone") };
        r = await Run(g, Next());
        Assert.Contains("device gone", (string)r["aborted"]!);
        Assert.Contains("restore", g.Ops);
    }

    [Fact] // [AC-qa-harness-8]
    public void Conclusions_ClaimOnlyWhatWasMeasured()
    {
        string?[] both = ["toward", "away"];
        static (string?, string)[] Rows(params string[] v) => v.Select((x, i) => ((string?)(i % 2 == 0 ? "toward" : "away"), x)).ToArray();
        Assert.StartsWith("not reproduced", HearingRules.Conclude(Rows("heard", "heard"), both, "c").Summary);
        foreach (var bad in new[] { "unclear", "blocked", "not-dancing", "condition-not-met", "not-started" })
        {
            var (reproduced, summary) = HearingRules.Conclude(Rows("heard", bad, "heard", bad), both, "c");
            Assert.False(reproduced);
            Assert.StartsWith("inconclusive: no song start could be judged with the camera away", summary);
        }
        Assert.Contains("1 couldn't be judged", HearingRules.Conclude(Rows("heard", "heard", "unclear"), both, "c").Summary);
        var (yes, text) = HearingRules.Conclude(Rows("heard", "silent-no-emitter"), both, "c");
        Assert.True(yes);
        Assert.Contains("1 with the camera away", text);
    }

    [Fact] // [EDGE-qa-harness-13]
    public async Task LeaseLostOrBuildChanged_StopsWithWhatItHas()
    {
        var g = new FakeGame { OnNext = x => x.Instance = "two" };
        var r = await Run(g, Next());
        Assert.StartsWith("build-changed", (string)r["aborted"]!);
        Assert.Single(Verdicts(r));
        Assert.Contains("restore", g.Ops);

        bool mine = true;
        g = new FakeGame { OnNext = _ => mine = false };
        r = await Run(g, Next(), () => mine);
        Assert.Equal("lease-lost", (string)r["aborted"]!);
        Assert.NotNull(r["restore"]);

        using var stop = new CancellationTokenSource();
        g = new FakeGame { OnNext = _ => stop.Cancel() };
        r = await Run(g, Next(), stop: stop.Token);
        Assert.Equal("cancelled", (string)r["aborted"]!);
        Assert.Contains("restore", g.Ops);
    }

    [Fact] // [EDGE-qa-harness-12]
    public async Task ACameraTheGameWontMove_WaitsForTheUser_ThenStops()
    {
        var g = new FakeGame { CameraWorks = false };
        var r = await Run(g, Next(1, "away"));
        Assert.StartsWith("condition-not-met", (string)r["aborted"]!);
        Assert.Empty(Verdicts(r));

        g = new FakeGame { CameraWorks = false, OnScreen = false };   // the user has done it
        Assert.Equal(new[] { "heard", "heard" }, Verdicts(await Run(g, Next(1, "away"))));
    }

    [Fact] // [EDGE-qa-harness-14][EDGE-qa-harness-15]
    public async Task PreviewOrDirtyFloor_NeverMeasures()
    {
        var g = new FakeGame { Preview = true };
        Assert.StartsWith("preview-playing", (string)(await Run(g, Next()))["aborted"]!);
        Assert.DoesNotContain("listen", g.Ops);

        g = new FakeGame { StaleSong = true };   // a song still sounding with the engine idle: Play then Stop clears it
        Assert.Equal(4, Verdicts(await Run(g, Next())).Length);

        g = new FakeGame { StaleSong = true, StaleStays = true };
        Assert.StartsWith("floor-not-clean", (string)(await Run(g, Next()))["aborted"]!);
        Assert.DoesNotContain("listen", g.Ops);
    }

    [Theory] // [AC-qa-harness-7][AC-qa-harness-8]
    [InlineData("heard", true, "Yes", true, true, true, null, true, true)]
    [InlineData("heard", true, "Yes", false, false, true, "x", true, true)]
    [InlineData("not-started", false, "Yes", true, true, true, null, true, true)]
    [InlineData("not-dancing", true, "No", false, false, true, null, true, false)]
    [InlineData("not-dancing", true, "No", null, false, true, null, true, false)]
    [InlineData("not-dancing", true, "No", true, true, false, null, true, false)]
    [InlineData("silent-dance-lost", true, "No", true, false, true, null, true, false)]
    [InlineData("blocked", true, "No", true, true, true, "muted", true, true)]
    [InlineData("unclear", true, "Unclear", true, true, true, null, true, true)]
    [InlineData("unclear", true, "No", true, null, null, null, true, true)]
    [InlineData("silent-emitter-active", true, "No", true, true, true, null, true, true)]
    [InlineData("silent-no-emitter", true, "No", true, true, true, null, true, false)]
    [InlineData("silent-emitter-unknown", true, "No", true, true, true, null, false, false)]
    public void Verdicts_Table(string verdict, bool bar, string heard, bool? before, bool? after, bool? drawn, string? blocked, bool hooks, bool emitter)
    {
        var f = new SwitchFacts { BarMoves = bar, Heard = Enum.Parse<Heard>(heard), DancingBefore = before, DancingAfter = after, HasDrawObject = drawn, Blocked = blocked, HooksReady = hooks, EmitterPlaying = emitter };
        Assert.Equal(verdict, HearingRules.Verdict(f));
        Assert.Equal("condition-not-met", HearingRules.Verdict(f with { ConditionHeld = false }));
    }

    [Fact] // [AC-qa-harness-7]
    public void Levels_AgainstTheFloor()
    {
        static float[] Of(float v, int n) => Enumerable.Repeat(v, n).ToArray();
        Assert.Equal(HearingRules.Silence, HearingRules.Threshold(Of(0, 20)));
        Assert.Equal(0.04f, HearingRules.Threshold(Of(0.02f, 20)), 5);
        Assert.Equal(Heard.Yes, HearingRules.Judge(Of(0.1f, 20), 0.04f));
        Assert.Equal(Heard.No, HearingRules.Judge([.. Of(0.01f, 19), 0.5f], 0.04f));     // one click isn't a song
        Assert.Equal(Heard.Unclear, HearingRules.Judge([.. Of(0.01f, 14), .. Of(0.5f, 6)], 0.04f));
        Assert.Equal(Heard.Unclear, HearingRules.Judge([], 0.04f));
    }

    [Fact] // [AC-qa-harness-8]
    public void Blocked_NamesTheSetting()
    {
        static JsonObject S(uint master = 100, uint self = 100, bool mute = false, bool away = false, bool plays = true, bool always = true, uint music = 100, bool musicMuted = false) => new()
        {
            ["config"] = new JsonObject { ["IsSndMaster"] = mute, ["SoundMaster"] = master, ["SoundPlayer"] = self, ["IsSoundAlways"] = always, ["IsSoundBgmAlways"] = plays, ["SoundBgm"] = music, ["IsSndBgm"] = musicMuted },
            ["manager"] = new JsonObject { ["windowInactive"] = away },
        };
        var ok = new Listening([0], 1, false, 1);
        Assert.Null(SilenceScenario.Blocked(S(), ok));
        Assert.Null(SilenceScenario.Blocked(S(away: true), ok));
        Assert.Contains("background", SilenceScenario.Blocked(S(away: true, plays: false), ok));
        Assert.Contains("background", SilenceScenario.Blocked(S(away: true, always: false), ok));
        Assert.Null(SilenceScenario.Blocked(S(always: false), ok));
        Assert.Contains("(BGM) is off", SilenceScenario.Blocked(S(music: 0), ok));
        Assert.Contains("(BGM) is off", SilenceScenario.Blocked(S(musicMuted: true), ok));
        Assert.Contains("own character", SilenceScenario.Blocked(S(self: 0), ok));
        Assert.Contains("master", SilenceScenario.Blocked(S(master: 0), ok));
        Assert.Contains("master", SilenceScenario.Blocked(S(mute: true), ok));
        Assert.Contains("mixer", SilenceScenario.Blocked(S(), ok with { MixerMuted = true }));
        Assert.Contains("session", SilenceScenario.Blocked(S(), ok with { Sessions = 0 }));
    }
}
