using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

internal enum CueTab { Dance, Vfx }

internal enum VfxChip { All, Changed, On }

/// <summary>A dance or VFX value held by the pointer, on its way to a queue song.</summary>
internal sealed record CueDrag(CueChange Change, CueLineKind Kind, string Label);

/// <summary>A song the panel edits: its queue row, position, cue, and what earlier songs leave on (the fold through the one before).</summary>
internal sealed record CueTarget(QueueRow Row, int Index, Cue Cue, CueFoldResult Before);

internal sealed record DanceOptionRow(string Name, string? Creator, string Short, bool Selected);

/// <summary>A dance group's folder: its heading, its options (filtered by the search), and how the targets set it.</summary>
internal sealed record DanceGroupRow(CueGroup Group, string Heading, IReadOnlyList<DanceOptionRow> Options, bool Set, bool Mixed, string? Warn);

/// <summary>A VFX group's row: what the combo shows, its tag, whether it's on at the target, and a warning.</summary>
internal sealed record VfxRow(CueGroup Group, string ModName, string Shown, IReadOnlyList<string> Value, bool SetHere, bool Mixed, int? From, bool On, string? Warn);

/// <summary>
/// The Dances &amp; VFX panel: open state and its slide, the songs it edits (the queue selection, else the next song),
/// the rows of both tabs from the carry-forward fold, the edits (posted as commands), the session clipboard and the
/// drag of a value onto a queue song. No ImGui here.
/// </summary>
internal sealed class CuePanelViewModel(Action<EditCommand> postEdit, QueueViewModel queue)
{
    public static readonly TimeSpan Slide = TimeSpan.FromMilliseconds(150);

    /// <summary>Apply now's tip: it may run the dance emote again instead of redrawing while that setting can apply.</summary>
    public static string ApplyNowTip(ControllerSnapshot s) =>
        s.SongSwapEnabled && s.CueSwapEnabled ? Strings.Cue.ApplyNowTipMaybeNoRedraw : Strings.Cue.ApplyNowTip;

    public bool Open { get; private set; }

    /// <summary>The slide's linear progress, 0 (bar only) to 1 (covers the library column).</summary>
    public float Progress { get; private set; }

    /// <summary>Ease-out: fast at first, settling at the top.</summary>
    public float Eased => 1 - MathF.Pow(1 - Progress, 3);

    /// <summary>Fully open: the library isn't drawn under it.</summary>
    public bool FullyOpen => Open && Progress >= 1;

    public CueTab Tab { get; set; } = CueTab.Dance;
    public string Search { get; set; } = "";
    public VfxChip Chip { get; set; } = VfxChip.All;

    /// <summary>The session clipboard (Copy, Copy cue).</summary>
    public Cue? Clipboard { get; private set; }

    public CueDrag? Dragging { get; private set; }

    public void Expand() => Open = true;

    /// <summary>Closes the panel; the queue selection goes with it.</summary>
    public void Collapse()
    {
        Open = false;
        queue.ClearSelection();
        CancelDrag();
    }

    public void Toggle() { if (Open) Collapse(); else Expand(); }

    /// <summary>Opens the panel on one song and tab (a cue line's click, the menu's Edit item).</summary>
    public void OpenOn(Guid entryId, CueTab tab)
    {
        queue.SelectOnly(entryId);
        Tab = tab;
        tabRequest = tab;
        Expand();
    }

    private CueTab? tabRequest;

    /// <summary>The tab to bring to the front this frame (after <see cref="OpenOn"/>), once.</summary>
    public CueTab? TakeTabRequest()
    {
        var t = tabRequest;
        tabRequest = null;
        return t;
    }

    /// <summary>Moves the slide on by a frame's time.</summary>
    public void Advance(double seconds)
    {
        float step = (float)(seconds / Slide.TotalSeconds);
        Progress = Math.Clamp(Progress + (Open ? step : -step), 0f, 1f);
    }

