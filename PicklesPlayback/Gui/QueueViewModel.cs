using PicklesPlayback.Library;
using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

internal enum CenterAction { Play, Stop }

/// <summary>Queue panel state: transport, rows, saved queues. Posts commands only.</summary>
internal sealed class QueueViewModel(Action<EditCommand> postEdit, Action<PlaybackCommand> postPlayback)
{
    public string SaveName { get; set; } = "";
    public string? SelectedSaved { get; set; }

    /// <summary>A name waiting for the user to confirm overwriting it.</summary>
    public string? PendingOverwrite { get; private set; }

    public static bool TransportEnabled(ControllerSnapshot s) => s.TransportEnabled;

    /// <summary>The big centre button: Stop while a song is on (always allowed), otherwise Play.</summary>
    public static (CenterAction Action, bool Enabled) Center(ControllerSnapshot s) =>
        IsActive(s) && !s.Playback.Stopping ? (CenterAction.Stop, true) : (CenterAction.Play, s.TransportEnabled);

    /// <summary>A Stop button of its own: nothing plays, yet a song was left on (the window was closed, or a loading screen),
    /// or Penumbra refused to take a dance off.</summary>
    public static bool ShowStop(ControllerSnapshot s) =>
        (s.Playback.SongLeftOn || s.Playback.DanceLeftOn) && !s.Playback.Stopping && Center(s).Action != CenterAction.Stop;

    public void PressCenter(ControllerSnapshot s)
    {
        var (action, enabled) = Center(s);
        if (!enabled) return;
        if (action == CenterAction.Stop) Stop();
        else Play(s);
    }

    public static bool CanLoad(ControllerSnapshot s) => s.Playback.State is not (PlaybackState.Switching or PlaybackState.Playing);

    public static bool CanRemove(QueueRow row) => !row.IsCurrent;

    public static bool IsActive(ControllerSnapshot s) => s.Playback.State is PlaybackState.Switching or PlaybackState.Playing;

    public void Play(ControllerSnapshot s, Guid? entry = null) { if (s.TransportEnabled) postPlayback(new PlaybackCommand.Play(entry)); }
    public void Next(ControllerSnapshot s) { if (s.TransportEnabled) postPlayback(new PlaybackCommand.Next()); }
    public void Previous(ControllerSnapshot s) { if (s.TransportEnabled) postPlayback(new PlaybackCommand.Previous()); }
    public void Stop() => postPlayback(new PlaybackCommand.Stop());
    /// <summary>The progress bar: jump in the entry the drag began on (the engine drops it if that isn't playing any more).</summary>
    public void Seek(ControllerSnapshot s, Guid entryId, TimeSpan position) { if (s.TransportEnabled) postPlayback(new PlaybackCommand.Seek(entryId, position)); }

    public void Move(Guid id, int delta) => postEdit(new EditCommand.MoveEntry(id, delta));

    public void Sort(SongSort by, bool descending) => postEdit(new EditCommand.SortQueue(by, descending));

    private (SongSort By, bool Descending)? headerSort;

    /// <summary>
    /// The table says its sort changed. Dear ImGui says so again, for the same header, when the window comes back after about
    /// a minute away: that isn't a click, and sorting again would undo what was moved by hand since.
    /// </summary>
    public void HeaderSort(SongSort by, bool descending)
    {
        if (headerSort == (by, descending)) return;
        headerSort = (by, descending);
        Sort(by, descending);
    }

    /// <summary>The third click on a header: no sort shown, and the queue stays as it is.</summary>
    public void HeaderSortCleared() => headerSort = null;

    /// <summary>Sets (1..10) or clears the DJ's energy for a queued song.</summary>
    public void SetEnergy(QueueRow row, int? energy) => postEdit(new EditCommand.SetEnergyOverride(new[] { row.Key }, energy));

    private (IReadOnlyList<QueueRow>? Rows, IReadOnlyList<int?> Energies, int Current) energiesFor = (null, Array.Empty<int?>(), -1);

    /// <summary>Each queued song's energy in queue order, and the playing song's index (-1 when idle). Cached per row list.</summary>
    public (IReadOnlyList<int?> Energies, int Current) Energies(ControllerSnapshot s)
    {
        if (!ReferenceEquals(energiesFor.Rows, s.Queue))
            energiesFor = (s.Queue, s.Queue.Select(r => r.Energy).ToList(), s.Queue.ToList().FindIndex(r => r.IsCurrent));
        return (energiesFor.Energies, energiesFor.Current);
    }

