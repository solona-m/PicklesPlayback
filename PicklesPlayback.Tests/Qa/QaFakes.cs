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
        [QaGameState.BgmMuted] = [0], [QaGameState.BackgroundSound] = [0], [QaGameState.Camera] = [1, 6],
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
    public bool Window;

    public QaRig()
    {
        Tee = new QaLogTee(Rig.Log, () => Now, ["Jane"]);
        // The engine's own lines have to go through the tee, as they do in the plugin.
        Rig.Emote.CanRun = false;
        var controller = new PlaybackController(Rig.Pen, Rig.Clock, Rig.Game, Rig.Config, () => Rig.Saves++, Tee,
            (root, list, only, ct) => Task.FromResult(PicklesPlayback.Library.SongModScanner.Scan(root, list, only, ct)),
            watcher: Rig.Watcher, mainMod: Rig.Registry, emotePlayer: Rig.Emote, emotes: Rig.Emotes, windowOpen: () => true, seeks: new Support.FakeSeekFiles(),
            songTags: new PicklesPlayback.Library.SongTagStore(Tee, Rig.TagRun, Rig.TagStat, Rig.TagRead));
        Rig.Controller = controller;
        Rig.Update(3);
        Leases = new LeaseStore(Dir, () => Now);
        Commands = new QaCommands(new QaHost
        {
            Module = "module", Instance = "instance", Build = 1, Version = "1.0", Leases = Leases, Game = new QaGameState(Dir, Values), Values = Values, Log = Tee,
            Snapshot = () => controller.Snapshot, PostEdit = controller.Post, PostPlayback = controller.Post, WindowOpen = () => Window, SetWindow = o => Window = o,
            Preview = () => Preview, Sound = Sound, Clock = () => Rig.Clock.Now,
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
