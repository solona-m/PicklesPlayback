using System.Text.Json.Nodes;
using PicklesPlayback.Playback;
using PicklesPlayback.Preview;
using PicklesPlayback.Qa;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

public class QaCommandsTests
{
    [Fact] // [AC-qa-harness-2][EDGE-qa-harness-4]
    public async Task NoLease_WrongOwner_OldLoad_Expired_PostNothing()
    {
        using var q = new QaRig();
        var ids = await q.SongIds();
        var add = new JsonObject { ["ids"] = new JsonArray(ids[0]) };
        Assert.Equal("no-lease", await q.Refused("queue-add", add));
        q.Leases.Acquire("me");
        Assert.Equal("no-session", await q.Refused("queue-add", add));   // acquired, never deployed
        q.Leases.SetSession("me", "module", "an earlier load");
        Assert.Equal("no-session", await q.Refused("queue-add", add));
        q.Session();
        Assert.Equal("no-lease", await q.Refused("queue-add", add, "other"));
        Assert.Equal("no-lease", await q.Refused("queue-add", add, null));
        q.Now = q.Now.AddHours(1);
        Assert.Equal("no-lease", await q.Refused("queue-add", add));
        Assert.Equal("no-lease", await q.Refused("camera", new() { ["to"] = "away" }));
        Assert.Equal("no-lease", await q.Refused("set", new() { ["name"] = "song-swap", ["value"] = true }));
        q.Rig.Update(2);
        Assert.Empty(q.Rig.Snap.Queue);
        Assert.Empty(q.Values.Writes);
    }

    [Fact] // [AC-qa-harness-5]
    public async Task State_NeedsNoLease_AndSaysNothingIsSaved()
    {
        using var q = new QaRig();
        var s = await q.Do("state", owner: null);
        Assert.Equal(("Idle", "instance", 3), ((string)s["engine"]!, (string)s["instance"]!, (int)s["librarySongs"]!));
        Assert.False((bool)s["configSaved"]!);
        Assert.Equal(QaProtocol.NoSaveWarning, (string)s["warning"]!);
        Assert.Equal("unknown-op", await q.Refused("dance"));
    }

    [Fact] // [AC-qa-harness-5]
    public async Task QueueTransportAndSettings_GoThroughTheController()
    {
        using var q = new QaRig();
        q.Session();
        var ids = await q.SongIds();
        Assert.Equal(3, ids.Distinct().Count());
        Assert.Equal("bad-request", await q.Refused("queue-add", new() { ["ids"] = new JsonArray(ids[0], "ffffffff") }));
        Assert.Equal("bad-request", await q.Refused("queue-add", new() { ["ids"] = new JsonArray() }));
        Assert.Empty(q.Rig.Snap.Queue);   // all or nothing

        var s = await q.Do("queue-add", new() { ["ids"] = new JsonArray(ids[0], ids[1]) });
        Assert.Equal(new[] { ids[0], ids[1] }, s["queue"]!.AsArray().Select(e => (string)e!["id"]!));
        Assert.Equal("refused", await q.Refused("seek", new() { ["seconds"] = 5 }));
        s = await q.Do("play", new() { ["entry"] = (string)s["queue"]![0]!["entry"]! });
        Assert.Equal(("Playing", ids[0]), ((string)s["engine"]!, (string)s["song"]!["id"]!));
        s = await q.Do("next");
        Assert.Equal(ids[1], (string)s["song"]!["id"]!);
        s = await q.Do("prev");
        Assert.Equal(ids[0], (string)s["song"]!["id"]!);
        s = await q.Do("seek", new() { ["seconds"] = 30 });
        Assert.True((double)s["elapsed"]! > 25);
        Assert.Equal("bad-request", await q.Refused("seek", new() { ["seconds"] = "soon" }));
        s = await q.Do("stop");
        Assert.Equal("Idle", (string)s["engine"]!);
        s = await q.Do("queue-clear");
        Assert.Empty(s["queue"]!.AsArray());

        s = await q.Do("set", new() { ["name"] = "title-scroller", ["value"] = true });
        Assert.True((bool)s["settings"]!["title-scroller"]!);
        Assert.Equal("bad-request", await q.Refused("set", new() { ["name"] = "song-mods", ["value"] = true }));
        Assert.True((bool)(await q.Do("window", new() { ["open"] = true }))["windowOpen"]!);
    }