    private (IReadOnlyList<int?>? Energies, int Current, float Width, float Height, EnergyShapeLayout Layout) layoutFor =
        (null, -1, 0, 0, EnergyShapeLayout.Hidden);

    /// <summary>The energy line's layout relative to (0,0), rebuilt only when the queue, the playing song or the size changes.</summary>
    public EnergyShapeLayout EnergyLayout(ControllerSnapshot s, float width, float height)
    {
        var (energies, current) = Energies(s);
        if (!ReferenceEquals(layoutFor.Energies, energies) || layoutFor.Current != current || layoutFor.Width != width || layoutFor.Height != height)
            layoutFor = (energies, current, width, height, EnergyShape.Layout(energies, current, System.Numerics.Vector2.Zero, width, height));
        return layoutFor.Layout;
    }

    // right-click menu: the target is kept here and looked up again in each frame's snapshot
    private bool menuRequested;
    public Guid? MenuEntry { get; private set; }
    public bool OpenMenu(Guid entryId) { if (Dragging != null) return false; MenuEntry = entryId; menuRequested = true; return true; }

    /// <summary>Opens the menu; true when the caller should also run Filter compatible for the row.</summary>
    public bool RightClick(QueueRow row, bool autoFilterCompatible) => OpenMenu(row.EntryId) && autoFilterCompatible;

    public static string RowHint(bool autoFilterCompatible) => autoFilterCompatible ? Strings.Queue.HintOn : Strings.Queue.HintOff;

    /// <summary>Whether Queue next's songs become the end of the queue: it inserts after the playing (else last played) song, or at the top.</summary>
    public static bool NextLandsAtEnd(ControllerSnapshot s) =>
        s.Queue.Count == 0 || (s.Playback.CurrentEntryId ?? s.Playback.LastPlayedEntryId) is { } a && s.Queue[^1].EntryId == a;
    public bool TakeMenuRequest() { bool r = menuRequested; menuRequested = false; return r; }
    public void CloseMenu() { MenuEntry = null; menuRequested = false; }
    public static QueueRow? MenuRow(ControllerSnapshot s, Guid? entryId) =>
        entryId is { } id ? s.Queue.FirstOrDefault(r => r.EntryId == id) : null;
    public static string? RemoveBlockedReason(QueueRow row) => CanRemove(row) ? null : Messages.PlayingCantBeRemoved;

    // ---- selection (only while the Dances & VFX panel is open)

    private readonly HashSet<Guid> selection = new();
    private Guid? anchor;

    /// <summary>The queue rows picked for the Dances &amp; VFX panel. Empty: the panel edits the next song to play.</summary>
    public IReadOnlySet<Guid> Selection => selection;

    /// <summary>A click on a queue row while the panel is open: select it alone, Ctrl toggles it, Shift selects the range from the last click.</summary>
    public void Click(IReadOnlyList<QueueRow> rows, Guid id, bool ctrl, bool shift)
    {
        int at = IndexOf(rows, id);
        if (at < 0) return;
        if (shift && anchor is { } a && IndexOf(rows, a) is var from && from >= 0)
        {
            if (!ctrl) selection.Clear();
            for (int i = Math.Min(from, at); i <= Math.Max(from, at); i++) selection.Add(rows[i].EntryId);
            return;   // the anchor stays, so the range can be changed
        }
        if (ctrl) { if (!selection.Remove(id)) selection.Add(id); }
        else { selection.Clear(); selection.Add(id); }
        anchor = id;
    }

    public void SelectOnly(Guid id)
    {
        selection.Clear();
        selection.Add(id);
        anchor = id;
    }

    public void ClearSelection()
    {
        selection.Clear();
        anchor = null;
    }

    /// <summary>Drops entries that left the queue (removed, or the queue replaced).</summary>
    public void Prune(IReadOnlyList<QueueRow> rows)
    {
        if (selection.Count == 0 && anchor == null) return;
        var ids = rows.Select(r => r.EntryId).ToHashSet();
        selection.RemoveWhere(id => !ids.Contains(id));
        if (anchor is { } a && !ids.Contains(a)) anchor = null;
    }

    /// <summary>The rows a menu action acts on: every selected row when the clicked one is selected, else the clicked one.</summary>
    public IReadOnlyList<Guid> ActOn(IReadOnlyList<QueueRow> rows, Guid clicked) =>
        selection.Contains(clicked) ? rows.Where(r => selection.Contains(r.EntryId)).Select(r => r.EntryId).ToList() : new[] { clicked };

