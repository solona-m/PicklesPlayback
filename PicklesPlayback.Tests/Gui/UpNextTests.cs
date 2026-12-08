using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;
using Xunit;
using Cmd = PicklesPlayback.Playback.PlaybackCommand;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The mini player's "Up next" line: the song the transport starts next.</summary>
public class UpNextTests
{
    private static QueueRow R(string name, EntryStatus status = EntryStatus.Ok, bool played = false, string? primary = null) =>
        new(Guid.NewGuid(), new SongKey("M", "P", name), primary ?? name, "", name, null, null, status, null, false, played);

    private static ControllerSnapshot Snap(IReadOnlyList<QueueRow> rows, PlaybackState state, Guid? current = null, Guid? last = null, bool stopping = false) =>
        ControllerSnapshot.Initial with
        {
            Queue = rows,
            Playback = PlaybackSnapshot.Initial with { State = state, CurrentEntryId = current, LastPlayedEntryId = last, Stopping = stopping },
        };

    [Fact] // [AC-shift-select-mini-mode-10][EDGE-shift-select-mini-mode-24]
    public void UpNext_Playing_SkipsFlaggedRows()
    {
        var rows = new[] { R("a"), R("b", EntryStatus.Stale), R("c", EntryStatus.Unplayable), R("d", EntryStatus.Failed), R("e") };
        Assert.Equal(rows[4], QueueViewModel.UpNext(Snap(rows, PlaybackState.Playing, rows[0].EntryId)));
        Assert.Equal(rows[4], QueueViewModel.UpNext(Snap(rows, PlaybackState.Switching, rows[0].EntryId)));
    }

    [Fact] // [EDGE-shift-select-mini-mode-25]
    public void UpNext_LastPlayablePlaying_Null()
    {
        var rows = new[] { R("a"), R("b"), R("c", EntryStatus.Stale) };
        Assert.Null(QueueViewModel.UpNext(Snap(rows, PlaybackState.Playing, rows[1].EntryId)));   // no wrap to a
    }

    [Fact] // [EDGE-shift-select-mini-mode-26]
    public void UpNext_EmptyQueue_Null()
    {
        var none = Array.Empty<QueueRow>();
        Assert.Null(QueueViewModel.UpNext(Snap(none, PlaybackState.Idle)));
        Assert.Null(QueueViewModel.UpNext(Snap(none, PlaybackState.Playing, Guid.NewGuid())));
        Assert.Null(QueueViewModel.UpNext(Snap(none, PlaybackState.Interrupted, Guid.NewGuid())));
    }

    [Fact] // [EDGE-shift-select-mini-mode-27]
    public void UpNext_Idle_NextAfterLastPlayed_HiddenAtEnd()
    {
        var rows = new[] { R("a"), R("b"), R("c"), R("d", EntryStatus.Stale) };
        Assert.Equal(rows[0], QueueViewModel.UpNext(Snap(rows, PlaybackState.Idle)));                                // nothing played yet
        Assert.Equal(rows[2], QueueViewModel.UpNext(Snap(rows, PlaybackState.Idle, last: rows[1].EntryId)));         // mid-queue
        Assert.Null(QueueViewModel.UpNext(Snap(rows, PlaybackState.Idle, last: rows[2].EntryId)));                   // end of the set
        Assert.Equal(rows[0], QueueViewModel.UpNext(Snap(rows, PlaybackState.Idle, last: Guid.NewGuid())));          // last played removed
        Assert.Null(QueueViewModel.UpNext(Snap(new[] { R("x", EntryStatus.Stale) }, PlaybackState.Idle)));           // nothing playable
        Assert.Equal(rows[2], QueueViewModel.UpNext(Snap(rows, PlaybackState.Switching, rows[1].EntryId, rows[0].EntryId, stopping: true)));
        Assert.Null(QueueViewModel.UpNext(Snap(rows, PlaybackState.Switching, rows[2].EntryId, rows[1].EntryId, stopping: true)));
    }

    [Fact] // [EDGE-shift-select-mini-mode-28]
    public void UpNext_IgnoresPlayedFlag()
    {
        var rows = new[] { R("a", played: true), R("b"), R("c", played: true) };
        Assert.Equal(rows[2], QueueViewModel.UpNext(Snap(rows, PlaybackState.Playing, rows[1].EntryId)));
    }

    [Fact] // [EDGE-shift-select-mini-mode-29]
    public void UpNext_Interrupted_AfterCurrent_NotTheInterruptedSong()
    {
        var rows = new[] { R("a"), R("b"), R("c") };
        Assert.Equal(rows[2], QueueViewModel.UpNext(Snap(rows, PlaybackState.Interrupted, rows[1].EntryId)));
        Assert.Null(QueueViewModel.UpNext(Snap(rows, PlaybackState.Interrupted, rows[2].EntryId)));
    }

