using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using PicklesPlayback.Logging;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// Synthetic V6-shaped mods and releases for the DJ mod updater. Pickles' real meta.json is private and this repo is
/// public, so the shapes mirror a Penumbra-installed copy (compact JSON, RequiredFeatures, DefaultData) with made-up content.
/// </summary>
internal static class UpdateFixtures
{
    public const string Ident = "0f9d1c2e-1111-4a5b-8c7d-123456789abc";

    public static string Id(string name) => new Guid(MD5.HashData(Encoding.UTF8.GetBytes(name))).ToString();

    public static JsonObject Option(string name, params (string Game, string File)[] files)
    {
        var f = new JsonObject();
        foreach (var (g, file) in files) f[g] = file;
        return new JsonObject { ["Id"] = Id("opt:" + name), ["Name"] = name, ["Description"] = "", ["Files"] = f, ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray() };
    }

    public static JsonObject Group(string name, string type, int defaultSettings, params JsonObject[] options)
    {
        var opts = new JsonArray();
        foreach (var o in options) opts.Add(o);
        return new JsonObject
        {
            ["Version"] = 0, ["Name"] = name, ["Description"] = "", ["Id"] = Id("grp:" + name), ["Priority"] = 0,
            ["Type"] = type, ["DefaultSettings"] = defaultSettings, ["Options"] = opts,
        };
    }

    public static JsonObject Meta(string version, params JsonObject[] groups)
    {
        var g = new JsonArray();
        foreach (var x in groups) g.Add(x);
        return new JsonObject
        {
            ["FileVersion"] = 4, ["Name"] = "DJ Test Mod", ["Author"] = "Test", ["Description"] = "", ["Image"] = "", ["Version"] = version,
            ["Website"] = "", ["ModTags"] = new JsonArray(), ["Identifier"] = Ident, ["RequiredFeatures"] = new JsonArray("Layout"),
            ["DefaultData"] = new JsonObject { ["Version"] = 0, ["Files"] = new JsonObject(), ["FileSwaps"] = new JsonObject(), ["Manipulations"] = new JsonArray() },
            ["Groups"] = g,
        };
    }

    /// <summary>Compact, as a .pmp install leaves it.</summary>
    public static byte[] Compact(JsonObject meta) =>
        Encoding.UTF8.GetBytes(meta.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

    /// <summary>Release 1's mod: a venue menu, a song playlist, a table texture and a shared file.</summary>
    public static (JsonObject Meta, Dictionary<string, byte[]> Files) V1()
    {
        var meta = Meta("6.45",
            Group("Venue", "Single", 0,
                Option("Off", ("vfx/venue.avfx", "venue/off.avfx")),
                Option("Aurora", ("vfx/venue.avfx", "venue/aurora.avfx"), ("vfx/aurora.tex", "venue/aurora.tex")),
                Option("Nebula", ("vfx/venue.avfx", "venue/nebula.avfx"))),
            Group("Lights", "Multi", 1,
                Option("Spots", ("vfx/spots.avfx", "lights/spots.avfx")),
                Option("Lasers", ("vfx/lasers.avfx", "lights/lasers.avfx"))),
            Group("Table", "Single", 0,
                Option("Pickles Table", ("bg/table.atex", "common/4/eq55.atex"), ("bg/table.mdl", "common/4/table.mdl"))));
        var files = new Dictionary<string, byte[]>
        {
            ["venue/off.avfx"] = B("off"), ["venue/aurora.avfx"] = B("aurora v1"), ["venue/aurora.tex"] = B("aurora tex"),
            ["venue/nebula.avfx"] = B("nebula"), ["lights/spots.avfx"] = B("spots"), ["lights/lasers.avfx"] = B("lasers"),
            ["common/4/eq55.atex"] = B("table picture v1"), ["common/4/table.mdl"] = B("table model v1"),
        };
        return (meta, files);
    }

    public static byte[] B(string s) => Encoding.UTF8.GetBytes(s);

    public static JsonObject Find(JsonObject meta, string group) =>
        meta["Groups"]!.AsArray().OfType<JsonObject>().First(g => g["Name"]!.GetValue<string>() == group);

    public static JsonObject FindOption(JsonObject meta, string group, string option) =>
        Find(meta, group)["Options"]!.AsArray().OfType<JsonObject>().First(o => o["Name"]!.GetValue<string>() == option);

    public static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
}

/// <summary>Publishes releases exactly as Pickles' release tool does (schema 1), into an in-memory update folder.</summary>
internal sealed class FakePublisher
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
    private readonly List<JsonObject> releases = new();