    /// <summary>Lines under each song for its dance &amp; VFX changes (on), or small icons after the name (off). Session only.</summary>
    public bool ShowChanges { get; set; } = true;

    // ---- song blocks: a song row plus its cue lines, one target for drops

    /// <summary>This frame's blocks (filled while drawing) and last frame's (read before the rows draw).</summary>
    public List<(Guid EntryId, float Min, float Max)> Blocks { get; private set; } = new();
    public List<(Guid EntryId, float Min, float Max)> LastBlocks { get; private set; } = new();

    public void BeginBlocks()
    {
        (LastBlocks, Blocks) = (Blocks, LastBlocks);
        Blocks.Clear();
    }

    /// <summary>The block under the pointer, or null between or outside them.</summary>
    public static Guid? BlockAt(IReadOnlyList<(Guid EntryId, float Min, float Max)> blocks, float y)
    {
        foreach (var b in blocks)
            if (y >= b.Min && y <= b.Max) return b.EntryId;
        return null;
    }

    // ---- library songs dropped into the queue

    /// <summary>Queue row spans this frame, filled only while a library drag is on.</summary>
    public List<(float Min, float Max)> RowSpans { get; } = new();

    /// <summary>The insert position 0..Count: rows whose middle is above the pointer (clamped to the body top).</summary>
    public static int InsertSlot(float pointerY, float bodyTop, IReadOnlyList<float> rowMids)
    {
        float y = Math.Max(pointerY, bodyTop);
        int n = 0;
        foreach (float m in rowMids) if (m < y) n++;
        return n;
    }

    public static float DropLineY(int slot, IReadOnlyList<(float Min, float Max)> rows, float bodyTop) =>
        rows.Count == 0 ? bodyTop + 2 : slot < rows.Count ? rows[slot].Min - 1 : rows[^1].Max + 1;

    /// <summary>Scroll step near the queue's edges during a drag; at least 1 px, since ImGui floors scroll.</summary>
    public static float AutoScrollDelta(float pointerY, float bodyTop, float bottom, float edge, float dt)
    {
        float step = Math.Max(1f, edge * 15f * dt);
        return pointerY < bodyTop + edge ? -step : pointerY > bottom - edge ? step : 0f;
    }

    public static string RowInfo(QueueRow row) => (RowReason(row) is { } why ? why + "\n" : "") + $"{row.Name}\n{row.Key.GroupName}";

    /// <summary>The entry being dragged, and the row it would land on.</summary>
    public Guid? Dragging { get; private set; }
    public int? DropIndex { get; private set; }

    public void BeginDrag(Guid id) { if (Dragging == null) { Dragging = id; DropIndex = null; } }
    public void HoverDrop(int index) { if (Dragging != null) DropIndex = index; }

    /// <summary>Where the drop line goes on row <paramref name="index"/>: below when moving down, above when moving up; null on itself.</summary>
    public static bool? DropBelow(ControllerSnapshot s, Guid dragging, int index)
    {
        int from = s.Queue.ToList().FindIndex(r => r.EntryId == dragging);
        return from < 0 || from == index ? null : index > from;
    }

    /// <summary>Mouse released: one move, straight to the target row.</summary>
    public void EndDrag(ControllerSnapshot s)
    {
        if (Dragging is { } id && DropIndex is { } to)
        {
            int from = s.Queue.ToList().FindIndex(r => r.EntryId == id);
            if (from >= 0 && from != to) postEdit(new EditCommand.MoveEntryTo(id, to));
        }
        CancelDrag();
    }

    public void CancelDrag() => (Dragging, DropIndex) = (null, null);
    public void Remove(QueueRow row) { if (CanRemove(row)) postEdit(new EditCommand.RemoveEntry(row.EntryId)); }
    public void Clear() => postEdit(new EditCommand.ClearQueue());

    public static readonly TimeSpan ClearConfirmWindow = TimeSpan.FromSeconds(4);
    private TimeSpan? clearArmedAt;

    /// <summary>True while the Clear button is waiting for its confirming second click.</summary>
    public bool ClearArmed(TimeSpan now) => clearArmedAt is { } at && now - at < ClearConfirmWindow;

