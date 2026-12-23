using System.Numerics;
using System.Text.Json.Nodes;
using PicklesPlayback.Emotes;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

internal sealed class FakeGameValues : IQaGameValues
{
    public readonly Dictionary<string, float[]> Values = new()
    {
        [QaGameState.BgmMuted] = [0], [QaGameState.BackgroundSound] = [0], [QaGameState.BackgroundMusic] = [0], [QaGameState.BackgroundEffects] = [0], [QaGameState.Camera] = [1, 6],
    };
    public readonly List<string> Writes = new();
    public bool KeepsCamera = true, Readable = true;
    public Action<string>? BeforeWrite;

    public float[]? Read(string item) => Readable ? Values[item] : null;

    public void Write(string item, float[] value)
    {
        BeforeWrite?.Invoke(item);
        Writes.Add($"{item}={value[0]}");
        if (item != QaGameState.Camera || KeepsCamera) Values[item] = value;
    }
}

internal static class Wire
{
    /// <summary>As it arrives: numbers from text, not the .NET types they were built from.</summary>
    public static JsonNode Trip(JsonNode n) => JsonNode.Parse(n.ToJsonString())!;
}

/// <summary>Windows that draw frame by frame, as ImGui's do: a change shows from the next frame on.</summary>
internal sealed class FakeWindows : IQaWindowSurface
{
    public sealed class Win(string name)
    {
        public string Name = name;
        public bool Open, Collapsed, Hidden, Content = true, Below;
        public Vector2 Pos = new(100, 100), Size = new(400, 300);
        public int Frames;   // drawn since it was opened
        public List<string> Tabs = [];
        public int Tab;
        public uint Id => (uint)(Name.Length * 1000);
    }

    public readonly List<Win> All = [new("Cue-cumber###PicklesPlaybackMain") { Open = true, Pos = new(550, 100) }, new("Einstellungen###PicklesPlaybackSettings") { Tabs = ["General", "Playback", "Player Sync"] }, new("Effects##vfx")];
    public readonly List<string> Calls = new();
    public readonly Vector2 Screen = new(1000, 800);
    public string? ThrowOn;
    public int FailNext;
    public bool Drawing = true, SecondBar, NeverSelected, Stuck;
    public TimeSpan Clock;
    public Func<string, CancellationToken, Task> Save = (path, _) => { File.WriteAllText(path, "png"); return Task.CompletedTask; };
    public int Pictures, Released;
    public string? Pictured;

    public Win Get(string part) => All.Single(w => w.Name.Contains(part));

    public string Look(string part) { var w = Get(part); return $"{w.Open} {w.Collapsed} {w.Pos} {w.Size} {w.Tab}"; }

    public void Frame(QaScreenshot shots)
    {
        Clock += TimeSpan.FromSeconds(1 / 60.0);
        if (!Drawing) return;
        shots.BeforeDraw();
        foreach (var w in All) w.Frames = w.Open ? w.Frames + 1 : 0;
        shots.AfterDraw();
    }

    public async Task<T> Pump<T>(QaScreenshot shots, Task<T> task)
    {
        for (int i = 0; i < 100_000 && !task.IsCompleted; i++)
        {
            Frame(shots);
            if (i > 100) await Task.Delay(1);
        }
        return await task;
    }

    private void Call(string what)
    {
        Calls.Add(what);
        if (FailNext > 0) { FailNext--; throw new InvalidOperationException("broken for now"); }
        if (what == ThrowOn) throw new InvalidOperationException("broken " + what);
    }

    public IReadOnlyList<(string Name, bool IsOpen)> Windows() { Call("Windows"); return All.Select(w => (w.Name, w.Open)).ToList(); }
    public void SetOpen(string name, bool open) { Call("SetOpen"); Get(name).Open = open; }
    public QaWindowState? Read(string name)
    {
        Call("Read");
        var w = Get(name);
        if (w.Frames == 0) return null;
        bool inside = w.Pos.X >= 0 && w.Pos.Y >= 0 && w.Pos.X + w.Size.X <= Screen.X && w.Pos.Y + w.Size.Y <= Screen.Y;
        // Its first frame is hidden, and its place isn't settled yet.
        return new QaWindowState(w.Frames < 2 ? default : w.Pos, w.Frames < 2 ? default : w.Size, w.Collapsed, w.Frames >= 2 && !w.Hidden, inside, w.Content, w.Below);
    }
    public void SetPlace(string name, Vector2 pos, Vector2 size) { Call("SetPlace"); if (!Stuck) (Get(name).Pos, Get(name).Size) = (pos, size); }
    public void SetCollapsed(string name, bool collapsed) { Call("SetCollapsed"); Get(name).Collapsed = collapsed; }
    public (Vector2 Pos, Vector2 Size) WorkArea() { Call("WorkArea"); return (new(0, 20), new(1000, 780)); }
    public void BeforeWindows() => Call("BeforeWindows");
    public IReadOnlyList<QaTabBar> TabBars(string name)
    {
        Call("TabBars");
        var w = Get(name);
        // By place alone, as in ImGui: any drawn window's tab bar that lies inside this one.
        var list = All.Where(x => x.Frames >= 2 && x.Tabs.Count > 0 && !x.Collapsed && BarIn(x, w))
            .Select(x => new QaTabBar(x.Id, x.Frames < 9 || NeverSelected ? 0 : (uint)x.Tab + 1, x.Tabs.Select((t, i) => new QaTab((uint)i + 1, t)).ToList(), x.Pos + new Vector2(10, 30),
                                      All.Any(o => o != w && o.Frames >= 2 && BarIn(x, o)))).ToList();
        if (SecondBar) list.Add(new QaTabBar(9, 1, [new QaTab(1, "Queue"), new QaTab(2, "Library")], w.Pos + new Vector2(10, 60)));
        return list;
    }
    private static bool BarIn(Win owner, Win w) => owner.Pos.X + 10 >= w.Pos.X && owner.Pos.Y + 30 >= w.Pos.Y
        && owner.Pos.X + owner.Size.X - 10 <= w.Pos.X + w.Size.X && owner.Pos.Y + 50 <= w.Pos.Y + w.Size.Y;
    public void SelectTab(uint bar, uint tab) { Call("SelectTab"); if (tab != 0 && All.FirstOrDefault(w => w.Id == bar) is { } w) w.Tab = (int)tab - 1; }
    public IQaPicture Draw(string name)
    {
        Call("Draw");
        Pictures++;
        Pictured = Look(name);
        return new Picture(this, Get(name).Size);
    }

