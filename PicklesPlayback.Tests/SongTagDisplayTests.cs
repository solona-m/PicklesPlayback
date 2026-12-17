using PicklesPlayback.Gui;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using PicklesPlayback.TitleVfx;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;
using static PicklesPlayback.Tests.Support.OggTagFixtures;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>Song tags through the controller and the view models the window draws from (docs/design/song-tags.md).</summary>
public class SongTagDisplayTests
{
    private const string Wrong = "Wrong - Order (00:01:00)";
    private const string Second = "Next - Up (00:01:00)";
    private const string Solo = "solo_take_3 (00:01:00)";

    /// <summary>A rig whose Love playlist has a tagged song, a second tagged song, a title-only song, and the rest.</summary>
    private static ControllerRig TagRig(Action<ControllerRig>? setup = null, params string[] extra)
    {
        var r = new ControllerRig();
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", new[] { Off(), SongOption(Wrong, "w.scd"), SongOption(Second, "n.scd"), SongOption(Solo, "s.scd") }.Concat(extra).ToArray()));
        r.Mods.WriteBytes("Muzik", "w.scd", ToneScd(ScdLayout.A, "ENCODER=x", "TITLE=Right", "ARTIST=Artist"));
        r.Mods.WriteBytes("Muzik", "n.scd", ToneScd(ScdLayout.A, "TITLE=Second Song", "ARTIST=Someone"));
        r.Mods.WriteBytes("Muzik", "s.scd", ToneScd(ScdLayout.A, "TITLE=Solo Title"));
        r.Config.StopEmoteEnabled = false;
        setup?.Invoke(r);
        r.Start();
        return r;
    }

    private static void Queue(ControllerRig r, params string[] options)
    {
        r.Add(options);
        r.Update();
    }

    private static void Play(ControllerRig r, int index = 0)
    {
        r.Controller.Post(new Cmd.Play(r.Controller.Queue.Entries[index].EntryId));
        r.Update(2);
    }

    /// <summary>A runner that holds each pass until the test runs it.</summary>
    private sealed class Deferred
    {
        public readonly List<(Func<SongTagIndex?> Pass, TaskCompletionSource<SongTagIndex?> Done)> Passes = new();

        public Task<SongTagIndex?> Run(Func<SongTagIndex?> f)
        {
            var tcs = new TaskCompletionSource<SongTagIndex?>();
            Passes.Add((f, tcs));
            return tcs.Task;
        }

        public void FinishAll()
        {
            foreach (var (pass, done) in Passes)
                if (!done.Task.IsCompleted) done.SetResult(pass());
        }
    }

    [Fact] // [AC-song-tags-1]
    public void NowPlaying_TaggedSong_TitleAndArtistFromTags()
    {
        using var r = TagRig();
        Queue(r, Wrong);
        Play(r);
        Assert.Equal(PlaybackState.Playing, r.Snap.Playback.State);
        var vm = new NowPlayingViewModel(r.Snap.Playback);   // the full window and the mini player both build this
        Assert.Equal(("Right", "Artist"), (vm.Title, vm.Rest));
    }