    /// <summary>First click arms; a second click within the window clears.</summary>
    public void ClearClicked(TimeSpan now)
    {
        if (ClearArmed(now)) { clearArmedAt = null; Clear(); }
        else { clearArmedAt = now; mixArmedAt = null; }
    }

    private TimeSpan? mixArmedAt;

    /// <summary>
    /// Auto mix needs at least 2 playable songs still to play that have a key, BPM or energy. Stopped with none left to play,
    /// it mixes the whole queue, so every playable song counts.
    /// </summary>
    public static bool CanAutoMix(ControllerSnapshot s)
    {
        bool again = s.Playback.State == PlaybackState.Idle && !s.Queue.Any(r => !r.IsPlayed && r.Status == EntryStatus.Ok);
        int n = 0;
        foreach (var r in s.Queue)
            if (!r.IsCurrent && (again || !r.IsPlayed) && r.Status == EntryStatus.Ok && (r.Code != null || r.Bpm != null || r.Energy != null) && ++n >= 2)
                return true;
        return false;
    }

    /// <summary>True while the Auto mix button is waiting for its confirming second click.</summary>
    public bool AutoMixArmed(TimeSpan now) => mixArmedAt is { } at && now - at < ClearConfirmWindow;

    /// <summary>First click arms (and disarms Clear); a second click within the window mixes. Ignored while it can't mix.</summary>
    public void AutoMixClicked(ControllerSnapshot s, TimeSpan now)
    {
        if (!CanAutoMix(s)) { mixArmedAt = null; return; }
        if (AutoMixArmed(now)) { mixArmedAt = null; postEdit(new EditCommand.AutoMixQueue()); }
        else { mixArmedAt = now; clearArmedAt = null; }
    }

    /// <summary>Picks the energy shape. It never mixes, and it disarms Auto mix: the armed click was meant for the old shape.</summary>
    public void PickMixShape(ControllerSnapshot s, MixShape shape)
    {
        mixArmedAt = null;
        if (shape != s.AutoMixShape) postEdit(new EditCommand.SetAutoMixShape(shape));
    }

    public static string ShapeName(MixShape shape) => shape switch
    {
        MixShape.ExplosiveStart => Strings.Main.ShapeExplosive,
        MixShape.BigFinish => Strings.Main.ShapeBigFinish,
        MixShape.Waves => Strings.Main.ShapeWaves,
        _ => Strings.Main.ShapeMountain,
    };

    public static string AutoMixTooltip(ControllerSnapshot s) =>
        CanAutoMix(s) ? Strings.Main.AutoMixTip + "\n\n" + string.Format(Strings.Main.MixShapeFmt, ShapeName(s.AutoMixShape)) : Strings.Main.AutoMixNeedsSongs;

