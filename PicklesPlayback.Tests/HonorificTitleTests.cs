using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.CueFixtures;
using static PicklesPlayback.Tests.Support.ModFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The Honorific title through the controller (ControllerRig + FakeHonorific), and HonorificTitle on its own.</summary>
public class HonorificTitleTests
{
    private const string T = "Song Title - The Artist (124 BPM) [8B C] (00:01:00)";
    private const string Title = "Song Title - The Artist";
    private const string Empty = " (00:01:00)";   // stats only: an empty base name
    private const string A = "a (00:01:00)", B = "b (00:01:00)";
    private static readonly string SetT = $"Set {Title}|below";

    /// <summary>The rig's Muzik mod with two more options; the title setting on (unless told otherwise) and Honorific loaded.</summary>
    private static ControllerRig TitleRig(bool enabled = true, Action<ControllerRig>? setup = null, params string[] queue)
    {
        var r = new ControllerRig();
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption(A, "a.scd"), SongOption(B, "b.scd"), SongOption("c (00:01:00)", "c.scd"),
                  SongOption(T, "t.scd"), SongOption(Empty, "e.scd")));
        r.Config.HonorificTitleEnabled = enabled;
        r.Config.StopEmoteEnabled = false;
        setup?.Invoke(r);
        r.Start();
        r.Add(queue.Length > 0 ? queue : new[] { T, A, B });
        r.Update();
        return r;
    }

    private static void Play(ControllerRig r)
    {
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[0].EntryId));
        r.Update(2);
    }

    private static int Infos(ControllerRig r, string text) => r.Log.Lines.Count(l => l.Level == "Info" && l.Text.Contains(text));

    private static void NoWarnings(ControllerRig r) => Assert.DoesNotContain(r.Log.Lines, l => l.Level is "Warning" or "Error");

    // ---------------------------------------------------------------- song starts

    [Fact] // [AC-honorific-title-1]
    public void SongStart_SetsBaseNameBelow_AtRedraw()
    {
        using var r = TitleRig();
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[0].EntryId));
        r.Update();
        Assert.Empty(r.Honorific.Writes);   // the Play frame: no redraw yet
        r.Update();
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        Assert.Equal((Title, false), r.Honorific.Title);
        Assert.Equal(1, Infos(r, $"Honorific title set: \"{Title}\" (below the name)."));
    }

    [Fact] // [AC-honorific-title-2][EDGE-honorific-title-12]
    public void NextSong_ReplacesTitleAtItsRedraw_OldHeldThroughDelay()
    {
        using var r = TitleRig();
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[0].EntryId));
        r.Update();
        Assert.Empty(r.Honorific.Writes);   // Play from stop: no title before the redraw
        r.Update();
        r.Wait(60.25);   // the song ends: the autoplay delay (2 s) runs
        Assert.Equal(PlaybackState.Switching, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Wait(1.5);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);   // still the old song's title through the delay
        r.Wait(1);
        Assert.Equal(new[] { SetT, "Set a|below" }, r.Honorific.Writes);
        r.Controller.Post(new Cmd.Next());
        r.Update(2);
        Assert.Equal(new[] { SetT, "Set a|below", "Set b|below" }, r.Honorific.Writes);
    }

    [Fact] // [AC-honorific-title-2][EDGE-honorific-title-18]
    public void SeekRedraw_ResendsSameTitle_LoggedDebug()
    {
        var seeks = new FakeSeekFiles();
        using var r = TitleRig(setup: x =>
        {
            x.Seeks = seeks;
            x.Config.SongModDirectories.Add("Muzik");
            x.Config.SongModsChosen = true;
        });
        Play(r);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        int redraws = r.Pen.Redraws;
        r.Controller.Post(new Cmd.Seek(r.Controller.Queue.Entries[0].EntryId, TimeSpan.FromSeconds(30)));
        r.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(new[] { SetT, SetT }, r.Honorific.Writes);
        Assert.Equal(1, Infos(r, "Honorific title set"));   // the same value: Debug
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Honorific title set"));
    }

    [Fact] // [AC-honorific-title-2][EDGE-honorific-title-18]
    public void ApplyNowRedraw_ResendsSameTitle_LoggedDebug()
    {
        using var r = new CueRig();
        r.R.Config.HonorificTitleEnabled = true;
        r.R.Config.StopEmoteEnabled = false;
        r.Cue(0, Set("Pickles", "Flamethrower", "Red"));
        r.Play(0);
        Assert.Equal(new[] { "Set a|below" }, r.R.Honorific.Writes);
        int redraws = r.Pen.Redraws;
        r.Cue(0, Set("Pickles", "Flamethrower", "Blue"));
        r.C.Post(new Edit.ApplyCueNow(r.Id(0)));
        r.R.Update(2);
        Assert.Equal(redraws + 1, r.Pen.Redraws);
        Assert.Equal(new[] { "Set a|below", "Set a|below" }, r.R.Honorific.Writes);
        Assert.Equal(1, r.R.Log.Lines.Count(l => l.Level == "Info" && l.Text.Contains("Honorific title set")));
    }

    // ---------------------------------------------------------------- clears

    [Fact] // [AC-honorific-title-3]
    public void Stop_ClearsTitle_FakeHonorificHasNone()
    {
        using var r = TitleRig();
        Play(r);
        r.Controller.Post(new Cmd.Stop());
        r.Update();
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
        Assert.Null(r.Honorific.Title);
        Assert.Equal(1, Infos(r, "Honorific title cleared."));
        r.Wait(5);
        Assert.Equal(2, r.Honorific.Writes.Count);
    }

    [Fact] // [AC-honorific-title-3]
    public void QueueEnd_ClearsTitle()
    {
        using var r = TitleRig(queue: T);
        Play(r);
        r.Wait(65);
        Assert.Equal(PlaybackState.Idle, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
        Assert.Null(r.Honorific.Title);
    }

    [Fact] // [AC-honorific-title-3][EDGE-honorific-title-14]
    public void WindowClosedSongEnd_ClearsTitle()
    {
        using var r = TitleRig();
        Play(r);
        r.WindowOpen = false;
        r.Wait(65);
        Assert.Equal(PlaybackState.Idle, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
    }

    [Fact] // [AC-honorific-title-3][EDGE-honorific-title-16]
    public void ClearHonorificTitle_OnUnload_ClearsOnce_NoCallWhenNothingSent()
    {
        using (var r = TitleRig())
        {
            Play(r);
            r.Controller.ClearHonorificTitle();
            r.Controller.ClearHonorificTitle();
            Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
        }
        using (var r = TitleRig())
        {
            r.Controller.ClearHonorificTitle();   // nothing set: nothing to clear
            Assert.Empty(r.Honorific.Writes);
        }
    }

    [Fact] // [AC-honorific-title-3][EDGE-honorific-title-16]
    public void Unload_CharacterAbsentOrLoggedOut_NoClearClaimed()
    {
        using (var r = TitleRig())
        {
            Play(r);
            r.Game.PlayerPresent = false;   // a loading screen: Honorific can't find the character, a clear would do nothing
            r.Update();
            r.Controller.ClearHonorificTitle();
            Assert.Equal(new[] { SetT }, r.Honorific.Writes);
            Assert.Equal(0, Infos(r, "Honorific title cleared"));
            Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("not cleared at unload"));
        }
        using (var r = TitleRig())
        {
            Play(r);
            r.Game.LoggedIn = false;
            r.Game.PlayerPresent = false;
            r.Update();
            r.Controller.ClearHonorificTitle();
            Assert.Equal(new[] { SetT }, r.Honorific.Writes);
            Assert.Equal(0, Infos(r, "Honorific title cleared"));
        }
    }

    [Fact] // [EDGE-honorific-title-28]
    public void Unload_DisposingPending_SkipsClear()
    {
        using var r = TitleRig();
        Play(r);
        r.Honorific.PendingEvents = HonorificEvents.Disposing;   // arrived after updates stopped
        r.Controller.ClearHonorificTitle();
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
    }

    // ---------------------------------------------------------------- the settings

    [Fact] // [AC-honorific-title-4][EDGE-honorific-title-15]
    public void Default_Off_NoCallsThroughPlayAndStop()
    {
        using var r = TitleRig(enabled: false);
        Assert.False(new Configuration().HonorificTitleEnabled);
        Play(r);
        r.Controller.Post(new Cmd.Next());
        r.Update(2);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        r.Controller.ClearHonorificTitle();
        Assert.Empty(r.Honorific.Writes);
        Assert.False(r.Snap.HonorificTitleEnabled);
    }

    [Fact] // [AC-honorific-title-4]
    public void ToggleOffMidSong_ClearsAtOnce_ToggleOn_SetsAtOnce()
    {
        using var r = TitleRig();
        Play(r);
        r.Controller.Post(new Edit.SetHonorificTitle(false));
        r.Update();
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
        Assert.False(r.Snap.HonorificTitleEnabled);
        int refreshes = r.Honorific.Refreshes;
        r.Controller.Post(new Edit.SetHonorificTitle(true));
        r.Update();
        Assert.Equal(new[] { SetT, "Clear", SetT }, r.Honorific.Writes);
        Assert.Equal(refreshes + 1, r.Honorific.Refreshes);
        Assert.True(r.Snap.HonorificTitleEnabled);
        Assert.True(r.Config.HonorificTitleEnabled);
    }

    [Fact] // [AC-honorific-title-4]
    public void Toggle_SavedThrottled_SameValueNoSave()
    {
        using var r = new ControllerRig();
        r.Start();
        r.Wait(PlaybackController.SaveInterval.TotalSeconds);
        int saves = r.Saves;
        r.Controller.Post(new Edit.SetHonorificTitle(false));   // same value
        r.Controller.Post(new Edit.SetHonorificTitleAbove(false));
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves, r.Saves);
        r.Controller.Post(new Edit.SetHonorificTitle(true));
        r.Controller.Post(new Edit.SetHonorificTitleAbove(true));
        r.Update();
        Assert.True(r.Snap.HonorificTitleEnabled);
        Assert.True(r.Snap.HonorificTitleAbove);
        r.Wait(PlaybackController.SaveInterval.TotalSeconds + 0.5);
        Assert.Equal(saves + 1, r.Saves);
        Assert.True(r.Config.HonorificTitleEnabled && r.Config.HonorificTitleAbove);
    }

    private static readonly JsonSerializerSettings Dalamud = new()
    {
        TypeNameAssemblyFormatHandling = TypeNameAssemblyFormatHandling.Simple,
        TypeNameHandling = TypeNameHandling.Objects,
    };

    [Theory] // [AC-honorific-title-4][EDGE-honorific-title-19]
    [InlineData("{}")]
    [InlineData("\"yes\"")]
    [InlineData("1")]
    [InlineData("[true]")]
    [InlineData("null")]
    public void Config_HonorificToggles_DefaultFalse_RoundTrip_BadValuesKeepDefault(string bad)
    {
        var c = new Configuration();
        Assert.False(c.HonorificTitleEnabled);
        Assert.False(c.HonorificTitleAbove);
        Assert.False(ControllerSnapshot.Initial.HonorificTitleEnabled);
        Assert.False(ControllerSnapshot.Initial.HonorificTitleAbove);
        Assert.False(ControllerSnapshot.Initial.HonorificAvailable);

        var on = new Configuration { HonorificTitleEnabled = true, HonorificTitleAbove = true };
        var back = JsonConvert.DeserializeObject<Configuration>(JsonConvert.SerializeObject(on, Dalamud), Dalamud)!;
        Assert.True(back.HonorificTitleEnabled);
        Assert.True(back.HonorificTitleAbove);

        var o = JObject.Parse(JsonConvert.SerializeObject(new Configuration { SwitchDelaySeconds = 7f, TourSeen = true }, Dalamud));
        o[nameof(Configuration.HonorificTitleEnabled)] = JToken.Parse(bad);
        o[nameof(Configuration.HonorificTitleAbove)] = JToken.Parse(bad);
        var loaded = Configuration.Load(() => JsonConvert.DeserializeObject<Configuration>(o.ToString(), Dalamud), () => { }, out var warning, out bool hold);
        Assert.False(loaded.HonorificTitleEnabled);
        Assert.False(loaded.HonorificTitleAbove);
        Assert.Equal(7f, loaded.SwitchDelaySeconds);
        Assert.True(loaded.TourSeen);
        Assert.Null(warning);
        Assert.False(hold);
    }

    [Fact] // [AC-honorific-title-5]
    public void AboveToggle_SetsPrefix_AndResendsMidSong()
    {
        using var r = TitleRig();
        Play(r);
        r.Controller.Post(new Edit.SetHonorificTitleAbove(true));
        r.Update();
        Assert.Equal(new[] { SetT, $"Set {Title}|above" }, r.Honorific.Writes);
        Assert.Equal((Title, true), r.Honorific.Title);
        Assert.True(r.Snap.HonorificTitleAbove);
        Assert.Equal(1, Infos(r, "(above the name)"));
    }

    // ---------------------------------------------------------------- zone changes, logout, Honorific's lifecycle

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-13]
    public void ZoneChange_KeepsTitle_ResendsOnceWhenBack_StopWhileInterruptedClears()
    {
        using var r = TitleRig();
        Play(r);
        r.Game.PlayerPresent = false;   // a loading screen: still logged in
        r.Update(5);
        Assert.Equal(PlaybackState.Interrupted, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Game.PlayerPresent = true;
        r.Update(5);
        Assert.Equal(new[] { SetT, SetT }, r.Honorific.Writes);   // Honorific may have dropped it: sent once more
        r.Controller.Post(new Cmd.Stop());
        r.Update(3);
        Assert.Equal(new[] { SetT, SetT, "Clear" }, r.Honorific.Writes);
    }

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-8]
    public void HonorificReady_MidSong_SetsTitle()
    {
        using var r = TitleRig(setup: x => x.Honorific.NextStatus = HonorificStatus.Missing);
        Play(r);
        r.Wait(2);
        Assert.Empty(r.Honorific.Writes);
        Assert.False(r.Snap.HonorificAvailable);
        r.Honorific.NextStatus = HonorificStatus.Available;
        r.Honorific.PendingEvents = HonorificEvents.Ready;
        r.Update();
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        Assert.True(r.Snap.HonorificAvailable);
    }

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-9]
    public void HonorificDisposing_NoCalls_ThenReadyResends_BothInOneFrameOneSet()
    {
        using var r = TitleRig();
        Play(r);
        r.Honorific.PendingEvents = HonorificEvents.Disposing;
        r.Update();
        r.Wait(3);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        Assert.False(r.Snap.HonorificAvailable);
        r.Controller.Post(new Cmd.Next());
        r.Update(2);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);   // gone: no call for the next song either
        r.Honorific.PendingEvents = HonorificEvents.Ready;
        r.Update();
        Assert.Equal(new[] { SetT, "Set a|below" }, r.Honorific.Writes);

        // a reload: both events in one frame
        r.Honorific.PendingEvents = HonorificEvents.Disposing | HonorificEvents.Ready;
        r.Update(3);
        Assert.Equal(new[] { SetT, "Set a|below", "Set a|below" }, r.Honorific.Writes);
        NoWarnings(r);
    }

    [Fact] // [AC-honorific-title-7][EDGE-honorific-title-27]
    public void ReadyWhileCharacterAbsent_ExactlyOneSetWhenBack()
    {
        using var r = TitleRig();
        Play(r);
        r.Honorific.PendingEvents = HonorificEvents.Disposing;
        r.Update();
        r.Game.PlayerPresent = false;
        r.Update();
        r.Honorific.PendingEvents = HonorificEvents.Ready;
        r.Update(3);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Game.PlayerPresent = true;
        r.Update(5);
        Assert.Equal(new[] { SetT, SetT }, r.Honorific.Writes);
    }

    [Fact] // [EDGE-honorific-title-25][EDGE-honorific-title-32]
    public void Logout_ForgetsTitle_ReloginSendsOneClear_NoSetUntilSongStart()
    {
        using var r = TitleRig();
        Play(r);
        r.Game.LoggedIn = false;
        r.Game.PlayerPresent = false;
        r.Honorific.Logout();
        r.Update(3);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Controller.Post(new Cmd.Stop());
        r.Update(3);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);   // logged out: no call
        r.Game.LoggedIn = true;
        r.Game.PlayerPresent = true;
        r.Update(3);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);   // one clear, in case Honorific's cleanup missed the logout
        Assert.Equal(0, Infos(r, "Honorific title cleared"));   // Debug: not a change the DJ made
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Honorific title cleared after logging back in"));
        r.Wait(3);
        Assert.Equal(2, r.Honorific.Writes.Count);
        Play(r);
        Assert.Equal(new[] { SetT, "Clear", SetT }, r.Honorific.Writes);
    }

    [Fact] // [EDGE-honorific-title-25]
    public void Logout_MidSong_ReloginWithQueueInterrupted_NoSet()
    {
        using var r = TitleRig();
        Play(r);
        r.Game.LoggedIn = false;
        r.Game.PlayerPresent = false;
        r.Update(3);
        r.Game.LoggedIn = true;   // maybe another character: the old song's title doesn't come back
        r.Game.PlayerPresent = true;
        r.Update(5);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
        Assert.Null(r.Honorific.Title);
    }

    [Fact] // [EDGE-honorific-title-26]
    public void PenumbraStopsDuringSwitch_KeepsPreviousTitle_NeverSetsUnstartedSong()
    {
        using (var r = TitleRig())
        {
            Play(r);
            r.Wait(60.25);   // the autoplay delay: switching to a
            Assert.Equal(PlaybackState.Switching, r.Controller.Engine.State);
            r.Pen.NextStatus = PenumbraStatus.Missing;
            r.Pen.PendingEvents = PenumbraEvents.Disposed;
            r.Update();
            Assert.Equal(PlaybackState.Interrupted, r.Controller.Engine.State);
            r.Update(5);
            Assert.Equal(new[] { SetT }, r.Honorific.Writes);
            Assert.Equal((Title, false), r.Honorific.Title);
        }
        using (var r = TitleRig())
        {
            r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[0].EntryId));
            r.Update();
            Assert.Equal(PlaybackState.Switching, r.Controller.Engine.State);
            r.Pen.NextStatus = PenumbraStatus.Missing;
            r.Pen.PendingEvents = PenumbraEvents.Disposed;
            r.Update();
            Assert.Equal(PlaybackState.Interrupted, r.Controller.Engine.State);
            r.Update(5);
            Assert.Empty(r.Honorific.Writes);
        }
    }

    [Fact] // [EDGE-honorific-title-31]
    public void CharacterAbsentDuringSwitch_RedrawHeld_NewSongSetOnReturn()
    {
        using var r = TitleRig();
        Play(r);
        r.Controller.Post(new Cmd.Next());
        r.Update();
        r.Game.PlayerPresent = false;
        r.Update(3);
        Assert.Equal(PlaybackState.Switching, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Game.PlayerPresent = true;
        r.Update(3);
        Assert.Equal(PlaybackState.Playing, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT, "Set a|below" }, r.Honorific.Writes);
    }

    [Fact] // [AC-honorific-title-8][EDGE-honorific-title-29]
    public void HonorificMissing_PlayStop_NoCalls_NoWarnings_OneRefresh_SnapshotUnavailable()
    {
        using var r = TitleRig(setup: x => x.Honorific.NextStatus = HonorificStatus.Missing);
        Play(r);
        r.Wait(10);
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        r.Controller.ClearHonorificTitle();
        Assert.Empty(r.Honorific.Writes);
        Assert.Equal(1, r.Honorific.Refreshes);
        Assert.False(r.Snap.HonorificAvailable);
        NoWarnings(r);
        Assert.DoesNotContain(r.Log.Lines, l => l.Text.Contains("Honorific"));
    }

    [Fact] // [EDGE-honorific-title-2]
    public void EmptyBaseName_NoTitle_ClearsEarlier()
    {
        using var r = TitleRig(queue: new[] { T, Empty });
        Assert.Equal("", SongNameParser.Parse(Empty).Base);
        Assert.NotNull(r.Snap.Library.Get(new SongKey("Muzik", "Love", Empty)));
        Play(r);
        r.Controller.Post(new Cmd.Next());
        r.Update(2);
        Assert.Equal(PlaybackState.Playing, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
    }

    [Fact] // [EDGE-honorific-title-7]
    public void StopWhileCharacterAbsent_ClearWaitsForCharacter()
    {
        using var r = TitleRig();
        Play(r);
        r.Game.PlayerPresent = false;
        r.Update();
        Assert.Equal(PlaybackState.Interrupted, r.Controller.Engine.State);
        r.Controller.Post(new Cmd.Stop());
        r.Update(3);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        r.Game.PlayerPresent = true;
        r.Update(3);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
    }

    [Fact] // [EDGE-honorific-title-10]
    public void SetThrows_NoRetryUntilTrigger_ClearThrowForgets()
    {
        using var r = TitleRig();
        r.Honorific.Throw = true;
        Play(r);
        r.Update(10);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);   // one attempt
        Assert.Equal(0, Infos(r, "Honorific title set"));
        r.Game.PlayerPresent = false;
        r.Update();
        r.Game.PlayerPresent = true;
        r.Update(3);
        Assert.Equal(new[] { SetT, SetT }, r.Honorific.Writes);   // a trigger: one more attempt
        r.Controller.Post(new Cmd.Stop());
        r.Update(5);
        Assert.Equal(new[] { SetT, SetT, "Clear" }, r.Honorific.Writes);
        r.Wait(3);
        r.Controller.ClearHonorificTitle();
        Assert.Equal(3, r.Honorific.Writes.Count);   // the failed clear was still forgotten
        NoWarnings(r);
    }

    [Fact] // [EDGE-honorific-title-17]
    public void SteadyPlay_ManyFrames_OneSet_OneRefresh()
    {
        using var r = TitleRig();
        Play(r);
        r.Wait(30);
        Assert.Equal(new[] { SetT }, r.Honorific.Writes);
        Assert.Equal(1, r.Honorific.Refreshes);
    }

    [Fact] // [EDGE-honorific-title-20]
    public void AllSongsFail_TitleClears()
    {
        using var r = TitleRig(setup: x =>
        {
            x.Pen.FailSetOption[A] = 5;
            x.Pen.FailSetOption[B] = 5;
        });
        Play(r);
        r.Wait(70);
        Assert.Equal(PlaybackState.Idle, r.Controller.Engine.State);
        Assert.Equal(new[] { SetT, "Clear" }, r.Honorific.Writes);
    }

    // ---------------------------------------------------------------- HonorificTitle on its own

    private static Song S(string name) => new(new SongKey("Muzik", "Love", name), "Muzik Mod", SongNameParser.Parse(name), Array.Empty<string>(), SongFlag.None);

    private sealed class Unit
    {
        public readonly FakeHonorific Svc = new();
        public readonly FakeLog Log = new();
        public readonly HonorificTitle Title;

        public Unit() => Title = new HonorificTitle(Svc, Log);

        public void Frame(PlaybackState state = PlaybackState.Playing, Song? current = null, bool started = false, bool redrawn = false,
                          bool stopping = false, bool present = true, bool loggedIn = true, bool enabled = true, bool above = false) =>
            Title.Update(new TitleFrame(enabled, above, state, stopping, current, started, redrawn || started, present, loggedIn));
    }

    [Fact] // [AC-honorific-title-1][EDGE-honorific-title-12][EDGE-honorific-title-26]
    public void StateTable_ShownSong()
    {
        var a = S(A);
        var b = S(B);
        var u = new Unit();
        u.Frame(PlaybackState.Switching, a);   // Play from stop: Switching with a new Current, no title yet
        Assert.Empty(u.Svc.Writes);
        u.Frame(PlaybackState.Playing, a, started: true);   // the song-start frame takes Current
        Assert.Equal(new[] { "Set a|below" }, u.Svc.Writes);
        u.Frame(PlaybackState.Switching, b);   // Next: Current is b before its redraw
        u.Frame(PlaybackState.Interrupted, b);   // Interrupted from Switching (Penumbra stopped)
        u.Frame(PlaybackState.Interrupted, a);   // Interrupted from Playing
        Assert.Equal(new[] { "Set a|below" }, u.Svc.Writes);
        u.Frame(PlaybackState.Switching, b, stopping: true);   // Stopping: none
        Assert.Equal(new[] { "Set a|below", "Clear" }, u.Svc.Writes);
        u.Frame(PlaybackState.Playing, b, started: true);
        u.Frame(PlaybackState.Idle, b);   // Idle: none
        Assert.Equal(new[] { "Set a|below", "Clear", "Set b|below", "Clear" }, u.Svc.Writes);
        u.Frame(PlaybackState.Playing, a, started: true);
        u.Frame(PlaybackState.Playing, a, loggedIn: false, present: false);   // logged out: none, no call
        Assert.Equal(new[] { "Set a|below", "Clear", "Set b|below", "Clear", "Set a|below" }, u.Svc.Writes);
    }

    [Fact] // [EDGE-honorific-title-27]
    public void PendingResend_KeptUntilSetIssued()
    {
        var a = S(A);
        var u = new Unit();
        u.Frame(current: a, started: true);
        u.Svc.PendingEvents = HonorificEvents.Disposing;
        u.Frame(current: a);
        u.Frame(current: a, present: false);
        u.Svc.PendingEvents = HonorificEvents.Ready;
        u.Frame(current: a, present: false);   // the trigger arrives while the gate is closed
        u.Frame(current: a, present: false);
        Assert.Single(u.Svc.Writes);
        u.Frame(current: a);
        u.Frame(current: a);
        Assert.Equal(new[] { "Set a|below", "Set a|below" }, u.Svc.Writes);
    }

    [Fact] // [AC-honorific-title-2][EDGE-honorific-title-18]
    public void Redrawn_ApplyNowOrSeek_ResendsSameTitleOnce()
    {
        var a = S(A);
        var u = new Unit();
        u.Frame(current: a, started: true);
        u.Frame(current: a, redrawn: true);   // Apply now's or a jump's redraw
        u.Frame(current: a);
        Assert.Equal(new[] { "Set a|below", "Set a|below" }, u.Svc.Writes);
        Assert.Single(u.Log.Lines, l => l.Level == "Info");
    }

    [Fact] // [EDGE-honorific-title-32]
    public void Relogin_SongStartSameFrame_SetsNoClear()
    {
        var a = S(A);
        var b = S(B);
        var u = new Unit();
        u.Frame(current: a, started: true);
        u.Frame(current: a, loggedIn: false, present: false);
        u.Frame(current: b, started: true);   // back, and a song starts on that frame
        Assert.Equal(new[] { "Set a|below", "Set b|below" }, u.Svc.Writes);
        u.Frame(current: b);
        Assert.Equal(2, u.Svc.Writes.Count);
    }

    [Fact] // [EDGE-honorific-title-32]
    public void Relogin_NothingAttempted_NoClear()
    {
        var u = new Unit();
        u.Frame(PlaybackState.Idle);
        u.Frame(PlaybackState.Idle, loggedIn: false, present: false);
        u.Frame(PlaybackState.Idle);
        u.Frame(PlaybackState.Idle);
        Assert.Empty(u.Svc.Writes);
    }

    [Fact] // [EDGE-honorific-title-32]
    public void Relogin_DisposingBetween_NoClear()
    {
        var a = S(A);
        var u = new Unit();
        u.Frame(current: a, started: true);
        u.Frame(PlaybackState.Interrupted, a, loggedIn: false, present: false);
        u.Svc.PendingEvents = HonorificEvents.Disposing | HonorificEvents.Ready;   // Honorific reloaded meanwhile
        u.Frame(PlaybackState.Interrupted, a, loggedIn: false, present: false);
        u.Frame(PlaybackState.Interrupted, a);
        u.Frame(PlaybackState.Interrupted, a);
        Assert.Equal(new[] { "Set a|below" }, u.Svc.Writes);
    }

    [Fact] // [EDGE-honorific-title-9][EDGE-honorific-title-30]
    public void ReadyOnFirstOrToggleOnFrame_OneRefresh()
    {
        var a = S(A);
        var u = new Unit();
        u.Svc.PendingEvents = HonorificEvents.Ready;
        u.Frame(current: a, started: true);   // first frame and Ready together
        Assert.Equal(1, u.Svc.Refreshes);
        u.Frame(current: a, enabled: false);
        u.Svc.PendingEvents = HonorificEvents.Ready;
        u.Frame(current: a, enabled: true);   // toggle-on frame and Ready together
        Assert.Equal(2, u.Svc.Refreshes);
    }

    [Fact] // [EDGE-honorific-title-30]
    public void SongStartSameFrameAsToggleOn_OneRefreshOneSet()
    {
        var a = S(A);
        var u = new Unit();
        u.Frame(PlaybackState.Switching, a, enabled: false);
        int refreshes = u.Svc.Refreshes;
        u.Frame(current: a, started: true, enabled: true);
        Assert.Equal(refreshes + 1, u.Svc.Refreshes);
        Assert.Equal(new[] { "Set a|below" }, u.Svc.Writes);
    }
}