    [Fact] // [AC-song-tags-2][EDGE-song-tags-21][EDGE-song-tags-30]
    public void QueueRow_SongList_UpNext_CuePanel_Preview_UseTags_TooltipKeepsOptionName()
    {
        using var r = TagRig(extra: SongOption("Same File Twin", "w.scd"));
        Queue(r, Wrong, Second, "Same File Twin");
        var row = r.Snap.Queue[0];
        Assert.Equal(("Right", "Artist", "Right - Artist", "Wrong - Order"), (row.Primary, row.Rest, row.Shown, row.Name));
        Assert.Contains("Wrong - Order", QueueViewModel.RowInfo(row));   // the tooltip keeps the option name
        var twin = r.Snap.Queue[2];
        Assert.Equal("Right - Artist", twin.Shown);   // the same file shows the same tags
        Assert.Contains("Same File Twin", QueueViewModel.RowInfo(twin));   // and the tooltip still tells them apart
        Assert.NotEqual(row.Key, twin.Key);

        var lib = r.Snap.Library;
        var vm = new LibraryViewModel(_ => { });
        vm.ToggleFolder("Muzik/Love");
        var songRows = vm.FolderRows(lib).Where(x => x.Song != null).ToList();
        Assert.Contains(songRows, x => x.Label == "Right - Artist");
        Assert.Contains(songRows, x => x.Label == "Solo Title");
        vm.BeginDrag(lib, songRows.First(x => x.Song!.Key.OptionName == Wrong));
        Assert.Equal("Right - Artist", vm.DragLabel);

        Play(r);
        var queue = new QueueViewModel(_ => { }, _ => { });
        Assert.Contains("Second Song", queue.UpNextText(r.Snap));
        Assert.DoesNotContain("Next - Up", queue.UpNextText(r.Snap));
        // The cue panel and the preview label read the same row and song fields (pinned in SongTagSourceTests).
    }

    [Fact] // [AC-song-tags-3]
    public void TitleOnlyFile_RowShowsTitle_ArtistLineEmpty()
    {
        using var r = TagRig();
        Queue(r, Solo);
        Assert.Equal(("Solo Title", "", "Solo Title"), (r.Snap.Queue[0].Primary, r.Snap.Queue[0].Rest, r.Snap.Queue[0].Shown));
        Play(r);
        var vm = new NowPlayingViewModel(r.Snap.Playback);
        Assert.Equal(("Solo Title", ""), (vm.Title, vm.Rest));
    }

    [Fact] // [AC-song-tags-4][EDGE-song-tags-12][EDGE-song-tags-13]
    public void UntaggedAdpcmMissingFiles_ShowNameSplitAsToday()
    {
        using var r = TagRig(x =>
        {
            x.Mods.WriteBytes("Muzik", "adpcm.scd", ScdFixtures.Build(new ScdSpec { Codec = 0x0C }).Data);
            x.Mods.WriteBytes("Muzik", "plain.scd", ToneScd(ScdLayout.A, "ENCODER=only"));
            x.Mods.WriteBytes("Muzik", "corrupt.scd", "SEDBSSCF garbage"u8.ToArray());
        }, SongOption("Ad - Pcm (00:01:00)", "adpcm.scd"), SongOption("No - Tags [E5] (120 BPM) (00:02:00)", "plain.scd"),
           SongOption("Gone - File (00:01:00)", "gone.scd"), SongOption("Bad - Bytes (00:01:00)", "corrupt.scd"),
           SongOption("Out - Side (00:01:00)", "..\\Base\\x.scd"));
        Queue(r, "Ad - Pcm (00:01:00)", "No - Tags [E5] (120 BPM) (00:02:00)", "Gone - File (00:01:00)", "Bad - Bytes (00:01:00)", "Out - Side (00:01:00)");
        Assert.Equal(["Ad|Pcm|Ad - Pcm", "No|Tags|No - Tags", "Gone|File|Gone - File", "Bad|Bytes|Bad - Bytes", "Out|Side|Out - Side"],
                     r.Snap.Queue.Select(q => $"{q.Primary}|{q.Rest}|{q.Shown}"));
        var noTags = r.Snap.Library.Get(r.Key("No - Tags [E5] (120 BPM) (00:02:00)"))!;
        Assert.Equal((5, 120, TimeSpan.FromMinutes(2)), (noTags.Parsed.Energy!.Value, noTags.Parsed.Bpm!.Value, noTags.Parsed.Length!.Value));
        Assert.DoesNotContain(r.Log.Lines, l => l.Level is "Warning" or "Error");
    }