    /// <summary>Saves under <see cref="SaveName"/>; an existing name waits for <see cref="ConfirmOverwrite"/>.</summary>
    public void Save(ControllerSnapshot s)
    {
        string name = SaveName.Trim();
        if (name.Length == 0) return;
        if (s.SavedQueueNames.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
        {
            PendingOverwrite = name;
            return;
        }
        postEdit(new EditCommand.SaveQueueAs(name, false));
        SelectedSaved = name;
    }

    public void ConfirmOverwrite()
    {
        if (PendingOverwrite is not { } name) return;
        postEdit(new EditCommand.SaveQueueAs(name, true));
        SelectedSaved = name;
        PendingOverwrite = null;
    }

    public void CancelOverwrite() => PendingOverwrite = null;

    public void Load(ControllerSnapshot s) { if (SelectedSaved != null && CanLoad(s)) postEdit(new EditCommand.LoadQueue(SelectedSaved)); }
    public void Append() { if (SelectedSaved != null) postEdit(new EditCommand.AppendQueue(SelectedSaved)); }
    public void Delete()
    {
        if (SelectedSaved == null) return;
        postEdit(new EditCommand.DeleteSavedQueue(SelectedSaved));
        SelectedSaved = null;
    }

    /// <summary>The latest edit or playback message, with any file paths cut down to their last part.</summary>
    public static string? MessageText(ControllerSnapshot s)
    {
        string? m = s.EditMessage ?? s.Playback.Message;
        return m == null ? null : LogText.StripPaths(m);
    }

    public static string? RowReason(QueueRow row) => row.Reason == null ? null : LogText.StripPaths(row.Reason);

    public static string Remaining(ControllerSnapshot s) =>
        Format.Left(!s.LibraryLoaded && s.Queue.Count > 0 ? null : s.RemainingKnown, more: s.LibraryLoaded && s.RemainingUnknown > 0);

    private (IReadOnlyList<QueueRow>? Rows, bool Loaded, int Generation, float Delay, TimeSpan? Known, int Unknown, string Text, string? Tip) totalFor = (null, false, -1, 0f, null, 0, "", null);

    /// <summary>The header's total text and its tooltip, formatted once per row list and delay.</summary>
    public (string Text, string? Tip) TotalLabel(ControllerSnapshot s)
    {
        Total(s);
        return (totalFor.Text, totalFor.Tip);
    }

    /// <summary>
    /// The length of the songs that can play (played ones too) with the autoplay delays between them; unknown until the
    /// library is read. Cached per row list and delay.
    /// </summary>
    public (TimeSpan? Known, int Unknown) Total(ControllerSnapshot s)
    {
        if (ReferenceEquals(totalFor.Rows, s.Queue) && totalFor.Loaded == s.LibraryLoaded && totalFor.Generation == Strings.Generation
            && totalFor.Delay == s.DelaySeconds)
            return (totalFor.Known, totalFor.Unknown);
        TimeSpan? known = TimeSpan.Zero;
        int unknown = 0, songs = 0;
        if (!s.LibraryLoaded && s.Queue.Count > 0) known = null;
        else
        {
            foreach (var r in s.Queue)
            {
                if (r.Status != EntryStatus.Ok) continue;
                songs++;
                if (r.Length is { } l) known += l;
                else unknown++;
            }
            known += QueueModel.DelayTime(songs, s.DelaySeconds);
        }
        totalFor = (s.Queue, s.LibraryLoaded, Strings.Generation, s.DelaySeconds, known, unknown, Format.Total(known, unknown), Format.TotalTooltip(unknown));
        return (known, unknown);
    }

    /// <summary>
    /// The song the transport starts next, as the engine picks it: while a song is on (or interrupted), the first playable
    /// row after it; while stopped, the first playable row after the last one played, or the first in the queue when
    /// nothing has played or that row is gone. Null at the end of the set (nothing playable after the last one), even
    /// though Play would wrap to the top: the queue header shows nothing left there too.
    /// </summary>
    public static QueueRow? UpNext(ControllerSnapshot s)
    {
        var pb = s.Playback;
        bool idle = pb.State == PlaybackState.Idle || (pb.State == PlaybackState.Switching && pb.Stopping);
        Guid? after = idle ? (pb.Stopping ? pb.CurrentEntryId ?? pb.LastPlayedEntryId : pb.LastPlayedEntryId) : pb.CurrentEntryId;
        int at = after is { } id ? IndexOf(s.Queue, id) : -1;
        if (!idle && at < 0) return null;   // the playing entry was removed: Next has no position to move from
        for (int i = at + 1; i < s.Queue.Count; i++)
            if (s.Queue[i].Status == EntryStatus.Ok) return s.Queue[i];
        return null;
    }

    private static int IndexOf(IReadOnlyList<QueueRow> rows, Guid id)
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].EntryId == id) return i;
        return -1;
    }

    private (IReadOnlyList<QueueRow>? Rows, (PlaybackState, bool, Guid?, Guid?, int, int) At, string? Text) upNextFor;

    /// <summary>
    /// "Up next: song" for the full window and the mini player, plus "· dance changes to …" when its cue picks another
    /// dance; null at the end of the set. Formatted once per row list, playback position, cue view and language.
    /// </summary>
    public string? UpNextText(ControllerSnapshot s)
    {
        var pb = s.Playback;
        var at = (pb.State, pb.Stopping, pb.CurrentEntryId, pb.LastPlayedEntryId, Strings.Generation, s.Cue?.Version ?? -1);
        if (ReferenceEquals(upNextFor.Rows, s.Queue) && upNextFor.At == at) return upNextFor.Text;
        string? text = null;
        if (UpNext(s) is { } row)
        {
            text = string.Format(Strings.Main.UpNextFmt, row.Primary.Length > 0 ? row.Primary : row.Shown);
            if (s.Cue is { } cv && CueText.DanceChangeTo(row.Cue, cv.Catalog, cv.Live) is { } dance) text = string.Format(Strings.Cue.UpNextDanceFmt, text, dance);
        }
        upNextFor = (s.Queue, at, text);
        return text;
    }
}