    private sealed class Picture(FakeWindows owner, Vector2 size) : IQaPicture
    {
        public int Width => (int)size.X;
        public int Height => (int)size.Y;
        public Task SaveAsync(string path, CancellationToken token) { owner.Released++; return owner.Save(path, token); }
        public void Dispose() => owner.Released++;
    }
}

/// <summary>The harness's commands over the real controller: framework work runs the rig's frames.</summary>
internal sealed class QaRig : IDisposable
{
    public readonly ControllerRig Rig = new();
    public readonly string Dir = Directory.CreateTempSubdirectory("cue-qa-").FullName;
    public readonly FakeGameValues Values = new();
    public readonly LeaseStore Leases;
    public readonly QaCommands Commands;
    public readonly QaLogTee Tee;
    public DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    public PreviewState Preview = PreviewState.Idle;
    public bool Window, UserSong;
    public readonly FakeWindows Windows = new();
    public readonly QaScreenshot Shots;

    public QaRig()
    {
        Tee = new QaLogTee(Rig.Log, () => Now, ["Jane"]);
        // The engine's own lines have to go through the tee, as they do in the plugin.
        Rig.Emote.CanRun = false;
        var controller = new PlaybackController(Rig.Pen, Rig.Clock, Rig.Game, Rig.Config, () => Rig.Saves++, Tee,
            (root, list, only, ct) => Task.FromResult(PicklesPlayback.Library.SongModScanner.Scan(root, list, only, ct)),
            watcher: Rig.Watcher, mainMod: Rig.Registry, emotePlayer: Rig.Emote, emotes: Rig.Emotes, windowOpen: () => Window, seeks: new Support.FakeSeekFiles(),
            songTags: new PicklesPlayback.Library.SongTagStore(Tee, Rig.TagRun, Rig.TagStat, Rig.TagRead));
        Rig.Controller = controller;
        Rig.Update(3);
        Leases = new LeaseStore(Dir, () => Now);
        Shots = new QaScreenshot(Windows, Dir, () => Windows.Clock, () => Now.DateTime, () => UserSong || Commands!.UserPlaying, Tee, TimeSpan.FromSeconds(3));
        Commands = new QaCommands(new QaHost
        {
            Module = "module", Instance = "instance", Build = 1, Version = "1.0", Leases = Leases, Game = new QaGameState(Dir, Values), Values = Values, Log = Tee,
            Snapshot = () => controller.Snapshot, PostEdit = controller.Post, PostPlayback = controller.Post, WindowOpen = () => Window, SetWindow = o => Window = o,
            Preview = () => Preview, Sound = Sound, Clock = () => Rig.Clock.Now, Screenshot = (r, token) => Windows.Pump(Shots, Shots.CaptureAsync(r, token)),
            OnFramework = (action, ticks) =>
            {
                for (int i = 0; i < ticks; i++) { Rig.Clock.Advance(1 / 60.0); Rig.Update(); Commands!.Tick(); }
                action();
                return Task.CompletedTask;
            },
        });
    }

    private JsonObject Sound() => new()
    {
        ["hooks"] = "Ready", ["emitters"] = new JsonArray(),
        ["character"] = new JsonObject { ["onScreen"] = Values.Values[QaGameState.Camera][0] == 1 },
    };

    public void Session(string owner = "me")
    {
        Leases.Acquire(owner);
        Leases.SetSession(owner, "module", "instance");
    }

    public async Task<JsonNode> Do(string op, JsonObject? args = null, string? owner = "me") =>
        Wire.Trip((await Commands.HandleAsync(QaRequest.Parse(new QaRequest(op, owner, args ?? []).ToJson().ToJsonString()), default))!);

    public async Task<string> Refused(string op, JsonObject? args = null, string? owner = "me") =>
        (await Assert.ThrowsAsync<QaException>(() => Do(op, args, owner))).Error;

    public async Task<string[]> SongIds() => (await Do("songs"))["songs"]!.AsArray().Select(s => (string)s!["id"]!).ToArray();

    public void Dispose()
    {
        Rig.Dispose();
        Directory.Delete(Dir, true);
    }
}
