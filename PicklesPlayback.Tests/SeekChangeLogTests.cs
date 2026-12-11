using PicklesPlayback.Library;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests;

/// <summary>The seek lines of the Penumbra change log, and the seek's cause.</summary>
public class SeekChangeLogTests
{
    private static Song Song() => Lib(Mod("M", G("M", "P", OffOpt(), S("a (00:01:00)")))).Songs[0];
    private static readonly ChangeCause Bar = ChangeCause.Of(new Cmd.Seek(Guid.Empty, TimeSpan.Zero) { Source = CommandSource.Window });

    [Fact] // [AC-song-seek-6]
    public void ChangeCause_Seek_DescribeAndOf()
    {
        Assert.Equal(ChangeReason.Seek, Bar.Reason);
        Assert.Equal("progress bar seek", Bar.Describe());
        Assert.Equal("playback interrupted", new ChangeCause(ChangeReason.Interrupted).Describe());
    }

    [Fact] // [AC-song-seek-6]
    public void ChangeLog_SeekLines()
    {
        var log = new FakeLog();
        var cl = new PenumbraChangeLog(log);
        var at = TimeSpan.FromSeconds(83);
        cl.Seeked(Bar, Song(), at, new SeekRedirect(SeekRedirectOutcome.Set, IpcResult.Success));
        cl.Seeked(Bar, Song(), at, new SeekRedirect(SeekRedirectOutcome.RemoveFailed, new IpcResult(19)));
        cl.Seeked(Bar, Song(), at, new SeekRedirect(SeekRedirectOutcome.AddFailed, new IpcResult(8)));
        cl.Seeked(Bar, Song(), at, new SeekRedirect(SeekRedirectOutcome.AddFailedAfterRemove, new IpcResult(8)));
        cl.SeekNotMade(Bar, Song(), at, "the song's file can't be cut");
        cl.SeekRemoved(new ChangeCause(ChangeReason.Next, CommandSource.Window), IpcResult.Success);
        cl.SeekRemoved(new ChangeCause(ChangeReason.Stop, CommandSource.Chat), new IpcResult(19));
        cl.Redraw(Bar, Song(), true, seekTo: at);
        cl.Redraw(Bar, Song(), true, cue: true, seekTo: at);
        const string jump = "[Pickles] Penumbra change: jump in \"a (00:01:00)\" to 1:23: Cue-cumber's seek temporary mod points the song at a cut copy, in the character's collection";
        Assert.Equal(new[]
        {
            ("Info", jump + ". Trigger: progress bar seek. Result: OK (0 success)."),
            ("Warning", jump + " (removing the earlier jump's failed: it stays). Trigger: progress bar seek. Result: failed (19 locked by another plugin)."),
            ("Warning", jump + ". Trigger: progress bar seek. Result: failed (code 8)."),
            ("Warning", jump + " (the earlier jump's was removed). Trigger: progress bar seek. Result: failed (code 8)."),
            ("Warning", "[Pickles] Penumbra change for \"a (00:01:00)\" not made: jump to 1:23: the song's file can't be cut. Trigger: progress bar seek."),
            ("Info", "[Pickles] Penumbra change: remove Cue-cumber's seek temporary mod. Trigger: Next button. Result: OK (0 success)."),
            ("Warning", "[Pickles] Penumbra change: remove Cue-cumber's seek temporary mod. Trigger: /pickles stop. Result: failed (19 locked by another plugin)."),
            ("Info", "[Pickles] Penumbra redraw (jump in \"a (00:01:00)\" to 1:23). Trigger: progress bar seek. Result: OK."),
            ("Info", "[Pickles] Penumbra redraw (jump in \"a (00:01:00)\" to 1:23, with dances & VFX). Trigger: progress bar seek. Result: OK."),
        }, log.Lines);
    }

    [Fact] // [AC-song-seek-8]
    public void SeekStrings_ExistInEnglishJson()
    {
        var keys = new[] { "NowPlaying.SeekTip.Fmt", "NowPlaying.SeekUnsupported", "NowPlaying.SeekReadFailed", "NowPlaying.SeekPastEnd",
                           "NowPlaying.SeekRefused.Fmt", "NowPlaying.SeekRefusedUndone.Fmt", "NowPlaying.SeekCleanupFailed.Fmt" };
        foreach (var lang in new[] { "en", "de", "es", "fr", "ja", "ko", "ru", "zh" })
        {
            using var doc = System.Text.Json.JsonDocument.Parse(Repo.Read(Path.Combine("PicklesPlayback", "Localization", lang + ".json")));
            foreach (var k in keys)
                Assert.True(doc.RootElement.TryGetProperty(k, out var e) && e.GetProperty("message").GetString()!.Length > 0, $"{lang}: {k}");
        }
        Assert.Contains("{0}", PicklesPlayback.Localization.Strings.NowPlaying.SeekTipFmt);
    }

    [Fact] // [AC-song-seek-6][EDGE-song-seek-32]
    public void SeekLogs_NoPathsNoCollectionId()
    {
        // engine lines over a whole seek life, with a song whose sources carry a full path
        var s = new FakeSeekFiles();
        var r = new EngineRig(s, S("a (00:01:00)"), S("b (00:01:00)"));
        var ids = r.AddAll("a (00:01:00)", "b (00:01:00)");
        r.Frame(new Cmd.Play(ids[0]));
        r.Frame();
        r.Frame(new Cmd.Seek(ids[0], TimeSpan.FromSeconds(30)));
        r.Frame();
        r.Pen.FailSeekRemove = 19;
        r.Frame(new Cmd.Seek(ids[0], TimeSpan.FromSeconds(40)));
        r.Frame(new Cmd.Stop());
        r.Frame();
        Assert.NotEmpty(r.Log.Lines);
        foreach (var (_, text) in r.Log.Lines)
        {
            Assert.DoesNotContain(FakePenumbra.Collection.ToString(), text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("cut-", text);
            Assert.DoesNotContain(@":\", text);
        }
    }
}