    /// <summary>The panel's height: the bar, growing to the whole column as it opens.</summary>
    public float Height(float bar, float full) => bar + Math.Max(0, full - bar) * Eased;

    /// <summary>Esc closes the panel, not the window: only in the full window, focused, with no item active and no popup open.</summary>
    public static bool EscCollapses(bool open, bool mini, bool escPressed, bool windowFocused, bool itemActive, bool popupOpen) =>
        open && !mini && escPressed && windowFocused && !itemActive && !popupOpen;

    // ------------------------------------------------------------------ targets

    private (IReadOnlyList<QueueRow>? Rows, int Version, string Ids, IReadOnlyList<CueTarget> Targets) targetsFor = (null, -1, "", Array.Empty<CueTarget>());

    /// <summary>
    /// The songs edited: the selected rows in queue order, else the next song to play, else none. Each with the fold
    /// through the song before it. Cached per row list, cue view and selection.
    /// </summary>
    public IReadOnlyList<CueTarget> Targets(ControllerSnapshot s)
    {
        queue.Prune(s.Queue);
        var view = s.Cue ?? CueView.Empty;
        var picked = s.Queue.Where(r => queue.Selection.Contains(r.EntryId)).ToList();
        if (picked.Count == 0 && QueueViewModel.UpNext(s) is { } next) picked.Add(next);
        string ids = string.Join(",", picked.Select(r => r.EntryId));
        if (ReferenceEquals(targetsFor.Rows, s.Queue) && targetsFor.Version == view.Version && targetsFor.Ids == ids) return targetsFor.Targets;
        var cues = Cues(s);
        var targets = new List<CueTarget>();
        foreach (var r in picked)
        {
            int i = IndexOf(s.Queue, r.EntryId);
            targets.Add(new CueTarget(r, i, cues[i], CueFolding.Fold(cues, i - 1, view.Catalog, view.Initial, view.Touched)));
        }
        targetsFor = (s.Queue, view.Version, ids, targets);
        return targets;
    }

    private static IReadOnlyList<Cue> Cues(ControllerSnapshot s) => s.Queue.Select(r => r.Cue ?? Cue.Empty).ToList();

    private static int IndexOf(IReadOnlyList<QueueRow> rows, Guid id)
    {
        for (int i = 0; i < rows.Count; i++) if (rows[i].EntryId == id) return i;
        return -1;
    }

    private static IReadOnlyList<Guid> Ids(IReadOnlyList<CueTarget> t) => t.Select(x => x.Row.EntryId).ToList();

    /// <summary>The ‹ › arrows: the song before or after the one edited (the first song when none is).</summary>
    public void Step(ControllerSnapshot s, int delta)
    {
        if (s.Queue.Count == 0) return;
        var t = Targets(s);
        int at = t.Count > 0 ? (delta < 0 ? t[0].Index : t[^1].Index) + delta : 0;
        queue.SelectOnly(s.Queue[Math.Clamp(at, 0, s.Queue.Count - 1)].EntryId);
    }

    // ------------------------------------------------------------------ text

    public string Header(ControllerSnapshot s)
    {
        var t = Targets(s);
        return t.Count switch
        {
            0 => Strings.Cue.HeaderNone,
            1 => string.Format(Strings.Cue.HeaderFmt, t[0].Index + 1, LibraryViewModel.Safe(Name(t[0].Row))),
            _ => string.Format(Strings.Cue.HeaderSeveralFmt, t.Count),
        };
    }

    private static string Name(QueueRow r) => r.Primary.Length > 0 ? r.Primary : r.Shown;