    public int Publish(JsonObject meta, Dictionary<string, byte[]> files, string? version = null, string notes = "")
    {
        int seq = releases.Count + 1;
        var metaBytes = UpdateFixtures.Compact(meta);
        Files[UpdateFormats.ObjectRef(UpdateFixtures.Sha(metaBytes))] = metaBytes;
        var list = new JsonArray();
        foreach (var (path, data) in files.OrderBy(f => f.Key.ToLowerInvariant(), StringComparer.Ordinal))
        {
            string sha = UpdateFixtures.Sha(data);
            Files[UpdateFormats.ObjectRef(sha)] = data;
            list.Add(new JsonObject { ["path"] = path, ["sha256"] = sha, ["size"] = data.Length });
        }
        var manifest = new JsonObject
        {
            ["schema"] = 1, ["seq"] = seq, ["version"] = version ?? meta["Version"]!.GetValue<string>(), ["identifier"] = UpdateFixtures.Ident,
            ["name"] = "DJ Test Mod", ["notes"] = notes, ["meta"] = new JsonObject { ["sha256"] = UpdateFixtures.Sha(metaBytes), ["size"] = metaBytes.Length },
            ["files"] = list,
        };
        var mbytes = Encoding.UTF8.GetBytes(manifest.ToJsonString());
        Files[$"releases/{seq}.json"] = mbytes;
        releases.Add(new JsonObject
        {
            ["seq"] = seq, ["version"] = manifest["version"]!.GetValue<string>(), ["manifest"] = $"releases/{seq}.json",
            ["sha256"] = UpdateFixtures.Sha(mbytes), ["fileCount"] = files.Count, ["totalSize"] = files.Values.Sum(v => v.Length) + metaBytes.Length,
        });
        WriteChannel(seq);
        return seq;
    }

    /// <summary>Points the channel at <paramref name="latest"/> (a rollback when lower).</summary>
    public void WriteChannel(int latest)
    {
        var rel = new JsonArray();
        foreach (var r in releases) rel.Add(r.DeepClone());
        var channel = new JsonObject { ["schema"] = 1, ["identifier"] = UpdateFixtures.Ident, ["name"] = "DJ Test Mod", ["latest"] = latest, ["releases"] = rel };
        Files["channel.json"] = Encoding.UTF8.GetBytes(channel.ToJsonString());
    }
}

/// <summary>An update server over a <see cref="FakePublisher"/>: records every request; can fail on demand.</summary>
internal sealed class FakeUpdateSource(FakePublisher publisher) : IUpdateSource
{
    public List<string> Requests { get; } = new();
    public Func<string, Exception?> FailWith { get; set; } = _ => null;
    public Func<string, byte[], byte[]> Tamper { get; set; } = (_, b) => b;
    /// <summary>Awaited at the start of each download (path, target file, token), to hold it or fail it.</summary>
    public Func<string, string, CancellationToken, Task> BeforeDownload { get; set; } = (_, _, _) => Task.CompletedTask;

    /// <summary>Awaited at the start of each request, after it is recorded.</summary>
    public Func<string, CancellationToken, Task> BeforeGet { get; set; } = (_, _) => Task.CompletedTask;

    public async Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct)
    {
        lock (Requests) Requests.Add(relative);   // downloads run in parallel
        await BeforeGet(relative, ct);
        if (FailWith(relative) is { } e) throw e;
        if (!publisher.Files.TryGetValue(relative, out var data)) throw new HttpRequestException("404 " + relative, null, System.Net.HttpStatusCode.NotFound);
        data = Tamper(relative, data);
        if (data.Length > maxBytes) throw new UpdateException(UpdateProblem.ShaMismatch);
        return data;
    }

    public async Task Download(string relative, string file, long maxBytes, CancellationToken ct)
    {
        await BeforeDownload(relative, file, ct);
        await File.WriteAllBytesAsync(file, await Get(relative, maxBytes, ct), ct);
    }
}