    [Fact] // [AC-song-tags-7]
    public void SavedQueueAndCue_SurviveTags_SwitchUsesOptionName_TemporaryOnly()
    {
        using var r = TagRig();
        Queue(r, Wrong, Second);
        Play(r);
        Assert.Equal(Wrong, r.Pen.Selected("Muzik", "Love"));   // Penumbra is switched by the option name
        Assert.Equal(Wrong, r.Controller.Engine.CurrentSong!.Key.OptionName);
        Assert.DoesNotContain(r.Pen.Calls, c => c.Contains("Permanent", StringComparison.OrdinalIgnoreCase));
        // the queue the config keeps still names options, and a restart restores it with the tags shown
        r.Controller.Post(new Cmd.Stop());
        r.Update(3);
        Assert.Contains(r.Config.CurrentQueue, e => e.OptionName == Wrong);
        r.Build();
        r.Update(2);
        Assert.Equal(["Right", "Second Song"], r.Snap.Queue.Select(q => q.Primary));
        Assert.All(r.Snap.Queue, q => Assert.Equal(EntryStatus.Ok, q.Status));
    }

    [Fact] // [AC-song-tags-8][EDGE-song-tags-20]
    public void Refresh_ChangedFileReRead_UnchangedNot()
    {
        var reads = new List<string>();
        using var r = TagRig(x => x.TagRead = p => { reads.Add(Path.GetFileName(p)); return SongTagFile.Read(p); });
        Assert.Equal(3, reads.Count);
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Equal(3, reads.Count);   // nothing changed: nothing read
        r.Mods.WriteBytes("Muzik", "w.scd", ToneScd(ScdLayout.A, "TITLE=Retitled by the editor", "ARTIST=Artist"));
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Equal(["w.scd"], reads.Skip(3));
        Assert.Equal("Retitled by the editor", r.Snap.Library.Get(r.Key(Wrong))!.Parsed.Primary);
        Assert.Contains(r.Log.Lines, l => l.Level == "Debug" && l.Text.StartsWith("[Pickles] Song tags: 3 files, 3 tagged, 1 read, 2 reused"));
    }