    /// <summary>The collapsed bar's summary: "for #N Name · dance: X · K VFX changes", or "· no changes (…)".</summary>
    public string BarText(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (t.Count == 0) return Strings.Cue.BarNoTarget;
        if (t.Count > 1) return string.Format(Strings.Cue.BarSeveralFmt, t.Count);
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var parts = new List<string> { string.Format(Strings.Cue.BarForFmt, t[0].Index + 1, LibraryViewModel.Safe(Name(t[0].Row))) };
        var dance = t[0].Cue.Changes.Where(c => IsDance(c, catalog)).ToList();
        int vfx = t[0].Cue.Changes.Count - dance.Count;
        if (dance.Count == 0 && vfx == 0) parts.Add(Strings.Cue.BarNoChanges);
        if (dance.Count > 0) parts.Add(string.Format(Strings.Cue.BarDanceFmt, string.Join(" · ", dance.Select(c => CueText.Value(c.Options)))));
        if (vfx > 0) parts.Add(string.Format(Strings.Cue.BarVfxFmt, vfx));
        return string.Join(" · ", parts);
    }

    private static bool IsDance(CueChange c, CueModCatalog catalog) => catalog.Find(c.Mod, c.Group)?.Role == CueRole.Dance;

    /// <summary>The Dance tab's label: the targets' dance, "No change", or "Mixed".</summary>
    public string DanceTabText(ControllerSnapshot s)
    {
        var t = Targets(s);
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var values = t.Select(x => string.Join(" · ", x.Cue.Changes.Where(c => IsDance(c, catalog)).Select(c => CueText.Value(c.Options)))).Distinct().ToList();
        string v = values.Count > 1 ? Strings.Cue.Mixed : values.Count == 0 || values[0].Length == 0 ? Strings.Cue.NoChange : values[0];
        return string.Format(Strings.Cue.DanceTabFmt, v);
    }

    /// <summary>The VFX tab's label: how many VFX groups the targets change.</summary>
    public string VfxTabText(ControllerSnapshot s)
    {
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        int n = Targets(s).SelectMany(x => x.Cue.Changes).Where(c => !IsDance(c, catalog)).Select(c => c.Key).Distinct().Count();
        return string.Format(Strings.Cue.VfxTabFmt, n);
    }

    /// <summary>The Dance tab's "No change" row: what earlier songs leave on, for the first target.</summary>
    public string NoChangeText(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (t.Count == 0) return "";
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var before = t[0].Before;
        var on = new List<string>();
        int? setAt = null;
        foreach (var g in catalog.DanceGroups)
        {
            var v = before.Effective(g.Mod, g.Name);
            if (!g.SelectsFiles(v)) continue;
            on.AddRange(v.Where(o => g.Option(o)?.HasFiles == true));
            if (before.SetAtOf(g.Mod, g.Name) is { } at) setAt = Math.Max(setAt ?? -1, at);
        }
        string what = on.Count == 0 ? Strings.Cue.NoneValue : LibraryViewModel.Safe(string.Join(", ", on));
        return setAt is { } k ? string.Format(Strings.Cue.KeepsFmt, what, k + 1) : string.Format(Strings.Cue.KeepsAtPlayFmt, what);
    }

    /// <summary>True when no target changes a dance (the "No change" radio); <paramref name="mixed"/> when some do and some don't.</summary>
    public bool NoDanceChange(ControllerSnapshot s, out bool mixed)
    {
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var t = Targets(s);
        int setting = t.Count(x => x.Cue.Changes.Any(c => IsDance(c, catalog)));
        mixed = setting > 0 && setting < t.Count;
        return setting == 0;
    }

    // ------------------------------------------------------------------ rows

    private (IReadOnlyList<CueTarget>? Targets, int Version, string Search, int Generation, IReadOnlyList<DanceGroupRow> Rows) danceFor;

