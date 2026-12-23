using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

/// <summary>The title scroller through the controller: ControllerRig + FakePenumbra + the real file store in the rig's mod root.</summary>
public class TitleVfxTests
{
    private const string A = "a (00:01:00)", B = "b (00:01:00)", C = "c (00:01:00)";
    private const string Trigger = "vfx/pickles20.avfx";
    private const string Leftover = "abcdef0123456789";

    private sealed class Scroller : IDisposable
    {
        public readonly ControllerRig R = new();
        public readonly FakeTitleTextures Textures = new();
        public int NextId;
        public string Folder => Path.Combine(R.Mods.Root, TitleVfxFileStore.FolderName);
        public FakePenumbra Pen => R.Pen;

        public static string Id(int n) => n.ToString("x16");

        public Scroller(bool enabled = true, Action<Scroller>? setup = null, int maxPathBytes = TitleVfxFileStore.MaxPathBytes, params string[] queue)
        {
            R.Config.TitleVfxEnabled = enabled;
            R.Config.StopEmoteEnabled = false;
            R.TitleFiles = new TitleVfxFileStore(R.Log, maxPathBytes);
            R.TitleTextures = Textures;
            R.TitleIds = () => Id(++NextId);
            setup?.Invoke(this);
            R.Start();
            R.Add(queue.Length > 0 ? queue : new[] { A, B, C });
            R.Update();
        }

        public Guid Entry(int i) => R.Controller.Queue.Entries[i].EntryId;

        public void Play(int i = 0)
        {
            R.Controller.Post(new Cmd.Play(Entry(i)));
            R.Update(2);
        }

        public string[] Files() => Directory.Exists(Folder) ? Directory.GetFiles(Folder).Select(Path.GetFileName).Order().ToArray()! : Array.Empty<string>();

        public static string[] FilesOf(params int[] ids) =>
            ids.SelectMany(n => new[] { $"scroller-{Id(n)}.avfx", $"title-{Id(n)}.atex" }).Order().ToArray();

        public IReadOnlyDictionary<string, string>? Map => Pen.TitleMods.TryGetValue(FakePenumbra.Collection, out var m) ? m.Map : null;
        public string? Tag => Pen.TitleMods.TryGetValue(FakePenumbra.Collection, out var m) ? m.Tag : null;

        public int Infos(string text) => R.Log.Lines.Count(l => l.Level == "Info" && l.Text.Contains(text));

        /// <summary>A previous session's mod and files: in Penumbra (untracked) and on disk.</summary>
        public void PlantLeftover(bool files = true)
        {
            string effect = Path.Combine(Folder, $"scroller-{Leftover}.avfx");
            Pen.UntrackedTitleMods["Cue-cumber title " + Leftover] = new Dictionary<string, string> { [Trigger] = effect };
            if (!files) return;
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(effect, [1]);
            File.WriteAllBytes(Path.Combine(Folder, $"title-{Leftover}.atex"), [1]);
        }

        public void Dispose() => R.Dispose();
    }

    // ---------------------------------------------------------------- setting off