/// <summary>Holds the downloads of chosen paths in <see cref="Body"/> and counts how many are in it at once.</summary>
internal sealed class DownloadGate
{
    /// <summary>A hang guard for waits, never a speed limit.</summary>
    public static readonly TimeSpan Guard = TimeSpan.FromSeconds(30);

    private readonly object sync = new();
    private int entered, inFlight, max;

    /// <summary>What a held download does: its number (1 is the first to come), its path, its target file, its token.</summary>
    public Func<int, string, string, CancellationToken, Task> Body { get; set; } = (_, _, _, ct) => Forever(ct);

    /// <summary>Done once as many downloads as the store allows are held at the same time.</summary>
    public TaskCompletionSource Full { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Entered { get { lock (sync) return entered; } }
    public int InFlight { get { lock (sync) return inFlight; } }
    public int Max { get { lock (sync) return max; } }

    public DownloadGate(FakeUpdateSource source, Func<string, bool> mine) =>
        source.BeforeDownload = async (relative, file, ct) =>
        {
            if (!mine(relative)) return;
            int n;
            lock (sync)
            {
                n = ++entered;
                max = Math.Max(max, ++inFlight);
                if (inFlight == ObjectStore.ParallelFetches) Full.TrySetResult();
            }
            try { await Body(n, relative, file, ct); }
            finally { lock (sync) inFlight--; }
        };

    public static Task Forever(CancellationToken ct) => Task.Delay(Timeout.Infinite, ct);

    public static async Task Until(Func<bool> condition)
    {
        for (var end = DateTime.UtcNow + Guard; !condition(); await Task.Delay(5))
            if (DateTime.UtcNow > end) throw new TimeoutException();
    }
}

/// <summary>
/// Penumbra as its source behaves (Mods/Settings/ModSettings.cs, CollectionStorage.cs): a collection keeps a mod's
/// settings as a list by group position (Single: index, Multi: bitmask); ReloadMod re-reads meta.json and only clamps
/// them, and clears every temporary setting on the mod. Names are matched ordinally.
/// </summary>
internal sealed class PenumbraSettingsSim : IPenumbraModAdmin
{
    public PenumbraStatus Status { get; set; } = PenumbraStatus.Available;
    public string Root { get; }
    public Dictionary<string, string> Mods { get; } = new();
    public Dictionary<Guid, List<long>?> Own { get; } = new();   // null: inherits
    public Dictionary<Guid, TempHolder> Temp { get; } = new();
    public List<string> Calls { get; } = new();
    public int Reloads { get; private set; }
    public int Adds { get; private set; }
    public bool RefusesAdd { get; set; }
    /// <summary>ModList answers null this many more times (a failed call).</summary>
    public int ListFails { get; set; }
    public int SaveCalls { get; private set; }
    /// <summary>Applied to meta.json on each reload (Penumbra writing it from memory).</summary>
    public Func<byte[], byte[]?> RewriteOnReload { get; set; } = _ => null;

    /// <summary>
    /// As Penumbra 1.7.2.1: a reload that leaves the mod with fewer groups than a collection has settings for throws in
    /// SettingList.FixAll (it reads mod.Groups[i] before trimming), so the ReloadMod call fails.
    /// </summary>
    public bool FailsOnFewerGroups { get; set; }
    public Action OnReload { get; set; } = () => { };
    /// <summary>SaveChoice answers false while this says so (Penumbra refusing a write).</summary>
    public Func<string, bool> SaveFails { get; set; } = _ => false;
    /// <summary>The managed threads Penumbra's mod folder and mod list were read on.</summary>
    public System.Collections.Concurrent.ConcurrentBag<int> ReadThreads { get; } = new();
    private JsonArray groups = new();

