using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Qa;

/// <summary>The harness's command line: JSON on stdout, anything else on stderr (docs/qa-harness.md).</summary>
internal static class Program
{
    private const int Done = 0, Error = 1, Usage = 2, TimedOut = 3, LeaseHeld = 4;

    private const string Help = """
        cue-qa <command> [--owner name] [--pid n]
          status | acquire [--minutes n] [--wait seconds] | renew | release [--user-said-ok]
          deploy [--worktree path] [--plugin-dir path] [--user-said-ok]
          hello | state | sound | log [--since id] | songs [--text t] [--random] [--min-length s] [--limit n]
          queue-add --ids a,b,c | queue-clear | play [--entry id] | next | prev | stop | seek --seconds s
          window --open true|false | set --name n --value true|false | camera --to away|toward|restore | restore
          screenshot [--window name] [--tab label|number] [--tall]
          wait --for ready|playing|idle|switched [--timeout seconds]
          hear [--seconds n]
          silence [--switches n] [--mode next|autoplay] [--natural] [--camera toward|away|alternate] [--ids a,b,c]
        """;

    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly HashSet<string> Flags = ["random", "natural", "tall", "user-said-ok"];

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            if (args.Length == 0 || args[0] is "help" or "--help") { Console.Error.WriteLine(Help); return Usage; }
            return await RunAsync(args[0], Parse(args[1..]));
        }
        catch (FormatException e) { Console.Error.WriteLine(e.Message); return Usage; }
        catch (QaUnreachableException e) { return Fail("unreachable", e.Message, Error); }
        catch (QaException e) { return Fail(e.Error, e.Message, e.Error == QaError.NoLease ? LeaseHeld : e.Error == QaError.Timeout ? TimedOut : Error); }
        catch (System.Runtime.InteropServices.COMException e) { return Fail(QaError.Failed, "Windows audio: " + e.Message, Error); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return Fail(QaError.Failed, e.Message, Error); }
    }

    private static Dictionary<string, string> Parse(string[] args)
    {
        var o = new Dictionary<string, string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal)) throw new FormatException("unexpected '" + args[i] + "'");
            string name = args[i][2..];
            o[name] = Flags.Contains(name) ? "true" : i + 1 < args.Length ? args[++i] : throw new FormatException($"--{name} needs a value");
        }
        return o;
    }

    private static async Task<int> RunAsync(string command, Dictionary<string, string> o)
    {
        string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cue-qa");
        string owner = o.GetValueOrDefault("owner") ?? Path.GetFileName(Root(Environment.CurrentDirectory));
        var leases = new LeaseStore(directory, () => DateTimeOffset.Now);
        double Number(string name, double other) => o.TryGetValue(name, out var t) ? double.Parse(t, CultureInfo.InvariantCulture) : other;
        // A release or status must work with no game running, so the process is looked up only when something is sent.
        var game = new Lazy<GameClient>(() => new GameClient(Pid(), owner));
        int Pid() => GameClient.PickGame(GameClient.GamePids(), o.TryGetValue("pid", out var t) ? int.Parse(t, CultureInfo.InvariantCulture) : null);
        var client = new LateClient(game);
        var deployer = new Deployer(directory, leases, client, Deployer.BuildAsync);

        switch (command)
        {
            case "status": return Print(deployer.Status());
            case "acquire":
            {
                var until = DateTime.UtcNow.AddSeconds(Number("wait", 0));
                while (true)
                {
                    var (outcome, lease) = leases.Acquire(owner, (int)Number("minutes", LeaseStore.DefaultMinutes));
                    if (outcome != LeaseOutcome.Held)
                        return Print(new JsonObject { ["lease"] = outcome.ToString(), ["owner"] = lease.Owner, ["expires"] = lease.Expires.ToString("o"), ["next"] = "deploy", ["warning"] = QaProtocol.NoSaveWarning });
                    if (DateTime.UtcNow >= until) return Fail(QaError.NoLease, $"{lease.Owner} has the lease until {lease.Expires:HH:mm:ss}", LeaseHeld);
                    await Task.Delay(1000);
                }
            }
            case "renew":
                return leases.Renew(owner) is { } renewed ? Print(new JsonObject { ["expires"] = renewed.Expires.ToString("o") }) : Fail(QaError.NoLease, "no lease of yours to renew", LeaseHeld);
            case "release": return Print(await deployer.ReleaseAsync(owner, o.ContainsKey("user-said-ok")));
            case "deploy":
            {
                string folder = o.GetValueOrDefault("plugin-dir")
                    ?? Deployer.DevFolder(File.ReadAllText(Path.Combine(Launcher(), "dalamudConfig.json")));
                return Print(await deployer.DeployAsync(owner, Path.GetFullPath(o.GetValueOrDefault("worktree") ?? Root(Environment.CurrentDirectory)), folder, o.ContainsKey("user-said-ok")));
            }
            case "wait": return await WaitAsync(client, leases, owner, o.GetValueOrDefault("for") ?? "ready", TimeSpan.FromSeconds(Number("timeout", 60)));
            case "hear":
            {
                async Task NoPreview()
                {
                    if ((string?)(await client.SendAsync("state"))?["preview"] is "Playing" or "Loading") throw new QaException(QaError.PreviewPlaying, "Headphone mode is playing: it would be heard as the game");
                }
                await NoPreview();
                Keep(leases, owner)();
                var l = await new AudioMeter(Pid()).ListenAsync(TimeSpan.FromSeconds(Math.Clamp(Number("seconds", 3), 0.5, 60)));
                await NoPreview();
                return Print(new JsonObject
                {
                    ["sessions"] = l.Sessions, ["median"] = HearingRules.Percentile(l.Peaks, 0.5), ["p90"] = HearingRules.Percentile(l.Peaks, 0.9),
                    ["max"] = l.Peaks.Count == 0 ? 0 : l.Peaks.Max(), ["silent"] = l.Peaks.All(p => p <= HearingRules.Silence), ["mixerMuted"] = l.MixerMuted, ["mixerVolume"] = l.MixerVolume,
                });
            }
            case "silence": return await SilenceAsync(client, leases, owner, directory, Pid(), o);
            case "hello" or "state" or "sound" or "queue-clear" or "next" or "prev" or "stop" or "restore": return await Send(command, []);
            case "log": return await Send(command, new() { ["since"] = (long)Number("since", 0) });
            case "songs": return await Send(command, new() { ["text"] = o.GetValueOrDefault("text"), ["random"] = o.ContainsKey("random"), ["minLength"] = Number("min-length", 0), ["limit"] = (int)Number("limit", 50) });
            case "queue-add": return await Send(command, new() { ["ids"] = Ids(o) });
            case "play": return await Send(command, new() { ["entry"] = o.GetValueOrDefault("entry") });
            case "seek": return await Send(command, new() { ["seconds"] = Number("seconds", double.NaN) is var s && double.IsFinite(s) ? s : throw new FormatException("seek needs --seconds") });
            case "window": return await Send(command, new() { ["open"] = Bool(o, "open") });
            case "set": return await Send(command, new() { ["name"] = o.GetValueOrDefault("name"), ["value"] = Bool(o, "value") });
            case "screenshot": return await Send(command, new() { ["window"] = o.GetValueOrDefault("window"), ["tab"] = o.GetValueOrDefault("tab"), ["tall"] = o.ContainsKey("tall") });
            case "camera": return await Send(command, new() { ["to"] = o.GetValueOrDefault("to") });
            default: Console.Error.WriteLine($"no command '{command}'\n{Help}"); return Usage;
        }

        async Task<int> Send(string op, JsonObject args)
        {
            if (leases.Live()?.Owner == owner) leases.Renew(owner);   // working counts as holding on
            return Print(await client.SendAsync(op, args));
        }
    }

    private sealed class LateClient(Lazy<GameClient> game) : IQaClient
    {
        public Task<JsonNode?> SendAsync(string op, JsonObject? args = null)
        {
            try { return game.Value.SendAsync(op, args); }
            catch (QaException e) when (e.Error == QaError.NotReady) { throw new QaUnreachableException(e.Message); }
        }
    }

    private static bool Bool(Dictionary<string, string> o, string name) =>
        bool.TryParse(o.GetValueOrDefault(name), out bool b) ? b : throw new FormatException($"--{name} must be true or false");

    private static JsonArray Ids(Dictionary<string, string> o) =>
        new((o.GetValueOrDefault("ids") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(i => (JsonNode)i).ToArray());

    /// <summary>Renews at most every 20 s; false once the lease is lost. Someone with no lease only reads, and carries on.</summary>
    private static Func<bool> Keep(LeaseStore leases, string owner, bool needed = false)
    {
        var next = DateTime.MinValue;
        bool had = needed || leases.Live()?.Owner == owner;
        return () =>
        {
            if (!had || DateTime.UtcNow < next) return true;
            next = DateTime.UtcNow.AddSeconds(20);
            return leases.Renew(owner) != null;
        };
    }

    private static async Task<int> WaitAsync(IQaClient game, LeaseStore leases, string owner, string what, TimeSpan timeout)
    {
        if (what is not ("ready" or "playing" or "idle" or "switched")) throw new FormatException("--for must be ready, playing, idle or switched");
        var keep = Keep(leases, owner);
        var end = DateTime.UtcNow + timeout;
        string? first = null;
        bool any = false;
        while (true)
        {
            if (!keep()) return Fail(QaError.NoLease, "the lease was lost while waiting", LeaseHeld);
            JsonNode? s = null;
            try { s = await game.SendAsync("state"); }
            catch (QaUnreachableException) when (what == "ready") { /* still loading */ }
            if (s != null)
            {
                if (!any) (any, first) = (true, (string?)s["entry"]);
                string? engine = (string?)s["engine"];
                if (what switch
                    {
                        "ready" => (bool?)s["transportEnabled"] == true && (int?)s["librarySongs"] > 0,
                        "playing" => engine == "Playing",
                        "idle" => engine == "Idle",
                        _ => engine == "Playing" && (string?)s["entry"] != first,
                    }) return Print(s);
            }
            if (DateTime.UtcNow >= end) return Fail(QaError.Timeout, $"not {what} after {timeout.TotalSeconds:0} s", TimedOut);
            await Task.Delay(500);
        }
    }

    private static async Task<int> SilenceAsync(IQaClient game, LeaseStore leases, string owner, string directory, int pid, Dictionary<string, string> o)
    {
        string mode = o.GetValueOrDefault("mode") ?? "next";
        string? camera = o.GetValueOrDefault("camera");
        int switches = int.Parse(o.GetValueOrDefault("switches") ?? "10", CultureInfo.InvariantCulture);
        if (mode is not ("next" or "autoplay") || camera is not (null or "toward" or "away" or "alternate") || switches is < 1 or > 199) throw new FormatException(Help);
        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
        string dalamudLog = Path.Combine(Launcher(), LogSaver.LogName);
        long from = File.Exists(dalamudLog) ? new FileInfo(dalamudLog).Length : 0;

        var ids = Ids(o).Select(i => (string)i!).ToList();
        var report = await new SilenceScenario(game, new AudioMeter(pid), Keep(leases, owner, needed: true), stop: stop.Token, say: Console.Error.WriteLine)
            .RunAsync(new SilenceOptions(switches, mode == "autoplay", o.ContainsKey("natural"), camera, ids));
        report["gameLog"] = new JsonArray(GameLog(dalamudLog, from).Select(l => (JsonNode)l).ToArray());
        string path = Path.Combine(directory, "reports", $"silence-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, report.ToJsonString(Pretty));
        Print(new JsonObject
        {
            ["summary"] = (string?)report["summary"], ["reproduced"] = (bool?)report["reproduced"], ["report"] = path, ["restore"] = report["restore"]?.DeepClone(),
            ["verdicts"] = new JsonArray(report["rows"]!.AsArray().Select(r => (JsonNode)$"{r!["switch"]} {r["trigger"]} {r["camera"]}: {r["verdict"]}").ToArray()),
        });
        return (string?)report["aborted"] switch { null => Done, "lease-lost" => LeaseHeld, _ => Error };
    }

    /// <summary>The song files' lines in dalamud.log since the run began, without paths or the user's name. None once the log has hit its size cap.</summary>
    private static IEnumerable<string> GameLog(string path, long from)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < from) return [];
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return LogCapture.ReadLines(s, from).Where(l => l.Contains("bpm", StringComparison.OrdinalIgnoreCase) && l.Contains(".scd", StringComparison.OrdinalIgnoreCase))
            .Select(l => LogSaver.UserNames().Where(n => n.Length >= 3).Aggregate(LogText.StripPaths(l), (t, n) => t.Replace(n, LogCapture.UserMark, StringComparison.OrdinalIgnoreCase)))
            .TakeLast(500).ToList();
    }

    private static string Launcher() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher");

    private static string Root(string from)
    {
        for (var d = new DirectoryInfo(from); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "PicklesPlayback.slnx"))) return d.FullName;
        return from;
    }

    private static int Print(JsonNode? data)
    {
        Console.WriteLine(data?.ToJsonString(Pretty) ?? "null");
        return Done;
    }

    private static int Fail(string error, string message, int code)
    {
        Console.WriteLine(QaProtocol.Fail(error, message).ToJsonString(Pretty));
        return code;
    }
}