    [Fact] // [EDGE-shift-select-mini-mode-30]
    public void UpNext_Duplicates_ByEntryId()
    {
        var x1 = R("x");
        var y = R("y");
        var x2 = x1 with { EntryId = Guid.NewGuid() };
        var rows = new[] { x1, y, x2 };
        Assert.Equal(x2.EntryId, QueueViewModel.UpNext(Snap(rows, PlaybackState.Playing, y.EntryId))!.EntryId);
        Assert.Null(QueueViewModel.UpNext(Snap(rows, PlaybackState.Playing, x2.EntryId)));
    }

    [Fact] // [AC-shift-select-mini-mode-10]
    public void UpNext_AgreesWithEngine()
    {
        using var r = new ControllerRig();
        r.Start();
        Guid Id(int i) => r.Snap.Queue[i].EntryId;
        r.Add("a (00:01:00)", "b (00:01:00)", "c (00:01:00)");
        r.Update();
        Assert.Equal(Id(0), QueueViewModel.UpNext(r.Snap)!.EntryId);   // nothing played: what Play starts
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal(Id(0), r.Snap.Playback.CurrentEntryId);
        foreach (int next in new[] { 1, 2 })
        {
            var predicted = QueueViewModel.UpNext(r.Snap)!.EntryId;
            r.Controller.Post(new Cmd.Next());
            r.Wait(3);
            Assert.Equal(Id(next), predicted);
            Assert.Equal(predicted, r.Snap.Playback.CurrentEntryId);
        }
        Assert.Null(QueueViewModel.UpNext(r.Snap));                    // the last song: Next stops
        r.Controller.Post(new Cmd.Next());
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);

        // The documented difference: at the end of the set the line hides, though Play wraps to the top.
        Assert.Null(QueueViewModel.UpNext(r.Snap));
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal(Id(0), r.Snap.Playback.CurrentEntryId);

        // Stopped mid-queue: what Play starts.
        r.Controller.Post(new Cmd.Stop());
        r.Wait(3);
        Assert.Equal(PlaybackState.Idle, r.Snap.Playback.State);
        var afterStop = QueueViewModel.UpNext(r.Snap)!.EntryId;
        r.Controller.Post(new Cmd.Play());
        r.Wait(3);
        Assert.Equal(Id(1), afterStop);
        Assert.Equal(afterStop, r.Snap.Playback.CurrentEntryId);
    }

    [Fact] // [AC-shift-select-mini-mode-10][EDGE-shift-select-mini-mode-32]
    public void UpNextText_FormatsPrimary_CachedPerQueueAndPosition()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var rows = new[] { R("a"), R("Bee - Ann", primary: "Bee"), R("c", primary: "") };
        var s = Snap(rows, PlaybackState.Playing, rows[0].EntryId);
        string? text = vm.UpNextText(s);
        Assert.Equal(string.Format(Strings.Main.UpNextFmt, "Bee"), text);
        Assert.Same(text, vm.UpNextText(s));                                                       // cached
        Assert.Equal("Up next: c", vm.UpNextText(s with { Playback = s.Playback with { CurrentEntryId = rows[1].EntryId } }));   // Name when Primary is empty
        Assert.Equal("Up next: a", vm.UpNextText(s with { Queue = new[] { rows[1], rows[0] }, Playback = s.Playback with { CurrentEntryId = rows[1].EntryId } }));
        Assert.Null(vm.UpNextText(s with { Playback = s.Playback with { CurrentEntryId = rows[2].EntryId } }));
    }
}

/// <summary>The "Up next" label follows a language switch.</summary>
[Collection("Localization switch")]
public class UpNextLanguageTests
{
    [Fact] // [AC-shift-select-mini-mode-10][EDGE-shift-select-mini-mode-36]
    public void UpNextText_SwitchesWithLanguage()
    {
        var vm = new QueueViewModel(_ => { }, _ => { });
        var a = new QueueRow(Guid.NewGuid(), new SongKey("M", "P", "a"), "a", "", "a", null, null, EntryStatus.Ok, null, false, false);
        var b = a with { EntryId = Guid.NewGuid(), Primary = "b", Name = "b" };
        var s = ControllerSnapshot.Initial with { Queue = new[] { a, b }, Playback = PlaybackSnapshot.Initial with { State = PlaybackState.Playing, CurrentEntryId = a.EntryId } };
        Assert.Equal("Up next: b", vm.UpNextText(s));
        try
        {
            PicklesLanguage.Use("de");
            Assert.Equal(string.Format(LocalizationTests.Load("de")["Main.UpNext.Fmt"].Message, "b"), vm.UpNextText(s));
        }
        finally { PicklesLanguage.Use("en"); }
        Assert.Equal("Up next: b", vm.UpNextText(s));
    }
}