    public PenumbraSettingsSim(string root, string dir, string name)
    {
        Root = root;
        Mods[dir] = name;
        Load(dir);
    }

    private void Load(string dir)
    {
        var meta = MetaFormat.Parse(File.ReadAllBytes(Path.Combine(Root, dir, "meta.json")));
        groups = meta["Groups"] as JsonArray ?? groups;   // a rewritten meta.json without groups keeps the last ones
    }

    public void Choose(Guid collection, string group, params string[] options)
    {
        var list = Own[collection] ??= groups.Select(_ => 0L).ToList();
        int gi = IndexOf(group);
        var g = groups[gi]!.AsObject();
        var names = g["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
        list[gi] = g["Type"]!.GetValue<string>() == "Multi" ? options.Aggregate(0L, (m, o) => m | 1L << names.IndexOf(o)) : names.IndexOf(options[0]);
    }

    private int IndexOf(string group) => groups.Select((g, i) => (g!["Name"]!.GetValue<string>(), i)).First(x => x.Item1 == group).i;

    public string? ModDirectory() { ReadThreads.Add(Environment.CurrentManagedThreadId); return Root; }
    public IReadOnlyDictionary<string, string>? ModList()
    {
        ReadThreads.Add(Environment.CurrentManagedThreadId);
        if (ListFails <= 0) return Mods;
        ListFails--;
        return null;
    }
    public IReadOnlyDictionary<Guid, string>? Collections() => Own.Keys.ToDictionary(k => k, k => k.ToString());

    /// <summary>True for a collection whose settings can't be read right now.</summary>
    public Func<Guid, bool>? ReadFails { get; set; }

    public Dictionary<string, List<string>>? OwnSettings(Guid collection, string modDirectory, string modName, out bool ok)
    {
        ok = ReadFails?.Invoke(collection) != true;
        if (!ok) return null;
        if (!Own.TryGetValue(collection, out var list) || list == null) return null;
        var result = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (int i = 0; i < groups.Count; i++)
        {
            var g = groups[i]!.AsObject();
            var names = g["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
            long v = i < list.Count ? list[i] : g["DefaultSettings"]!.GetValue<long>();
            result[g["Name"]!.GetValue<string>()] = g["Type"]!.GetValue<string>() == "Multi"
                ? names.Where((_, b) => (v & 1L << b) != 0).ToList()
                : v >= 0 && v < names.Count ? [names[(int)v]] : [];
        }
        return result;
    }

    public bool SaveChoice(Guid collection, string modDirectory, string modName, string group, IReadOnlyList<string> options)
    {
        SaveCalls++;
        Calls.Add($"save {group}={string.Join("+", options)}");
        if (SaveFails(group)) return false;
        var list = Own[collection]!;
        int gi = IndexOf(group);
        while (list.Count <= gi) list.Add(0);
        var g = groups[gi]!.AsObject();
        var names = g["Options"]!.AsArray().Select(o => o!["Name"]!.GetValue<string>()).ToList();
        list[gi] = g["Type"]!.GetValue<string>() == "Multi" ? options.Aggregate(0L, (m, o) => m | 1L << names.IndexOf(o)) : names.IndexOf(options[0]);
        return true;
    }

    /// <summary>As Penumbra: a folder that is there is a success, whether its meta.json loads or not; a listed one isn't loaded twice.</summary>
    public bool AddMod(string modDirectory)
    {
        OnReload();
        Adds++;
        Calls.Add("add");
        if (RefusesAdd || !Directory.Exists(Path.Combine(Root, modDirectory))) return false;
        if (!Mods.ContainsKey(modDirectory) && File.Exists(Path.Combine(Root, modDirectory, "meta.json")))
        {
            Mods[modDirectory] = "DJ Test Mod";
            Load(modDirectory);
        }
        return true;
    }

    /// <summary>As Penumbra: an unlisted mod is an error; one without its meta.json is dropped from the list, which still counts as a success.</summary>
    public bool Reload(string modDirectory, string modName)
    {
        bool listed = Mods.ContainsKey(modDirectory);
        OnReload();
        Reloads++;
        Calls.Add("reload");
        if (!listed) return false;
        var metaPath = Path.Combine(Root, modDirectory, "meta.json");
        if (!File.Exists(metaPath)) { Mods.Remove(modDirectory); return true; }
        if (RewriteOnReload(File.ReadAllBytes(metaPath)) is { } rewritten) File.WriteAllBytes(metaPath, rewritten);
        Load(modDirectory);
        if (FailsOnFewerGroups && Own.Values.Any(l => l != null && l.Count > groups.Count)) return false;
        foreach (var (c, list) in Own)   // FixAll: clamp only, by position
        {
            if (list == null) continue;
            while (list.Count < groups.Count) list.Add(0);
            if (list.Count > groups.Count) list.RemoveRange(groups.Count, list.Count - groups.Count);
            for (int i = 0; i < groups.Count; i++)
            {
                var g = groups[i]!.AsObject();
                int n = g["Options"]!.AsArray().Count;
                if (g["Type"]!.GetValue<string>() == "Multi") list[i] &= (1L << n) - 1;
                else if (list[i] >= n) list[i] = 0;
            }
        }
        Temp.Clear();
        return true;
    }

    public TempHolder TemporaryHolder(Guid collection, string modDirectory, string modName) =>
        Temp.TryGetValue(collection, out var t) ? t : TempHolder.None;

    public bool RemoveOwnTemporary(Guid collection, string modDirectory, string modName)
    {
        Calls.Add("remove-own-temp");
        if (Temp.TryGetValue(collection, out var t) && t.Ours) Temp.Remove(collection);
        return true;
    }
}

internal sealed class FakeEditor : IEditorProcess
{
    public bool IsRunning { get; set; }
    public Func<bool>? RunningProbe { get; set; }
    public bool Running() => RunningProbe?.Invoke() ?? IsRunning;
}

/// <summary>A whole update setup in a temp folder: Penumbra root with one installed DJ mod, a publisher and an updater.</summary>
internal sealed class UpdateEnv : IDisposable
{
    public const string Dir = "DJ Test Mod";
    public string Temp { get; } = Path.Combine(Path.GetTempPath(), "cu-update-" + Guid.NewGuid().ToString("N"));
    public string Root => Path.Combine(Temp, "penumbra");
    public string ModFolder => Path.Combine(Root, Dir);
    public string State => Path.Combine(Temp, "state");
    /// <summary>Outside <see cref="Temp"/>: tests copy that while an updater holds this.</summary>
    public string LockFile => Temp + ".lock";
    /// <summary>The Playlist Editor's backups\textures folder (null: the host has none).</summary>
    public string? EditorTextures { get; set; }
    public FakePublisher Publisher { get; } = new();
    public FakeUpdateSource Source { get; }
    public PenumbraSettingsSim Penumbra { get; private set; } = null!;
    public FakeEditor Editor { get; } = new();
    public FakeLog Log { get; } = new();
    public Configuration Config { get; } = new();
    public bool Song { get; set; }
    public DateTimeOffset Now { get; set; } = new(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
    public List<string> Chat { get; } = new();
    public List<string> SourceUrls { get; } = new();
    public Dictionary<string, string> BuiltIn { get; } = new();
    public int SongChecks { get; set; }
    public Func<int, bool>? SongProbe { get; set; }
    public int Rescans { get; private set; }
    public List<(string Folder, bool On)> Suppressions { get; } = new();
    public Dictionary<string, long?> Free { get; } = new();
    public ModUpdater Updater { get; private set; } = null!;
    /// <summary>Pickles' effect site; the update server's files when null.</summary>
    public IUpdateSource? EffectSite { get; set; }
    /// <summary>Replaces the synchronous background runner, to hold work back.</summary>
    public Func<Func<Task>, Task>? BackgroundHook { get; set; }
    private static Task Sync(Func<Task> work) { work().GetAwaiter().GetResult(); return Task.CompletedTask; }
    public const string Link = "https://dl.example.test/channel.json";

    public UpdateEnv()
    {
        Source = new FakeUpdateSource(Publisher);
        Directory.CreateDirectory(ModFolder);
    }

    /// <summary>Installs the mod as a .pmp install leaves it, with the pointer file, and builds the updater.</summary>
    public UpdateEnv Install(JsonObject meta, Dictionary<string, byte[]> files, bool pointer = true)
    {
        foreach (var (p, d) in files) WriteFile(p, d);
        File.WriteAllBytes(Path.Combine(ModFolder, "meta.json"), UpdateFixtures.Compact(meta));
        if (pointer)
            File.WriteAllText(Path.Combine(ModFolder, UpdateFormats.PointerFile), $"{{\"schema\":1,\"identifier\":\"{UpdateFixtures.Ident}\",\"channel\":\"{Link}\"}}");
        Penumbra = new PenumbraSettingsSim(Root, Dir, "DJ Test Mod");
        Build();
        return this;
    }

    public Action SaveConfig { get; set; } = () => { };

    /// <summary>What ending an effect try answers (null: yes), and how often it was asked.</summary>
    public Func<bool>? ClearTry;
    public int ClearTryCalls;

    /// <summary>A plugin start. The one before is disposed, which changes nothing on disk: it stands for a crash as well.</summary>
    public void Build()
    {
        Updater?.Dispose();
        Updater = NewUpdater(State);
        Updater.Start();
    }

    /// <summary>Another game client on the same mod, while the first runs. The caller disposes it.</summary>
    public ModUpdater SecondClient(string? state = null)
    {
        var second = NewUpdater(state ?? State);
        second.Start();
        return second;
    }

    private ModUpdater NewUpdater(string state) =>
        new(new ModUpdaterHost
        {
            Penumbra = Penumbra, SourceFor = u => { SourceUrls.Add(u); return Source; }, Editor = Editor, SongActive = () => { SongChecks++; return SongProbe?.Invoke(SongChecks) ?? Song; }, LoggedIn = () => true,
            Now = () => Now, Log = Log, StateDirectory = state, LockFile = LockFile, Config = Config, SaveConfig = () => SaveConfig(),
            SuppressLibrary = (f, on) => Suppressions.Add((f, on)), Rescan = () => Rescans++, Chat = Chat.Add,
            FreeBytes = p => Free.TryGetValue(p.StartsWith(State, StringComparison.OrdinalIgnoreCase) ? "state" : p == EditorTextures ? "editor" : "mod", out var v) ? v : null,
            Background = work => BackgroundHook?.Invoke(work) ?? Sync(work),
            BuiltInChannels = BuiltIn,
            EditorTexturesRoot = EditorTextures,
            EffectSource = () => EffectSite ?? Source,
            ClearEffectTry = () => { ClearTryCalls++; return ClearTry?.Invoke() ?? true; },
        });

    public void WriteFile(string rel, byte[] data)
    {
        var p = Path.Combine(ModFolder, rel.Replace('/', '\\'));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, data);
    }

    public byte[] ReadFile(string rel) => File.ReadAllBytes(Path.Combine(ModFolder, rel.Replace('/', '\\')));

    public bool Exists(string rel) => File.Exists(Path.Combine(ModFolder, rel.Replace('/', '\\')));

    public JsonObject Meta() => MetaFormat.Parse(File.ReadAllBytes(Path.Combine(ModFolder, "meta.json")));

    public void WriteMeta(JsonObject meta) => File.WriteAllBytes(Path.Combine(ModFolder, "meta.json"), UpdateFixtures.Compact(meta));

    /// <summary>Ticks with the clock moving past the gate interval each time.</summary>
    public void Run(int ticks = 4)
    {
        for (int i = 0; i < ticks; i++)
        {
            Updater.Tick();
            Now += TimeSpan.FromSeconds(6);
        }
    }

    public Task Check() => Updater.CheckAsync(Root, Penumbra.Mods, CancellationToken.None);

    public void Dispose()
    {
        Updater?.Dispose();
        try { Directory.Delete(Temp, true); } catch (IOException) { }
        try { File.Delete(LockFile); } catch (IOException) { }
    }
}