    [Fact] // [AC-song-start-log-11]
    public async Task DanceAndDelay_SetOnTheQueuedSong_OnlyFromTheTickedMods()
    {
        using var q = new QaRig();
        q.Rig.Mods.V4("Moves", "Moves", Support.ModFixtures.Group("Dance", Support.ModFixtures.Off(), Support.ModFixtures.DanceOption("Hop")));
        q.Rig.Pen.List = new Dictionary<string, string>(q.Rig.Pen.List!) { ["Moves"] = "Moves" };
        q.Rig.Controller.Post(new EditCommand.SetCueMods(["Moves"]));
        q.Rig.Update(5);
        q.Session();
        var group = Assert.Single((await q.Do("dances"))["groups"]!.AsArray())!;
        Assert.Equal(("Moves", "Dance"), ((string)group["mod"]!, (string)group["group"]!));
        string entry = (string)(await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds())[0]) }))["queue"]![0]!["entry"]!;
        JsonObject Pick(string option) => new() { ["entry"] = entry, ["mod"] = "Moves", ["group"] = "Dance", ["option"] = option };
        Assert.Equal("bad-request", await q.Refused("queue-dance", Pick("Nope")));
        await q.Do("queue-dance", Pick("Hop"));
        Assert.Equal(["Hop"], Assert.Single(Assert.Single(q.Rig.Snap.Queue).Cue.Changes).Options);
        Assert.Equal(0, (double)(await q.Do("delay", new() { ["seconds"] = 0 }))["settings"]!["delay"]!);
        Assert.Equal("bad-request", await q.Refused("delay", new() { ["seconds"] = -1 }));
    }

    [Fact] // [AC-qa-harness-5]
    public async Task Transport_NotReadyWithoutPenumbraOrCharacter()
    {
        using var q = new QaRig();
        q.Session();
        q.Rig.Game.PlayerPresent = false;
        q.Rig.Wait(6);
        Assert.Equal("not-ready", await q.Refused("play"));
    }

    [Fact] // [AC-qa-harness-5]
    public async Task ASongThatDidNotStart_IsAnError()
    {
        using var q = new QaRig();
        q.Session();
        Assert.Equal("refused", await q.Refused("prev"));   // nothing has played yet, and no message says so
        Assert.Equal("refused", await q.Refused("play"));   // an empty queue
        Assert.Equal("bad-request", await q.Refused("play", new() { ["entry"] = Guid.Empty.ToString() }));
    }

    private static async Task PlayToTheEnd(QaRig q, int songs = 1)
    {
        q.Session();
        await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds()).Take(songs).Select(i => (JsonNode)i).ToArray()) });
        await q.Do("play");
        for (int i = 0; i < 2000 && q.Rig.Snap.Playback.State != PlaybackState.Idle; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.Equal(PlaybackState.Idle, q.Rig.Snap.Playback.State);
    }

    private static async Task<bool> SaysLeftOn(QaRig q) => (bool)(await q.Do("state"))["songLeftOn"]!;

    [Fact] // [AC-qa-harness-6]
    public async Task ASongCueLeftOn_IsSaid_UntilOnePlaysAgain()
    {
        using var q = new QaRig();
        await PlayToTheEnd(q);
        Assert.True((bool)(await q.Do("restore"))["songLeftOn"]!);
        await q.Do("stop");
        Assert.True(await SaysLeftOn(q));   // stop does nothing when idle
        await q.Do("queue-clear");
        Assert.Equal("refused", await q.Refused("play"));
        q.Window = true;
        q.Rig.Wait(3);
        q.Commands.Tick();
        Assert.True(await SaysLeftOn(q));
        await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds())[0]) });
        await q.Do("play");
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.Equal(PlaybackState.Playing, q.Rig.Snap.Playback.State);
        await q.Do("stop");
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.False(await SaysLeftOn(q));
    }

    [Fact] // [AC-qa-harness-6]
    public async Task NoSongLeftOn_IsNotSaid()
    {
        using var open = new QaRig { Window = true };
        await PlayToTheEnd(open);           // the queue ran out: silenced
        Assert.False(await SaysLeftOn(open));

        using var q = new QaRig();
        q.Session();
        Assert.Equal("refused", await q.Refused("play"));   // an empty queue, window closed
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.False(await SaysLeftOn(q));
        await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds())[0]) });
        await q.Do("play");
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        try { await q.Do("next"); } catch (QaException) { /* past the last song */ }
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.Equal((PlaybackState.Idle, false), (q.Rig.Snap.Playback.State, await SaysLeftOn(q)));
    }

    [Fact] // [EDGE-qa-harness-7]
    public async Task TheUsersSong_IsLeftAlone()
    {
        using var q = new QaRig();
        q.Session();
        var ids = await q.SongIds();
        await q.Do("queue-add", new() { ["ids"] = new JsonArray(ids[0], ids[1], ids[2]) });
        q.Rig.Controller.Post(new PlaybackCommand.Play());   // the window's button
        q.Rig.Update(2);
        Assert.True((bool)(await q.Do("state"))["userPlaying"]!);
        foreach (var op in new[] { "next", "stop", "queue-clear" }) Assert.Equal("user-playing", await q.Refused(op));
        Assert.False((bool)(await q.Do("restore"))["stopped"]!);
        Assert.Equal(PlaybackState.Playing, q.Rig.Snap.Playback.State);
    }

    [Fact] // [EDGE-qa-harness-7]
    public async Task AUsersNextDuringASession_MakesTheSongTheirs_ButOurOwnAndAutoplayDont()
    {
        using var q = new QaRig { Window = true };
        q.Session();
        var ids = await q.SongIds();
        await q.Do("queue-add", new() { ["ids"] = new JsonArray(ids[0], ids[1], ids[2]) });
        await q.Do("play");
        await q.Do("next");
        for (int i = 0; i < 70; i++) { q.Rig.Wait(1); q.Commands.Tick(); }   // past the song's end: autoplay moves on
        Assert.Equal(ids[2], (string)(await q.Do("state"))["song"]!["id"]!);
        Assert.False(q.Commands.UserPlaying);
        q.Rig.Controller.Post(new PlaybackCommand.Previous());
        q.Rig.Update(2);
        Assert.True(q.Commands.UserPlaying);
        Assert.Equal("user-playing", await q.Refused("next"));
    }

    [Fact] // [EDGE-song-start-log-17]
    public void OldBackgroundEffectsItem_StillRestored()
    {
        using var q = new QaRig();
        q.Values.Values[QaGameState.BackgroundEffects] = [1];
        new QaGameState(q.Dir, q.Values).Record("game-background-effects", [0], [1]);   // what an older build left
        Assert.Equal("restored", new QaGameState(q.Dir, q.Values).Restore()["game-background-effects"]);
        Assert.Equal(0f, q.Values.Values[QaGameState.BackgroundEffects][0]);
    }

    [Fact] // [AC-qa-harness-6][EDGE-qa-harness-6][AC-song-start-log-10]
    public async Task GameSettings_RecordedBeforeTheWrite_PutBackUnlessChangedSince()
    {
        using var q = new QaRig();
        q.Session();
        bool recorded = false;
        q.Values.BeforeWrite = _ => recorded = File.Exists(Path.Combine(q.Dir, "game-settings.json"));
        await q.Do("set", new() { ["name"] = "game-bgm-muted", ["value"] = true });
        Assert.True(recorded);
        await q.Do("set", new() { ["name"] = "game-bgm-muted", ["value"] = false });
        await q.Do("set", new() { ["name"] = "game-bgm-muted", ["value"] = true });
        await q.Do("set", new() { ["name"] = "game-background-sound", ["value"] = true });
        Assert.Equal((1f, 0f), (q.Values.Values[QaGameState.BackgroundMusic][0], q.Values.Values[QaGameState.BackgroundEffects][0]));
        q.Values.Values[QaGameState.BackgroundSound] = [0];   // the user turned it off again

        // A new load of the plugin reads the same file.
        var next = new QaGameState(q.Dir, q.Values);
        Assert.True(next.Pending);
        q.Values.Readable = false;
        Assert.Equal("pending", next.Restore()[QaGameState.BgmMuted]);
        Assert.True(next.Pending);
        q.Values.Readable = true;
        var done = next.Restore();
        Assert.Equal(("restored", "left-as-changed"), (done[QaGameState.BgmMuted], done[QaGameState.BackgroundSound]));
        Assert.Equal("restored", done[QaGameState.BackgroundMusic]);
        Assert.Equal((0f, 0f), (q.Values.Values[QaGameState.BgmMuted][0], q.Values.Values[QaGameState.BackgroundSound][0]));
        Assert.False(next.Pending);
    }

    [Fact] // [AC-qa-harness-6][EDGE-qa-harness-6]
    public async Task LeftoversOfAnEarlierLoad_GoBackAtStart_LeaseOrNot()
    {
        using var q = new QaRig();
        q.Session();
        new QaGameState(q.Dir, q.Values).Record(QaGameState.BgmMuted, [0], [1]);
        q.Values.Values[QaGameState.BgmMuted] = [1];
        await q.Commands.RestoreLeftoversAsync(default);
        Assert.Equal(0f, q.Values.Values[QaGameState.BgmMuted][0]);
        Assert.False((bool)(await q.Do("state"))["gameSettingsPending"]!);
    }

    [Fact] // [EDGE-qa-harness-7]
    public async Task TheUsersPlayBeforeAnyCommand_IsTheirs()
    {
        using var q = new QaRig();
        q.Rig.Controller.Post(new EditCommand.AddToQueue([q.Rig.Snap.Library.Songs[0].Key]));
        q.Rig.Update();
        q.Rig.Controller.Post(new PlaybackCommand.Play());
        q.Rig.Update(2);
        Assert.True(q.Commands.UserPlaying);
    }

    [Fact] // [EDGE-qa-harness-14]
    public async Task HeadphoneModesMute_IsNotTouched()
    {
        using var q = new QaRig();
        q.Session();
        q.Preview = PreviewState.Playing;
        Assert.Equal("preview-playing", await q.Refused("set", new() { ["name"] = "game-bgm-muted", ["value"] = true }));
        Assert.Empty(q.Values.Writes);
    }

    [Fact] // [EDGE-qa-harness-12]
    public async Task Camera_AwayAndBack_AndARefusedViewIsPutBack()
    {
        using var q = new QaRig();
        q.Session();
        Assert.False((bool)(await q.Do("camera", new() { ["to"] = "away" }))["character"]!["onScreen"]!);
        await q.Do("camera", new() { ["to"] = "restore" });
        Assert.Equal(new float[] { 1, 6 }, q.Values.Values[QaGameState.Camera]);
        q.Values.KeepsCamera = false;
        Assert.Equal("refused", await q.Refused("camera", new() { ["to"] = "away" }));
        Assert.Equal(1f, q.Values.Values[QaGameState.Camera][0]);
        Assert.Equal("bad-request", await q.Refused("camera", new() { ["to"] = "up" }));
    }

    [Fact] // [EDGE-qa-harness-12]
    public async Task Camera_TowardStepsBackFromACloseUp_AndRestoreReturnsToIt()
    {
        using var q = new QaRig();
        q.Session();
        q.Values.Values[QaGameState.Camera] = [1, 3];
        await q.Do("camera", new() { ["to"] = "toward" });
        Assert.Equal(new float[] { 1, 6 }, q.Values.Values[QaGameState.Camera]);
        await q.Do("camera", new() { ["to"] = "restore" });
        Assert.Equal(new float[] { 1, 3 }, q.Values.Values[QaGameState.Camera]);
    }

    [Fact] // [EDGE-qa-harness-5]
    public async Task AbandonedSession_IsStoppedAndRestoredOnce_AfterTheLeaseEnds()
    {
        using var q = new QaRig();
        q.Session();
        await q.Do("queue-add", new() { ["ids"] = new JsonArray((await q.SongIds())[0]) });
        await q.Do("set", new() { ["name"] = "game-bgm-muted", ["value"] = true });
        await q.Do("play");
        Assert.False(await q.Commands.RestoreAbandonedAsync(default));   // still held
        q.Now = q.Now.AddHours(1);
        Assert.True(await q.Commands.RestoreAbandonedAsync(default));
        Assert.Equal(PlaybackState.Idle, q.Rig.Snap.Playback.State);
        Assert.Equal(0f, q.Values.Values[QaGameState.BgmMuted][0]);
        for (int i = 0; i < 5; i++) { q.Rig.Wait(1); q.Commands.Tick(); }
        Assert.False(await q.Commands.RestoreAbandonedAsync(default));
    }

    [Fact] // [AC-qa-harness-3]
    public async Task Restore_NeedsNoSession_ButNotSomeoneElsesLease()
    {
        using var q = new QaRig();
        await q.Do("restore", owner: "anyone");   // no lease at all
        q.Leases.Acquire("me");
        await q.Do("restore");                    // no deploy confirmed
        Assert.Equal("no-lease", await q.Refused("restore", owner: "other"));
    }

    [Fact] // [EDGE-qa-harness-8]
    public async Task Log_GivesOwnLines_WithoutPathsOrUserName()
    {
        using var q = new QaRig();
        q.Tee.Info(@"[Pickles] read C:\Users\Jane\mods\x.json for Jane");
        var log = await q.Do("log");
        string line = (string)log["lines"]!.AsArray()[^1]!;
        Assert.Contains("x.json", line);
        Assert.DoesNotContain("Users", line);
        Assert.DoesNotContain("Jane", line);
        q.Tee.Info("[Pickles] later");
        Assert.Contains("later", (string)Assert.Single((await q.Do("log", new() { ["since"] = (long)log["last"]! }))["lines"]!.AsArray())!);
    }
}