    /// <summary>Each dance group as a folder, with the options the search matches (name or creator). Cached.</summary>
    public IReadOnlyList<DanceGroupRow> DanceRows(ControllerSnapshot s)
    {
        var view = s.Cue ?? CueView.Empty;
        var t = Targets(s);
        if (ReferenceEquals(danceFor.Targets, t) && danceFor.Version == view.Version && danceFor.Search == Search && danceFor.Generation == Strings.Generation)
            return danceFor.Rows;
        string q = Search.Trim();
        var rows = new List<DanceGroupRow>();
        foreach (var g in view.Catalog.DanceGroups)
        {
            var mod = view.Catalog.Mod(g.Mod)!;
            var values = t.Select(x => x.Cue.Get(g.Mod, g.Name)?.Options).ToList();
            bool set = values.Any(v => v != null);
            // A Multi group's checkboxes show what is on at the song (the inherited value where it sets nothing), as
            // ToggleMulti edits from it; a Single group's radios show only this song's pick, next to No change.
            if (g.Type == GroupType.Multi)
                values = t.Select(x => (IReadOnlyList<string>?)(x.Cue.Get(g.Mod, g.Name)?.Options ?? x.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions)).ToList();
            bool mixed = values.Distinct(OptionsComparer.Instance).Count() > 1;
            var options = new List<DanceOptionRow>();
            foreach (var o in g.Options)
            {
                var (creator, shortName) = CueNames.Split(o.Name);
                if (q.Length > 0 && !o.Name.Contains(q, StringComparison.OrdinalIgnoreCase) && !(creator?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)) continue;
                bool selected = values.Count > 0 && !mixed && values[0] is { } v && v.Contains(o.Name);
                options.Add(new DanceOptionRow(o.Name, creator, shortName, selected));
            }
            if (q.Length > 0 && options.Count == 0) continue;
            var notes = new List<string> { g.Options.Count.ToString() };
            if (g.Type == GroupType.Multi) notes.Add(Strings.Cue.PickAnyNote);
            else if (!g.HasOff) notes.Add(Strings.Cue.NoOffNote);
            notes.Add(Strings.Cue.DragNote);
            string heading = LibraryViewModel.Safe(mod.Name) + " / " + LibraryViewModel.Safe(g.Name) + " · " + string.Join(" · ", notes);
            rows.Add(new DanceGroupRow(g, heading, options, set, mixed, Warn(t, g, view)));
        }
        danceFor = (t, view.Version, Search, Strings.Generation, rows);
        return rows;
    }

    // "its mod is off" (and the other problems) for a group the targets set.
    private static string? Warn(IReadOnlyList<CueTarget> t, CueGroup g, CueView view)
    {
        foreach (var x in t)
            if (x.Cue.Get(g.Mod, g.Name) is { } c && CueFolding.Validate(c, view.Catalog, view.Live) is var p && p != CueProblem.None)
                return CueFolding.Describe(p);
        return null;
    }

    private (IReadOnlyList<CueTarget>? Targets, int Version, int Generation, IReadOnlyList<VfxRow> Rows) vfxFor;

    /// <summary>Every VFX group of the ticked mods, grouped by mod (all of them; the chip filters at draw time). Cached.</summary>
    public IReadOnlyList<VfxRow> VfxRows(ControllerSnapshot s)
    {
        var view = s.Cue ?? CueView.Empty;
        var t = Targets(s);
        if (ReferenceEquals(vfxFor.Targets, t) && vfxFor.Version == view.Version && vfxFor.Generation == Strings.Generation) return vfxFor.Rows;
        var rows = new List<VfxRow>();
        foreach (var g in view.Catalog.VfxGroups)
        {
            var mod = view.Catalog.Mod(g.Mod)!;
            var values = t.Select(x => x.Cue.Get(g.Mod, g.Name)?.Options).ToList();
            bool mixed = values.Distinct(OptionsComparer.Instance).Count() > 1;
            bool setHere = !mixed && values.Count > 0 && values[0] != null;
            var first = t.Count > 0 ? t[0] : null;
            var inherited = first?.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions;
            bool modOn = first != null && first.Before.IsEnabled(g.Mod);
            var value = setHere ? values[0]! : inherited;
            string shown = mixed ? Strings.Cue.Mixed
                : setHere ? CueText.Value(value)
                : string.Format(Strings.Cue.NoChangeInheritedFmt, modOn || !g.SelectsFiles(inherited) ? CueText.Value(inherited) : Strings.Cue.ModOffValue);
            int? from = !setHere && !mixed && first?.Before.SetAtOf(g.Mod, g.Name) is { } k ? k + 1 : null;
            bool on = first != null && (setHere ? g.SelectsFiles(value) && (modOn || !mod.IsSongMod) : modOn && g.SelectsFiles(inherited));
            rows.Add(new VfxRow(g, LibraryViewModel.Safe(mod.Name), shown, value, setHere, mixed, from, on, Warn(t, g, view)));
        }
        vfxFor = (t, view.Version, Strings.Generation, rows);
        return rows;
    }