    [Fact] // [AC-title-scroller-1]
    public void SettingOff_SongStarts_NoWritesNoTitleCalls()
    {
        using var s = new Scroller(enabled: false);
        s.Play();
        s.R.Wait(1);
        Assert.Empty(s.Pen.TitleCalls);
        Assert.Empty(s.Textures.Builds);
        Assert.False(Directory.Exists(s.Folder));
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    // ---------------------------------------------------------------- switches

    [Fact] // [AC-title-scroller-2]
    public void Play_SwitchFrame_SetsTitleMod_RedrawOnLaterFrame()
    {
        using var s = new Scroller();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Cmd.Play(s.Entry(0)));
        s.R.Update();
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);
        Assert.Equal(redraws, s.Pen.Redraws);   // the mod is in place before the song's redraw
        int addAt = s.Pen.Calls.IndexOf("TitleAdd Cue-cumber title " + Scroller.Id(1));
        s.R.Update();
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.True(s.Pen.Calls.LastIndexOf("Redraw") > addAt);
    }

    [Fact] // [AC-title-scroller-2][EDGE-title-scroller-28]
    public void TitleMod_Map_Pickles20AndPerSongTexturePath_LocalPathsUnderFolder()
    {
        using var s = new Scroller();
        s.Play();
        string id = Scroller.Id(1);
        var map = s.Map!;
        Assert.Equal(new[] { $"vfx/cuecumber/title-{id}.atex", Trigger }, map.Keys.Order());
        foreach (var k in map.Keys) Assert.Equal(k.ToLowerInvariant(), k);
        Assert.DoesNotContain(map.Keys, k => k.Contains('\\'));
        Assert.Equal(Path.Combine(s.R.Mods.Root, "Cue-cumber title", $"scroller-{id}.avfx"), map[Trigger]);
        Assert.Equal(Path.Combine(s.R.Mods.Root, "Cue-cumber title", $"title-{id}.atex"), map[$"vfx/cuecumber/title-{id}.atex"]);
        Assert.Equal(Scroller.FilesOf(1), s.Files());
        Assert.Equal("ATEX:a"u8.ToArray(), File.ReadAllBytes(map[$"vfx/cuecumber/title-{id}.atex"]));
    }

    [Fact] // [AC-title-scroller-2]
    public void Next_Prev_Autoplay_RowPlay_EachMapsThatSong()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        s.R.Controller.Post(new Cmd.Previous());
        s.R.Update(2);
        s.R.Controller.Post(new Cmd.Play(s.Entry(2)));   // a row's Play
        s.R.Update(2);
        s.R.Controller.Post(new Cmd.Play(s.Entry(1)));
        s.R.Update(2);
        s.R.Wait(64);   // b ends: autoplay to c
        Assert.Equal(new[] { "a", "b", "a", "c", "b", "c" }, s.Textures.Builds);
        Assert.Equal(6, s.Pen.TitleCalls.Count(c => c.StartsWith("TitleAdd ")));
    }

    [Fact] // [AC-title-scroller-2]
    public void Engine_TakeSongSwitch_OnceOnSuccess_NotSilenceOrFailure()
    {
        using var s = new Scroller();
        s.Play();
        int adds = s.Pen.TitleCalls.Count(c => c.StartsWith("TitleAdd "));
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update(3);
        Assert.Equal(adds, s.Pen.TitleCalls.Count(c => c.StartsWith("TitleAdd ")));   // silence: no new mod
        s.Pen.FailSetOption["c (00:01:00)"] = 5;
        s.R.Controller.Post(new Cmd.Play(s.Entry(2)));   // c can't be selected; the engine moves on to nothing after it
        s.R.Update(3);
        Assert.DoesNotContain("c", s.Textures.Builds);
        s.R.Update(10);
        Assert.Equal(1, s.Textures.Builds.Count(b => b == "a"));   // once per switch, never again per frame
    }

    [Fact] // [AC-title-scroller-9]
    public void EachSwitch_NewId_NewTag_NewTexturePath_AvfxPointsAtIt()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(new[]
        {
            "TitleAdd Cue-cumber title " + Scroller.Id(1),
            "TitleRemove Cue-cumber title " + Scroller.Id(1), "TitleAdd Cue-cumber title " + Scroller.Id(2),
        }, s.Pen.TitleCalls);
        string id = Scroller.Id(2);
        var avfx = File.ReadAllBytes(s.Map![Trigger]);
        var text = System.Text.Encoding.ASCII.GetString(avfx);
        Assert.Contains($"vfx/cuecumber/title-{id}.atex", text);
        Assert.DoesNotContain(Scroller.Id(1), text);
        Assert.True(s.Map.ContainsKey($"vfx/cuecumber/title-{id}.atex"));
    }

    [Fact] // [AC-title-scroller-9][EDGE-title-scroller-9]
    public void OldFilesDeletedAfterRedraw_NotBefore()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Wait(60.25);   // a ends: the autoplay delay runs, and b's mod is already in place
        Assert.Equal(PlaybackState.Switching, s.R.Controller.Engine.State);
        Assert.Equal("Cue-cumber title " + Scroller.Id(2), s.Tag);
        Assert.Equal(Scroller.FilesOf(1, 2), s.Files());   // a's files stay until the redraw moves the game off them
        s.R.Wait(2);
        Assert.Equal(PlaybackState.Playing, s.R.Controller.Engine.State);
        Assert.Equal(Scroller.FilesOf(2), s.Files());
    }

    [Fact] // [EDGE-title-scroller-3]
    public void SameText_SameCollection_NoNewMod()
    {
        using var s = new Scroller(queue: new[] { A, A });
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);
        Assert.Equal(Scroller.FilesOf(1), s.Files());
    }

    [Fact] // [EDGE-title-scroller-4]
    public void EmptyOrUndrawable_RemovesMod()
    {
        using var s = new Scroller(setup: x => x.Textures.EmptyFor.Add("b"));
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal("TitleClear", s.Pen.TitleCalls.Last());
        Assert.Empty(s.Pen.TitleMods);
        Assert.Empty(s.Files());   // a's files went at b's redraw
    }

    // ---------------------------------------------------------------- removal

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-25]
    public void Stop_RemovedOnStopFrame_FilesAfterSilenceRedraw()
    {
        using var s = new Scroller();
        s.Play();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update();
        Assert.Equal("TitleClear", s.Pen.TitleCalls.Last());
        Assert.Equal(redraws, s.Pen.Redraws);   // removed before the silence redraw
        Assert.Equal(Scroller.FilesOf(1), s.Files());
        s.R.Update(2);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.Equal(PlaybackState.Idle, s.R.Controller.Engine.State);
        Assert.Empty(s.Files());
        Assert.False(Directory.Exists(s.Folder));
    }

    [Fact] // [EDGE-title-scroller-25]
    public void StopBeforeSwitchRedraw_RemovedOnStopFrame()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Wait(60.25);   // autoplay delay: b's mod is set, its redraw is still to come
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update();
        Assert.Equal("TitleClear", s.Pen.TitleCalls.Last());
        Assert.Empty(s.Pen.TitleMods);
        s.R.Wait(1);   // the redraw waits for the dance's effects to stop
        s.R.Update(3);
        Assert.Empty(s.Files());
    }

    [Fact] // [AC-title-scroller-5]
    public void QueueEnd_AllFailed_WindowClosedEnd_Remove()
    {
        using (var s = new Scroller(queue: new[] { A }))
        {
            s.Play();
            s.R.Wait(62);   // the only song ends: end of the queue
            Assert.Equal(PlaybackState.Idle, s.R.Controller.Engine.State);
            Assert.Contains("TitleClear", s.Pen.TitleCalls);
            Assert.Empty(s.Pen.TitleMods);
            Assert.Empty(s.Files());
        }
        using (var s = new Scroller())
        {
            s.Play();
            s.R.WindowOpen = false;
            s.R.Wait(61);   // ends with the window closed: idle, the song stays selected, the title goes
            Assert.Equal(PlaybackState.Idle, s.R.Controller.Engine.State);
            Assert.Empty(s.Pen.TitleMods);
            Assert.Empty(s.Files());
        }
        using (var s = new Scroller())
        {
            s.Play();
            s.Pen.FailSetOption["b (00:01:00)"] = 5;
            s.Pen.FailSetOption["c (00:01:00)"] = 5;
            s.R.Wait(64);   // every later song fails
            Assert.Equal(PlaybackState.Idle, s.R.Controller.Engine.State);
            Assert.Empty(s.Pen.TitleMods);
            Assert.Empty(s.Files());
        }
    }

    [Fact] // [EDGE-song-swap-34]
    public void TakePenumbraChanged_TrueOnceAfterSetOrRemove()
    {
        using var s = new Scroller(enabled: false);
        s.Play();
        var song = s.R.Controller.Engine.CurrentSong!;
        var scroller = new TitleScroller(s.Pen, new TitleVfxFileStore(s.R.Log), s.Textures, s.R.Log, () => Scroller.Id(100 + ++s.NextId));
        TitleVfxFrame F(bool on, bool sw) => new(on, PlaybackState.Playing, false, song, sw, sw, true, true, PenumbraStatus.Available, PenumbraEvents.None);
        Assert.False(scroller.TakePenumbraChanged());
        for (int i = 0; i < 20 && !s.Pen.TitleMods.Any(); i++) scroller.Update(F(true, i == 0 || !s.Pen.TitleMods.Any()));
        Assert.NotEmpty(s.Pen.TitleMods);
        Assert.True(scroller.TakePenumbraChanged());
        Assert.False(scroller.TakePenumbraChanged());
        scroller.Update(F(true, false));
        Assert.False(scroller.TakePenumbraChanged());   // nothing written
        scroller.Update(F(false, false));   // unticked: its mod removed
        Assert.Empty(s.Pen.TitleMods);
        Assert.True(scroller.TakePenumbraChanged());
        Assert.False(scroller.TakePenumbraChanged());
        scroller.Dispose();
    }

    [Fact] // [AC-song-swap-4][EDGE-song-swap-34]
    public void ScrollerUntickedMidSong_ThenNext_Redraws()
    {
        var emitter = new FakeSongEmitter();
        using var s = new Scroller(setup: x =>
        {
            x.R.Config.ExperimentalSongSwap = true;
            x.R.SongEmitter = emitter;
            x.Pen.Resolver = p => p == SwapSongs.GamePath && x.Pen.Selected("Muzik", "Love") is { Length: > 3 } sel ? Path.GetFullPath(Path.Combine(x.R.Mods.Root, "Muzik", sel[..1] + ".scd")) : p;
        });
        s.Play();
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(redraws + 1, s.Pen.Redraws);   // the scroller's removal is owed a redraw
        Assert.DoesNotContain("Hold", emitter.Calls);
        s.R.Controller.Post(new Cmd.Next());   // that redraw paid it: the next song-only switch swaps
        s.R.Update(8);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.Contains("Hold", emitter.Calls);
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-2]
    public void SettingOff_RemovesDeletesReleasesFont()
    {
        using var s = new Scroller();
        s.Play();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update();
        Assert.False(s.R.Config.TitleVfxEnabled);
        Assert.Equal("TitleClear", s.Pen.TitleCalls.Last());
        Assert.Equal(redraws, s.Pen.Redraws);   // no redraw: the panel goes at the next one
        Assert.Empty(s.Files());
        Assert.Equal(1, s.Textures.Releases);
    }

    [Fact] // [EDGE-title-scroller-2][EDGE-title-scroller-15]
    public void DisableMidSong_RemovesNoRedraw_HeldFileRetried()
    {
        using var s = new Scroller();
        s.Play();
        string held = s.Map![Trigger];
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            s.R.Controller.Post(new Edit.SetTitleVfx(false));
            s.R.Update();
            Assert.Equal(new[] { Path.GetFileName(held) }, s.Files());   // still held: kept for the next cleanup
        }
        s.R.Controller.Dispose();   // unload's cleanup tries again
        Assert.Empty(s.Files());
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-14]
    public void Logout_RemovesDeletes()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Game.PlayerPresent = false;
        s.R.Game.LoggedIn = false;
        s.R.Update();
        Assert.Contains("TitleClear", s.Pen.TitleCalls);
        Assert.Empty(s.Pen.TitleMods);
        Assert.Empty(s.Files());
        int calls = s.Pen.TitleCalls.Count;
        s.R.Update(20);
        Assert.Equal(calls, s.Pen.TitleCalls.Count);   // nothing more while logged out
    }

    [Fact] // [EDGE-title-scroller-14]
    public void Logout_RemovesWithoutCharacter()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.Lookup = CollectionLookup.NoCharacter;
        s.R.Game.PlayerPresent = false;
        s.R.Game.LoggedIn = false;
        s.R.Update();
        Assert.Empty(s.Pen.TitleMods);   // RemoveTitleVfx needs no character
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-15]
    public void Controller_Dispose_DeletesFiles()
    {
        using var s = new Scroller();
        s.Play();
        Assert.NotEmpty(s.Files());
        s.R.Controller.Dispose();
        Assert.Empty(s.Files());
        Assert.True(s.Textures.Disposed);
    }

    // ---------------------------------------------------------------- mid-song toggles

    [Fact] // [EDGE-title-scroller-1]
    public void EnableMidSong_NewModAtOnce_NoRedraw()
    {
        using var s = new Scroller(enabled: false);
        s.Play();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Edit.SetTitleVfx(true));
        s.R.Update();
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);
        Assert.Equal(redraws, s.Pen.Redraws);
        Assert.Equal(1, s.Textures.Preloads);   // the font starts loading as the setting turns on
        s.R.Update(10);
        Assert.Single(s.Pen.TitleCalls);
        Assert.Equal(1, s.Textures.Preloads);
    }

    [Fact] // [EDGE-title-scroller-1][EDGE-title-scroller-37]
    public void EnableMidSong_RunsRecovery()
    {
        using var s = new Scroller(enabled: false, setup: x => x.PlantLeftover());
        Assert.Contains("TitleRemoveTag Cue-cumber title " + Leftover, s.Pen.TitleCalls);
        s.Play();
        s.R.Controller.Post(new Edit.SetTitleVfx(true));
        s.R.Update();
        Assert.Equal(1, s.Pen.TitleCalls.Count(c => c.StartsWith("TitleRemoveTag")));   // once per session
        Assert.Equal("TitleAdd Cue-cumber title " + Scroller.Id(1), s.Pen.TitleCalls.Last());
    }

    // ---------------------------------------------------------------- interruptions

    [Fact] // [EDGE-title-scroller-10][EDGE-title-scroller-11]
    public void ZoneChange_NoCalls_NoRewrite()
    {
        using var s = new Scroller();
        s.Play();
        int calls = s.Pen.TitleCalls.Count;
        s.R.Game.PlayerPresent = false;
        s.R.Update(5);
        s.R.Game.PlayerPresent = true;
        s.R.Update(5);
        Assert.Equal(calls, s.Pen.TitleCalls.Count);
        Assert.Equal(Scroller.FilesOf(1), s.Files());
        Assert.NotEmpty(s.Pen.TitleMods);
    }

    [Fact] // [EDGE-title-scroller-10]
    public void SwitchInterrupted_ZoneKeeps_MissingForgets()
    {
        using var s = new Scroller();
        s.Play();
        s.R.Wait(60.25);   // b's switch, its redraw still to come
        s.R.Game.PlayerPresent = false;
        s.R.Wait(3);
        Assert.Equal(Scroller.FilesOf(1, 2), s.Files());   // a zone change keeps everything
        s.Pen.NextStatus = PenumbraStatus.Missing;
        s.Pen.PendingEvents = PenumbraEvents.Disposed;
        s.R.Update();
        Assert.Empty(s.Files());   // Penumbra gone: forgotten and deleted
    }

    [Fact] // [EDGE-title-scroller-12]
    public void PenumbraMissingOrDisposed_ForgetsDeletes_ReaddsNextSwitch()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.NextStatus = PenumbraStatus.Missing;
        s.Pen.PendingEvents = PenumbraEvents.Disposed;
        s.Pen.TitleMods.Clear();   // Penumbra's temporary mods went with it
        s.R.Update();
        Assert.Empty(s.Files());
        Assert.Equal(TitleVfxProblem.PenumbraMissing, s.R.Controller.Snapshot.TitleVfxProblem);
        int calls = s.Pen.TitleCalls.Count;
        s.R.Update(30);
        Assert.Equal(calls, s.Pen.TitleCalls.Count);   // nothing per frame while it's gone
        s.Pen.NextStatus = PenumbraStatus.Available;
        s.Pen.PendingEvents = PenumbraEvents.Initialized;
        s.R.Update(3);
        s.Play(1);
        Assert.Equal("TitleAdd Cue-cumber title " + Scroller.Id(2), s.Pen.TitleCalls.Last());
        Assert.Equal(Scroller.FilesOf(2), s.Files());
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-29]
    public void ModsDisabled_KeepsTracked_RemovesWhenReachable_DeletesAfterConfirmedRemoval()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.NextStatus = PenumbraStatus.ModsDisabled;
        s.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        s.R.Update();
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update(3);
        Assert.DoesNotContain("TitleClear", s.Pen.TitleCalls);
        Assert.NotEmpty(s.Pen.TitleMods);
        Assert.Equal(Scroller.FilesOf(1), s.Files());
        s.Pen.NextStatus = PenumbraStatus.Available;
        s.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
        s.R.Update(2);
        Assert.Contains("TitleClear", s.Pen.TitleCalls);
        Assert.Empty(s.Pen.TitleMods);
        Assert.Empty(s.Files());
    }

    // ---------------------------------------------------------------- failures

    [Fact] // [EDGE-title-scroller-18]
    public void WriteFails_NextSong_EarlierTitleRemoved_HintIsTheFolder()
    {
        using var s = new Scroller();
        s.Play();
        Assert.Single(s.Pen.TitleMods);
        s.Pen.Root = null;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(3);
        Assert.Empty(s.Pen.TitleMods);   // not song a's title over song b
        Assert.Contains("TitleClear", s.Pen.TitleCalls);
        Assert.Equal(TitleVfxProblem.FolderUnusable, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-23]
    public void BuildThrows_SongSkipped_OnceNotEveryFrame_ControllerKeepsPublishing()
    {
        using var s = new Scroller(enabled: false);
        s.Play();
        s.Textures.Throw = new InvalidOperationException("boom");
        s.R.Controller.Post(new Edit.SetTitleVfx(true));
        s.R.Update(10);
        Assert.Single(s.Textures.Builds);
        Assert.Single(s.R.Log.Lines, l => l.Level == "Warning" && l.Text.Contains("the title couldn't be drawn"));
        Assert.True(s.R.Controller.Snapshot.TitleVfxEnabled);   // the snapshot still updates
        s.Textures.Throw = null;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Contains(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));
    }

    [Fact] // [EDGE-title-scroller-18]
    public void NoModRoot_NothingWritten()
    {
        using var s = new Scroller();
        s.Pen.Root = null;
        s.Play();
        Assert.DoesNotContain(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));
        Assert.Equal(TitleVfxProblem.FolderUnusable, s.R.Controller.Snapshot.TitleVfxProblem);
        s.Pen.Root = s.R.Mods.Root;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Contains(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));   // retried at the next switch
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-31]
    public void LocalPathTooLong_NothingWritten_Hint()
    {
        using var s = new Scroller(maxPathBytes: 20);
        s.Play();
        Assert.DoesNotContain(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));
        Assert.False(Directory.Exists(s.Folder));
        Assert.Equal(TitleVfxProblem.PathTooLong, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-19]
    public void AddFailed_DiscardsFiles_Hint()
    {
        using var s = new Scroller(setup: x => x.Pen.FailTitleAdd = 8);
        s.Play();
        Assert.Empty(s.Files());
        Assert.Equal(TitleVfxProblem.WriteRefused, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.Equal(1, s.Infos("Title scroller: not set: Penumbra refused the temporary mod."));
    }

    [Fact] // [EDGE-title-scroller-19]
    public void AddFailedAfterRemove_Logged()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.FailTitleAdd = 8;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update();
        Assert.Empty(s.Pen.TitleMods);
        Assert.Equal(Scroller.FilesOf(1), s.Files());   // b's discarded; a's go after the redraw
        s.R.Update();
        Assert.Empty(s.Files());
        Assert.Equal(1, s.Infos("Title scroller: not set: Penumbra refused the temporary mod."));
    }

    [Fact] // [EDGE-title-scroller-33]
    public void OldRemoveFails_NewNotAdded_FilesDiscarded()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.FailTitleRemove = 2;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal("TitleRemove Cue-cumber title " + Scroller.Id(1), s.Pen.TitleCalls.Last());
        Assert.Equal("Cue-cumber title " + Scroller.Id(1), s.Tag);
        Assert.Equal(Scroller.FilesOf(1), s.Files());   // the new one's files discarded, the old kept with its mod
    }

    [Fact] // [AC-cue-issues-18]
    public void SongRedraw_WaitsForTitle()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.Drawing);
        s.R.Controller.Post(new Cmd.Play(s.Entry(0)));
        s.R.Update();
        int redraws = s.Pen.Redraws;
        s.R.Update(2);
        Assert.Equal(redraws, s.Pen.Redraws);   // held for the title
        Assert.Empty(s.Pen.TitleCalls);
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Update();
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);
        s.R.Update();
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, s.R.Snap.Playback.State);
        s.R.Update();
        Assert.Equal(new[] { "b" }, s.Textures.Prepared);   // the next one is drawn while this plays
    }

    [Fact] // [EDGE-cue-issues-21]
    public void TitleLate_RedrawAfterHalfSecond_NoTitle()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.Drawing);
        s.R.Controller.Post(new Cmd.Play(s.Entry(0)));
        s.R.Update();
        int redraws = s.Pen.Redraws;
        s.R.Wait(0.3);
        Assert.Equal(redraws, s.Pen.Redraws);
        s.R.Wait(0.5);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.Equal(PlaybackState.Playing, s.R.Snap.Playback.State);
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Update(5);
        Assert.Empty(s.Pen.TitleCalls);   // this song plays without one
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Single(s.Pen.TitleCalls);
    }

    [Fact] // [EDGE-cue-issues-21]
    public void TitleLate_AfterAutoplayDelay_HalfSecondCountsFromTheRedraw()
    {
        using var s = new Scroller();
        s.R.Config.SwitchDelaySeconds = 2;
        s.Play();
        s.Textures.Status = TitleTextureStatus.Drawing;
        for (int i = 0; i < 700 && s.R.Snap.Playback.State != PlaybackState.Switching; i++) s.R.Wait(0.1);
        Assert.Equal(PlaybackState.Switching, s.R.Snap.Playback.State);
        int redraws = s.Pen.Redraws;
        s.R.Wait(2.2);   // the redraw was due at 2 s
        Assert.Equal(redraws, s.Pen.Redraws);
        s.R.Wait(0.5);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
    }

    [Fact] // [EDGE-cue-issues-22]
    public void TurnedOffWhileDrawing_NextSongsDontWait()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.Drawing);
        s.R.Controller.Post(new Cmd.Play(s.Entry(0)));
        s.R.Update();
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update(2);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(redraws + 2, s.Pen.Redraws);
    }

    [Fact] // [AC-cue-issues-18][AC-cue-issues-19]
    public void CancelScan_WaitsForTheCutAndTheDrawing()
    {
        var cut = new TaskCompletionSource();
        var title = new TaskCompletionSource();
        using var s = new Scroller(setup: x => x.R.Seeks = new FakeSeekFiles { Running = cut.Task });
        s.Textures.Running = title.Task;
        var wait = s.R.Controller.CancelScan();
        Assert.Equal(1, s.R.Seeks!.CancelAlls);
        Assert.False(wait!.IsCompleted);
        cut.SetResult();
        Assert.False(wait.IsCompleted);
        title.SetResult();
        Assert.True(wait.Wait(5000));
    }

    [Fact] // [EDGE-cue-issues-46]
    public void NewTitleDrawing_OldOneRemovedBeforeRedraw()
    {
        using var s = new Scroller();
        s.Play();
        Assert.NotNull(s.Map);
        s.Textures.Status = TitleTextureStatus.Drawing;
        int redraws = s.Pen.Redraws;
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update();
        Assert.Null(s.Map);   // gone on the switch's frame
        Assert.Equal(redraws, s.Pen.Redraws);
        Assert.Equal(Scroller.FilesOf(1), s.Files());   // its files after the redraw
        s.R.Wait(1);
        Assert.Equal(redraws + 1, s.Pen.Redraws);
        Assert.Null(s.Map);
        Assert.Empty(s.Files());
    }

    [Fact] // [EDGE-title-scroller-30]
    public void FontNotReady_SongWaits_NeverBlocks_AddedOnceLoaded()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.NotReady);
        s.Play();
        s.R.Update(10);
        Assert.Empty(s.Pen.TitleCalls.Where(c => c.StartsWith("TitleAdd")));
        Assert.Single(s.R.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("the font is still loading"));   // once, not per frame
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
        int redraws = s.Pen.Redraws;
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Update();
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);   // the same song, no switch
        Assert.Equal(redraws, s.Pen.Redraws);
        s.R.Update(10);
        Assert.Single(s.Pen.TitleCalls);
    }

    [Fact] // [EDGE-title-scroller-1][EDGE-title-scroller-30]
    public void EnableMidSong_FontStillLoading_AddedWhenLoaded()
    {
        using var s = new Scroller(enabled: false);
        s.Play();
        s.Textures.Status = TitleTextureStatus.NotReady;
        s.R.Controller.Post(new Edit.SetTitleVfx(true));
        s.R.Update(5);
        Assert.Empty(s.Pen.TitleCalls);
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Update();
        Assert.Equal(new[] { "TitleAdd Cue-cumber title " + Scroller.Id(1) }, s.Pen.TitleCalls);
    }

    [Fact] // [EDGE-title-scroller-30]
    public void FontStillLoading_StopBeforeLoaded_NothingAdded()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.NotReady);
        s.Play();
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update(3);
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Update(5);
        Assert.DoesNotContain(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-2]
    public void SettingOff_RemovalRefused_RetriedAtNextChange()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.FailTitleClear = 6;
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update(5);
        Assert.NotEmpty(s.Pen.TitleMods);
        s.Pen.FailTitleClear = null;
        s.Pen.PendingEvents = PenumbraEvents.EnabledChanged;   // a change: the refusal is tried again
        s.R.Update(2);
        Assert.Equal(2, s.Pen.TitleCalls.Count(c => c == "TitleClear"));   // tried once at untick, once at the change, not every frame
        Assert.Empty(s.Pen.TitleMods);
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-2]
    public void SettingOff_WhilePenumbraMissing_FontsReleased()
    {
        using var s = new Scroller();
        s.Play();
        s.Pen.NextStatus = PenumbraStatus.Missing;
        s.R.Update(2);
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update(3);
        Assert.Equal(1, s.Textures.Releases);
    }

    [Fact] // [AC-title-scroller-5][EDGE-title-scroller-2][EDGE-title-scroller-29]
    public void SettingOff_WhilePenumbraUnavailableOrCharacterAway_RemovedOnceReachable()
    {
        using (var s = new Scroller())
        {
            s.Play();
            s.Pen.NextStatus = PenumbraStatus.ModsDisabled;
            s.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            s.R.Update();
            s.R.Controller.Post(new Edit.SetTitleVfx(false));
            s.R.Update(3);
            Assert.DoesNotContain("TitleClear", s.Pen.TitleCalls);
            s.Pen.NextStatus = PenumbraStatus.Available;
            s.Pen.PendingEvents = PenumbraEvents.EnabledChanged;
            s.R.Update(2);
            Assert.Contains("TitleClear", s.Pen.TitleCalls);
            Assert.Empty(s.Pen.TitleMods);
            Assert.Empty(s.Files());
            Assert.Equal(1, s.Textures.Releases);
        }
        using (var s = new Scroller())
        {
            s.Play();
            s.R.Game.PlayerPresent = false;   // a loading screen
            s.R.Controller.Post(new Edit.SetTitleVfx(false));
            s.R.Update(3);
            Assert.DoesNotContain("TitleClear", s.Pen.TitleCalls);
            s.R.Game.PlayerPresent = true;
            s.R.Update();
            Assert.Contains("TitleClear", s.Pen.TitleCalls);
            Assert.Empty(s.Pen.TitleMods);
            Assert.Equal(1, s.Textures.Releases);
        }
    }

    [Fact] // [EDGE-title-scroller-21]
    public void NoFont_Hint_RetriedOnToggle()
    {
        using var s = new Scroller(setup: x => x.Textures.Status = TitleTextureStatus.NoFont);
        s.Play();
        Assert.Equal(TitleVfxProblem.NoFont, s.R.Controller.Snapshot.TitleVfxProblem);
        s.R.Controller.Post(new Edit.SetTitleVfx(false));
        s.R.Update();
        Assert.Equal(1, s.Textures.Releases);
        s.Textures.Status = TitleTextureStatus.Ready;
        s.R.Controller.Post(new Edit.SetTitleVfx(true));
        s.R.Update();
        Assert.Contains(s.Pen.TitleCalls, c => c.StartsWith("TitleAdd"));
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    // ---------------------------------------------------------------- resolve checks

    [Fact] // [AC-title-scroller-6][EDGE-title-scroller-20]
    public void Conflict_OtherFileForPickles20_HintOneInfo_ModKept()
    {
        using var s = new Scroller(setup: x => x.Pen.OtherMappings[Trigger] = @"C:\mods\Other Pack\vfx\pickles20.avfx");
        s.Play();
        Assert.Equal(TitleVfxProblem.Conflict, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.Equal(1, s.Infos("Title scroller: problem: Conflict."));
        Assert.NotEmpty(s.Pen.TitleMods);
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(1, s.Infos("Title scroller: problem: Conflict."));   // one line while it stays
    }

    [Fact] // [AC-title-scroller-6]
    public void Conflict_ClearsWhenOurs()
    {
        using var s = new Scroller(setup: x => x.Pen.OtherMappings[Trigger] = @"C:\mods\Other Pack\vfx\pickles20.avfx");
        s.Play();
        s.Pen.OtherMappings.Clear();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-32]
    public void Resolve_BarePathAfterSet_NotAppliedHintOneInfo()
    {
        using var s = new Scroller(setup: x => x.Pen.Resolver = p => p);
        s.Play();
        Assert.Equal(TitleVfxProblem.NotApplied, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.Equal(1, s.Infos("Title scroller: problem: NotApplied."));
    }

    [Fact] // [EDGE-title-scroller-20]
    public void Resolve_Throws_DebugOnly()
    {
        using var s = new Scroller(setup: x => x.Pen.ResolveThrows = true);
        s.Play();
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.Contains(s.R.Log.Lines, l => l.Level == "Debug" && l.Text.Contains("Title scroller: the check failed"));
        Assert.DoesNotContain(s.R.Log.Lines, l => l.Level is "Warning" or "Error");
    }

    // ---------------------------------------------------------------- leftovers from an earlier session

    [Fact] // [AC-title-scroller-6][EDGE-title-scroller-37][EDGE-title-scroller-16]
    public void StaleOwnMapping_RecoveredByIdFromFileName_RemovedBeforeAdd_NotConflict()
    {
        using var s = new Scroller(setup: x => x.PlantLeftover());
        var calls = s.Pen.Calls;
        int remove = calls.IndexOf("TitleRemoveTag Cue-cumber title " + Leftover);
        Assert.True(remove > calls.IndexOf("Resolve " + Trigger));
        Assert.Empty(s.Files());   // swept after the leftover mod went
        s.Play();
        Assert.True(calls.IndexOf("TitleAdd Cue-cumber title " + Scroller.Id(1)) > remove);
        Assert.Equal(TitleVfxProblem.None, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.Equal(1, s.Infos("Title scroller: removed an earlier session's leftover mod: OK."));
    }

    [Fact] // [EDGE-title-scroller-37]
    public void StaleOwnMapping_FilesAlreadySwept_StillRecovered()
    {
        using var s = new Scroller(setup: x => x.PlantLeftover(files: false));
        Assert.Contains("TitleRemoveTag Cue-cumber title " + Leftover, s.Pen.TitleCalls);
        Assert.Empty(s.Pen.UntrackedTitleMods);
    }

    [Fact] // [EDGE-title-scroller-37]
    public void StaleOwnMapping_SeenAtResolveCheck_RemovedLoggedAsCleanup_NoRedraw()
    {
        using var s = new Scroller();
        string stale = Path.Combine(s.Folder, $"scroller-{Leftover}.avfx");
        s.Pen.Resolver = p => stale;
        int redraws = s.Pen.Redraws;
        s.Play();
        Assert.Equal(redraws + 1, s.Pen.Redraws);   // the song's own redraw only
        Assert.Contains("TitleRemoveTag Cue-cumber title " + Leftover, s.Pen.TitleCalls);
        Assert.Equal(1, s.Infos("Title scroller: removed a leftover mod: OK."));
        Assert.NotEqual(TitleVfxProblem.Conflict, s.R.Controller.Snapshot.TitleVfxProblem);
    }

    [Fact] // [EDGE-title-scroller-37]
    public void OurFolderButNameNotOurPattern_IsConflict()
    {
        using var s = new Scroller();
        s.Pen.Resolver = p => Path.Combine(s.Folder, "somebody-else.avfx");
        s.Play();
        Assert.Equal(TitleVfxProblem.Conflict, s.R.Controller.Snapshot.TitleVfxProblem);
        Assert.DoesNotContain(s.Pen.TitleCalls, c => c.StartsWith("TitleRemoveTag"));
    }

    [Fact] // [EDGE-title-scroller-37][EDGE-title-scroller-16]
    public void SettingOff_StaleOwnMapping_StillRemovedOncePerSession()
    {
        using var s = new Scroller(enabled: false, setup: x => x.PlantLeftover());
        s.Play();
        s.R.Wait(3);
        Assert.Equal(new[] { "TitleRemoveTag Cue-cumber title " + Leftover }, s.Pen.TitleCalls);
        Assert.Empty(s.Files());
    }

    [Fact] // [EDGE-title-scroller-16]
    public void Sweep_RunsAfterSessionRecoveryResolve_AnySetting()
    {
        using var s = new Scroller(enabled: false, setup: x =>
        {
            Directory.CreateDirectory(x.Folder);
            File.WriteAllBytes(Path.Combine(x.Folder, $"title-{Leftover}.atex"), [1]);
            File.WriteAllBytes(Path.Combine(x.Folder, "keep-me.txt"), [1]);
        });
        Assert.Contains("Resolve " + Trigger, s.Pen.Calls);
        Assert.Equal(new[] { "keep-me.txt" }, s.Files());
    }

    [Fact] // [EDGE-title-scroller-37]
    public void StaleOwnMapping_TwoLeftovers_ClearedOnePerResolve()
    {
        using var s = new Scroller();
        var stale = new Queue<string>(new[] { "1111111111111111", "2222222222222222" });
        s.Pen.Resolver = p => stale.Count > 0 ? Path.Combine(s.Folder, $"scroller-{stale.Dequeue()}.avfx") : s.Map?[Trigger] ?? p;
        s.R.Update();   // nothing new: the session check ran at start (before this resolver)
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        Assert.Equal(new[] { "TitleRemoveTag Cue-cumber title 1111111111111111", "TitleRemoveTag Cue-cumber title 2222222222222222" },
                     s.Pen.TitleCalls.Where(c => c.StartsWith("TitleRemoveTag")));
    }

    [Fact] // [EDGE-title-scroller-38]
    public void StaleRemovalFails_AddStillProceeds_OneInfoLine()
    {
        using var s = new Scroller(setup: x => { x.PlantLeftover(); x.Pen.FailTitleRemoveTag = 3; });
        Assert.Equal(1, s.Infos("Title scroller: removed an earlier session's leftover mod: failed."));
        s.Pen.FailTitleRemoveTag = null;
        s.Play();
        Assert.Contains("TitleAdd Cue-cumber title " + Scroller.Id(1), s.Pen.TitleCalls);
    }

    // ---------------------------------------------------------------- quiet and private

    [Fact] // [EDGE-title-scroller-23]
    public void Playing500Frames_NoExtraWork()
    {
        using var s = new Scroller();
        s.Play();
        int calls = s.Pen.Calls.Count(c => c.StartsWith("Title") || c.StartsWith("Resolve"));
        int builds = s.Textures.Builds.Count;
        s.R.Update(500);
        Assert.Equal(calls, s.Pen.Calls.Count(c => c.StartsWith("Title") || c.StartsWith("Resolve")));
        Assert.Equal(builds, s.Textures.Builds.Count);
    }

    [Fact] // [EDGE-title-scroller-22]
    public void SeekAndApplyNow_Unchanged()
    {
        using var s = new Scroller(setup: x => x.R.Seeks = new FakeSeekFiles());
        s.Play();
        int calls = s.Pen.TitleCalls.Count;
        s.R.Controller.Post(new Cmd.Seek(s.Entry(0), TimeSpan.FromSeconds(30)));
        s.R.Update(3);
        Assert.Equal(calls, s.Pen.TitleCalls.Count);
        Assert.Equal(Scroller.FilesOf(1), s.Files());
    }

    [Fact] // [EDGE-title-scroller-27]
    public void TitleLogLines_NoPathsNoCollectionIds()
    {
        using var s = new Scroller(setup: x => { x.PlantLeftover(); x.Pen.OtherMappings[Trigger] = @"C:\mods\Other Pack\x.avfx"; });
        s.Play();
        s.R.Controller.Post(new Cmd.Next());
        s.R.Update(2);
        s.R.Controller.Post(new Cmd.Stop());
        s.R.Update(3);
        var lines = s.R.Log.Lines.Where(l => l.Text.Contains("Title scroller")).ToList();
        Assert.NotEmpty(lines);
        foreach (var l in lines)
        {
            Assert.DoesNotContain(s.R.Mods.Root, l.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Other Pack", l.Text);
            Assert.DoesNotContain(FakePenumbra.Collection.ToString(), l.Text, StringComparison.OrdinalIgnoreCase);
        }
    }
}