    [Fact] // [EDGE-song-tags-24]
    public void TagsArriveMidSong_NowPlayingUpdates_MemoStable_EngineAndPenumbraUntouched()
    {
        var d = new Deferred();
        using var r = TagRig(x => x.TagRun = d.Run);
        Queue(r, Wrong, Second);
        Play(r);
        Assert.Equal(("Wrong", "Order"), (new NowPlayingViewModel(r.Snap.Playback).Title, new NowPlayingViewModel(r.Snap.Playback).Rest));
        var engineSong = r.Controller.Engine.CurrentSong;
        int calls = r.Pen.Calls.Count, redraws = r.Pen.Redraws;
        d.FinishAll();
        r.Update();
        Assert.Equal(("Right", "Artist"), (new NowPlayingViewModel(r.Snap.Playback).Title, new NowPlayingViewModel(r.Snap.Playback).Rest));
        Assert.Same(engineSong, r.Controller.Engine.CurrentSong);
        Assert.Equal((calls, redraws), (r.Pen.Calls.Count, r.Pen.Redraws));
        var shown = r.Snap.Playback.Song;
        r.Update(2);
        Assert.Same(shown, r.Snap.Playback.Song);   // the same instance frame to frame (the waveform keys on it)

        // The editor retags the playing song and adds stats to its name (same base): found through Resolve, new tags shown.
        r.Mods.WriteBytes("Muzik", "w.scd", ToneScd(ScdLayout.A, "TITLE=Retagged", "ARTIST=Artist"));
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption("Wrong - Order [E5] (00:01:00)", "w.scd"), SongOption(Second, "n.scd"), SongOption(Solo, "s.scd")));
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        d.FinishAll();
        r.Update();
        Assert.Null(r.Snap.Library.Get(engineSong!.Key));
        Assert.NotNull(r.Snap.Library.Resolve(engineSong.Key).RenamedTo);
        Assert.Equal("Retagged", new NowPlayingViewModel(r.Snap.Playback).Title);

        // The editor renames the playing option to another base mid-song: the library no longer finds it, the tags stay.
        r.Mods.V4("Muzik", "Muzik Mod",
            Group("Love", Off(), SongOption("Totally Renamed (00:01:00)", "w.scd"), SongOption(Second, "n.scd"), SongOption(Solo, "s.scd")));
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        d.FinishAll();
        r.Update();
        Assert.Null(r.Snap.Library.Resolve(engineSong.Key).Song);
        Assert.Equal(("Retagged", "Artist"), (new NowPlayingViewModel(r.Snap.Playback).Title, new NowPlayingViewModel(r.Snap.Playback).Rest));
        Assert.Same(engineSong, r.Controller.Engine.CurrentSong);
    }

    [Fact] // [EDGE-song-tags-26]
    public void CancelScan_IncludesTagPass()
    {
        var d = new Deferred();
        using var r = TagRig(x => x.TagRun = d.Run);
        Assert.Single(d.Passes);
        var task = r.Controller.CancelScan();
        Assert.NotNull(task);
        Assert.False(task!.IsCompleted);   // the unload waits on the running tag pass
        d.FinishAll();
        Assert.True(task.IsCompleted);
        r.Controller.Post(new Edit.Rescan(false));
        r.Update(3);
        Assert.Single(d.Passes);   // cancelled for good: no new pass starts
    }

    [Fact] // [AC-song-tags-10][EDGE-song-tags-33]
    public void Honorific_And_Scroller_UseTagDisplay_PlayingSongKeepsTextUntilNext()
    {
        var parsed = SongNameParser.Parse(Wrong).WithTags(new SongTags("Right", "Artist"));
        Assert.Equal("Right - Artist", SongTitleText.Format(parsed));
        Assert.Equal("Right - Artist", SongTitleText.Full(parsed));
        Assert.Equal("Wrong - Order", SongTitleText.Format(SongNameParser.Parse(Wrong)));

        var textures = new FakeTitleTextures();
        int ids = 0;
        void Titles(ControllerRig x)
        {
            x.Config.HonorificTitleEnabled = true;
            x.Config.TitleVfxEnabled = true;
            x.TitleFiles = new TitleVfxFileStore(x.Log, TitleVfxFileStore.MaxPathBytes);
            x.TitleTextures = textures;
            x.TitleIds = () => (++ids).ToString("x16");
        }

        using (var r = TagRig(Titles))
        {
            Queue(r, Wrong, Second);
            Play(r);
            Assert.Equal(("Right - Artist", false), r.Honorific.Title);   // a song started after its tags are known
            Assert.Equal(["Right - Artist"], textures.Builds);             // and the scroller's text
        }

        textures.Builds.Clear();
        var d = new Deferred();
        using var late = TagRig(x => { Titles(x); x.TagRun = d.Run; });
        Queue(late, Wrong, Second);
        Play(late);
        Assert.Equal(("Wrong - Order", false), late.Honorific.Title);
        Assert.Equal(["Wrong - Order"], textures.Builds);
        int writes = late.Honorific.Writes.Count, titleCalls = late.Pen.TitleCalls.Count;
        d.FinishAll();
        late.Update(3);
        Assert.Equal(("Wrong - Order", false), late.Honorific.Title);   // the playing song keeps its title
        Assert.Equal(writes, late.Honorific.Writes.Count);
        Assert.Equal(["Wrong - Order"], textures.Builds);               // and its scroller texture: nothing rebuilt or re-applied
        Assert.Equal(titleCalls, late.Pen.TitleCalls.Count);
        late.Controller.Post(new Cmd.Next());
        late.Wait(5);
        Assert.Equal(("Second Song - Someone", false), late.Honorific.Title);   // the next song uses the tags
        Assert.Equal("Second Song - Someone", textures.Builds[^1]);
    }
}