    public static IEnumerable<VfxRow> Filter(IReadOnlyList<VfxRow> rows, VfxChip chip) => chip switch
    {
        VfxChip.Changed => rows.Where(r => r.SetHere || r.Mixed),
        VfxChip.On => rows.Where(r => r.On),
        _ => rows,
    };

    // ------------------------------------------------------------------ edits

    public bool CanEdit(ControllerSnapshot s) => Targets(s).Count > 0 && !(s.Cue ?? CueView.Empty).Catalog.IsEmpty;

    /// <summary>Sets a group to these options on every target.</summary>
    public void Pick(ControllerSnapshot s, CueGroup g, IReadOnlyList<string> options)
    {
        var t = Targets(s);
        if (t.Count == 0) return;
        postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.Set(new CueChange(g.Mod, g.Name, options.ToList()))));
    }

    /// <summary>A Multi group's checkbox: each target's own value (set or inherited) with this option turned on or off.</summary>
    public void ToggleMulti(ControllerSnapshot s, CueGroup g, string option, bool on)
    {
        var t = Targets(s);
        if (t.Count == 0) return;
        // Per target, from what that song has on, so ticking one box never copies the first song's other boxes.
        foreach (var x in t)
        {
            var now = x.Cue.Get(g.Mod, g.Name)?.Options ?? x.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions;
            var next = g.Options.Select(o => o.Name).Where(n => n == option ? on : now.Contains(n)).ToList();
            postEdit(new EditCommand.EditCue(new[] { x.Row.EntryId }, new CueEdit.Set(new CueChange(g.Mod, g.Name, next))));
        }
    }

    /// <summary>Back to No change for one group on every target.</summary>
    public void ClearGroup(ControllerSnapshot s, CueGroup g)
    {
        var t = Targets(s);
        if (t.Count > 0) postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.Clear(g.Mod, g.Name)));
    }

    /// <summary>The Dance tab's "No change": every dance change off the targets.</summary>
    public void ClearDances(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (t.Count > 0) postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.ClearRole(CueRole.Dance)));
    }

    /// <summary>A queue line's ✕: clears that part of one song's cue.</summary>
    public void ClearLine(Guid entryId, CueLineKind kind, CueModCatalog catalog, Cue cue)
    {
        if (kind == CueLineKind.Dance) postEdit(new EditCommand.EditCue(new[] { entryId }, new CueEdit.ClearRole(CueRole.Dance)));
        else postEdit(new EditCommand.EditCue(new[] { entryId }, new CueEdit.Replace(new Cue(cue.Changes.Where(c => IsDance(c, catalog))))));
    }

    public static bool CanCopy(IReadOnlyList<CueTarget> t) => t.Count == 1;

    public void Copy(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (CanCopy(t)) Clipboard = t[0].Cue;
    }

    /// <summary>The menu's Copy cue: one row's cue.</summary>
    public void CopyRow(QueueRow row) => Clipboard = row.Cue ?? Cue.Empty;

    /// <summary>Replaces the cue of every target with the clipboard's.</summary>
    public void Paste(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (Clipboard is { } c && t.Count > 0) postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.Replace(c)));
    }

    /// <summary>The menu's Paste cue, onto these rows.</summary>
    public void PasteOn(IReadOnlyList<Guid> ids)
    {
        if (Clipboard is { } c && ids.Count > 0) postEdit(new EditCommand.EditCue(ids, new CueEdit.Replace(c)));
    }

    public void ClearSong(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (t.Count > 0) postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.ClearAll()));
    }

    /// <summary>Apply now: one target, the song playing, with Penumbra and the collection OK.</summary>
    public bool CanApplyNow(ControllerSnapshot s)
    {
        var t = Targets(s);
        return t.Count == 1 && t[0].Row.IsCurrent && s.Playback.State == PlaybackState.Playing && s.TransportEnabled;
    }

    public void ApplyNow(ControllerSnapshot s)
    {
        if (CanApplyNow(s)) postEdit(new EditCommand.ApplyCueNow(Targets(s)[0].Row.EntryId));
    }

    // ------------------------------------------------------------------ drag onto a queue song

    public void BeginDrag(CueGroup g, IReadOnlyList<string> options)
    {
        if (Dragging != null) return;
        var kind = g.Role == CueRole.Dance ? CueLineKind.Dance : CueLineKind.Vfx;
        Dragging = new CueDrag(new CueChange(g.Mod, g.Name, options.ToList()), kind, CueText.Value(options));
    }

    public void CancelDrag() => Dragging = null;

    /// <summary>The preview line under the song the drag is over: "Dance: X (replaces Y) · drop to set".</summary>
    public string? Preview(ControllerSnapshot s, Guid entryId)
    {
        if (Dragging is not { } d) return null;
        var view = s.Cue ?? CueView.Empty;
        int i = IndexOf(s.Queue, entryId);
        if (i < 0) return null;
        string word = d.Kind == CueLineKind.Dance ? Strings.Cue.DanceWord : string.Format(Strings.Cue.LineFmt, Strings.Cue.VfxWord, LibraryViewModel.Safe(d.Change.Group));
        var cues = Cues(s);
        var was = cues[i].Get(d.Change.Mod, d.Change.Group)?.Options;
        if (was == null && d.Kind == CueLineKind.Dance)
        {
            // What this song would replace: the dance on before it.
            var before = CueFolding.Fold(cues, i - 1, view.Catalog, view.Initial, view.Touched);
            var on = view.Catalog.DanceGroups.SelectMany(g => g.SelectsFiles(before.Effective(g.Mod, g.Name)) ? before.Effective(g.Mod, g.Name) : Array.Empty<string>()).ToList();
            if (on.Count > 0) was = on;
        }
        else if (was == null) was = CueFolding.Fold(cues, i - 1, view.Catalog, view.Initial, view.Touched).Get(d.Change.Mod, d.Change.Group);
        return was != null && !CueValues.SameOptions(was, d.Change.Options)
            ? string.Format(Strings.Cue.PreviewReplacesFmt, word, d.Label, CueText.Value(was))
            : string.Format(Strings.Cue.PreviewFmt, word, d.Label);
    }

    /// <summary>
    /// Released over a song: sets the value on it, or on every selected song when it's one of them; that song becomes
    /// the selection otherwise. Never adds a queue entry.
    /// </summary>
    public void Drop(ControllerSnapshot s, Guid entryId)
    {
        if (Dragging is not { } d) return;
        Dragging = null;
        if (IndexOf(s.Queue, entryId) < 0) return;
        var ids = queue.ActOn(s.Queue, entryId);
        if (!queue.Selection.Contains(entryId)) queue.SelectOnly(entryId);
        postEdit(new EditCommand.EditCue(ids, new CueEdit.Set(d.Change)));
    }

    private sealed class OptionsComparer : IEqualityComparer<IReadOnlyList<string>?>
    {
        public static readonly OptionsComparer Instance = new();
        public bool Equals(IReadOnlyList<string>? a, IReadOnlyList<string>? b) => a == null || b == null ? a == b : CueValues.SameOptions(a, b);
        public int GetHashCode(IReadOnlyList<string>? v) => v == null ? 0 : v.Count;
    }
}
