using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

internal enum CueTab { Dance, Vfx }

internal enum VfxChip { All, Changed, On }

/// <summary>
/// A dance or VFX value held by the pointer, on its way to a queue song. <see cref="Panel"/>: a dance from the list,
/// dropped as a pick (its mod added from the panel when needed); <see cref="Replace"/>: it replaces the song's dance.
/// </summary>
internal sealed record CueDrag(CueChange Change, CueLineKind Kind, string Label, bool Panel = false, bool Replace = false);

/// <summary>A song the panel edits: its queue row, position, cue, and what earlier songs leave on (the fold through the one before).</summary>
internal sealed record CueTarget(QueueRow Row, int Index, Cue Cue, CueFoldResult Before);

internal enum DanceRowKind { Heading, Dance, Off }

/// <summary>What the Dance tab shows: the rows, "looking for installed dances…", or none found.</summary>
internal enum DanceListState { Rows, Looking, NoDances }

/// <summary>
/// A row of the Dance tab's flat list (docs/design/installed-dances.md): a section heading, a dance (an option of a
/// ticked mod's Dance group, or of an installed mod's from the index), or a group's Off. <see cref="Group"/> is null for
/// a dance from the index. <see cref="Source"/>: "mod › group" and "no Off option"; <see cref="Tip"/>: the group's notes.
/// </summary>
internal sealed record DanceRow(DanceKey Key, DanceRowKind Kind, string Short, string? Creator, string Source, string Tip, GroupType Type,
                                CueGroup? Group, bool Selected, bool Mixed, string? Warn)
{
    /// <summary>The ImGui id: the same row keeps it whatever its place in the list.</summary>
    public string Id => Key.Mod + "\u001f" + Key.Group + "\u001f" + Key.Option + (Kind == DanceRowKind.Heading ? "\u001f\u001e" : "");
}

/// <summary>A VFX group's row: what the combo shows, its tag, whether it's on at the target, and a warning.</summary>
/// <param name="NeededBy">The group whose change needs this one (a jar turned on for its show): the targets set it as a companion, not by hand.</param>
internal sealed record VfxRow(CueGroup Group, string ModName, string Shown, IReadOnlyList<string> Value, bool SetHere, bool Mixed, int? From, bool On, string? Warn,
                              string? NeededBy = null);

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

    private bool danceIndexWanted;
    private bool resort = true;   // the next DanceRows starts a new order (an epoch)

    /// <summary>Opens the panel. From closed, the dance list is sorted afresh; the first time, the installed dances are asked for.</summary>
    public void Expand()
    {
        if (!Open) resort = true;
        Open = true;
        if (danceIndexWanted) return;
        danceIndexWanted = true;
        postEdit(new EditCommand.WantDanceIndex());
    }

    /// <summary>The refresh button: read every installed mod's dances again.</summary>
    public void RescanDances() => postEdit(new EditCommand.RescanDances());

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
            targets.Add(new CueTarget(r, i, cues[i].Cue, Before(view, cues, i)));
        }
        targetsFor = (s.Queue, view.Version, ids, targets);
        return targets;
    }

    private static IReadOnlyList<CuePlayed> Cues(ControllerSnapshot s) => s.Queue.Select(r => new CuePlayed(r.EntryId, r.Cue ?? Cue.Empty)).ToList();

    private static CueFoldResult Before(CueView view, IReadOnlyList<CuePlayed> cues, int i) =>
        CueHistory.Before(view.Played, cues, i, view.Catalog, view.Initial, view.Touched);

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
        var installed = (s.Cue ?? CueView.Empty).Installed;
        var parts = new List<string> { string.Format(Strings.Cue.BarForFmt, t[0].Index + 1, LibraryViewModel.Safe(Name(t[0].Row))) };
        var dance = t[0].Cue.Changes.Where(c => IsDance(c, catalog, installed)).ToList();
        int vfx = t[0].Cue.Changes.Count - dance.Count;
        if (dance.Count == 0 && vfx == 0) parts.Add(Strings.Cue.BarNoChanges);
        if (dance.Count > 0) parts.Add(string.Format(Strings.Cue.BarDanceFmt, string.Join(" · ", dance.Select(c => CueText.DanceValue(c, catalog, installed)))));
        if (vfx > 0) parts.Add(string.Format(Strings.Cue.BarVfxFmt, vfx));
        return string.Join(" · ", parts);
    }

    private static bool IsDance(CueChange c, CueModCatalog catalog, IReadOnlyList<IndexedMod> installed) => PanelDances.IsDance(c, catalog, installed);

    /// <summary>The Dance tab's label: the targets' dance, "No change", or "Mixed".</summary>
    public string DanceTabText(ControllerSnapshot s)
    {
        var t = Targets(s);
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var installed = (s.Cue ?? CueView.Empty).Installed;
        var values = t.Select(x => string.Join(" · ", x.Cue.Changes.Where(c => IsDance(c, catalog, installed)).Select(c => CueText.DanceValue(c, catalog, installed)))).Distinct().ToList();
        string v = values.Count > 1 ? Strings.Cue.Mixed : values.Count == 0 || values[0].Length == 0 ? Strings.Cue.NoChange : values[0];
        return string.Format(Strings.Cue.DanceTabFmt, v);
    }

    /// <summary>The VFX tab's label: how many VFX groups the targets change.</summary>
    public string VfxTabText(ControllerSnapshot s)
    {
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var installed = (s.Cue ?? CueView.Empty).Installed;
        int n = Targets(s).SelectMany(x => x.Cue.Changes).Where(c => !IsDance(c, catalog, installed)).Select(c => c.Key).Distinct().Count();
        return string.Format(Strings.Cue.VfxTabFmt, n);
    }

    /// <summary>The Dance tab's "No change" row: what earlier songs leave on, for the first target.</summary>
    public string NoChangeText(ControllerSnapshot s)
    {
        var t = Targets(s);
        if (t.Count == 0) return "";
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var installed = (s.Cue ?? CueView.Empty).Installed;
        var before = t[0].Before;
        var on = new List<string>();
        int? setAt = null;
        foreach (var g in catalog.DanceGroups)
        {
            var v = before.Effective(g.Mod, g.Name);
            if (!g.SelectsFiles(v)) continue;
            on.Add(CueText.DancesOn(g, v, catalog));
            if (before.SetAtOf(g.Mod, g.Name) is { } at) setAt = Math.Max(setAt ?? -1, at);
        }
        string what = on.Count == 0 ? Strings.Cue.NoneValue : string.Join(", ", on);
        return setAt is { } k ? string.Format(Strings.Cue.KeepsFmt, what, k + 1) : string.Format(Strings.Cue.KeepsAtPlayFmt, what);
    }

    /// <summary>True when no target changes a dance (the "No change" radio); <paramref name="mixed"/> when some do and some don't.</summary>
    public bool NoDanceChange(ControllerSnapshot s, out bool mixed)
    {
        var catalog = (s.Cue ?? CueView.Empty).Catalog;
        var installed = (s.Cue ?? CueView.Empty).Installed;
        var t = Targets(s);
        int setting = t.Count(x => x.Cue.Changes.Any(c => IsDance(c, catalog, installed)));
        mixed = setting > 0 && setting < t.Count;
        return setting == 0;
    }

    // ------------------------------------------------------------------ rows

    private (IReadOnlyList<CueTarget>? Targets, int Version, string Search, int Generation, int Epoch, IReadOnlyList<DanceRow> Rows) danceFor;
    private readonly Dictionary<(DanceKey, DanceRowKind), (int Section, int Pos)> frozen = new();
    private (string Ids, string Search) epochFor = ("\0", "\0");
    private int epoch;

    /// <summary>
    /// The Dance tab's flat list: every dance of the ticked mods' Dance groups and of the installed mods from the index
    /// (a ticked mod's own groups win), filtered by the search (name, creator or mod), in sections Recently used, All
    /// dances (A–Z) and Turn off. The order is fixed at an epoch (the panel opening, a search change, other songs
    /// picked): between them rows keep their place and new ones go at the end of their section. Cached.
    /// </summary>
    public IReadOnlyList<DanceRow> DanceRows(ControllerSnapshot s)
    {
        var view = s.Cue ?? CueView.Empty;
        var t = Targets(s);
        string ids = string.Join(",", t.Select(x => x.Row.EntryId));
        if (resort || epochFor != (ids, Search))
        {
            resort = false;
            epochFor = (ids, Search);
            frozen.Clear();
            epoch++;
        }
        if (ReferenceEquals(danceFor.Targets, t) && danceFor.Version == view.Version && danceFor.Search == Search
            && danceFor.Generation == Strings.Generation && danceFor.Epoch == epoch)
            return danceFor.Rows;
        string q = Search.Trim();
        var all = new List<(DanceRow Row, string ModName)>();
        foreach (var g in view.Catalog.DanceGroups)
        {
            var mod = view.Catalog.Mod(g.Mod)!;
            var values = t.Select(x => x.Cue.Get(g.Mod, g.Name)?.Options).ToList();
            // A Multi group's checkboxes show what is on at the song (the inherited value where it sets nothing), as
            // ToggleMulti edits from it; a Single group's radios show only this song's pick, next to No change.
            if (g.Type == GroupType.Multi)
                values = t.Select(x => (IReadOnlyList<string>?)(x.Cue.Get(g.Mod, g.Name)?.Options ?? x.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions)).ToList();
            string? warn = Warn(t, g, view);
            foreach (var o in g.Options)
            {
                var kind = o.Name == g.OffOption ? DanceRowKind.Off : DanceRowKind.Dance;
                all.Add((Row(new DanceKey(g.Mod, g.Name, o.Name), kind, mod.Name, g.Type, g.HasOff, g.Options.Count, g, values, warn, g.Options.Any(x => CueNames.IsGenericOn(x.Name)) ? CueText.OnName(mod, g.Name) : null), mod.Name));
            }
        }
        foreach (var m in view.Installed)
        {
            if (view.Catalog.Mod(m.Directory) != null) continue;   // a ticked mod's own groups, read, win
            foreach (var g in m.Groups)
            {
                var values = t.Select(x => x.Cue.Get(m.Directory, g.Name)?.Options).ToList();
                foreach (var o in g.Options)
                    all.Add((Row(new DanceKey(m.Directory, g.Name, o), DanceRowKind.Dance, m.Name, g.Type, g.HasOff, g.Options.Count, null, values, null,
                                 CueNames.OnName(m.Name, g.Name, m.Groups.Select(x => x.Options))), m.Name));
            }
        }
        if (q.Length > 0)
            all = all.Where(x => x.Row.Key.Option.Contains(q, StringComparison.OrdinalIgnoreCase) || x.Row.Short.Contains(q, StringComparison.OrdinalIgnoreCase)
                                 || (x.Row.Creator?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                 || x.ModName.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        // Sections and places: kept from the epoch's order; a row new since then goes at the end of its section.
        var recent = view.RecentDances.Select((k, i) => (k, i)).GroupBy(x => x.k).ToDictionary(x => x.Key, x => x.First().i);
        int Section(DanceRow r) => r.Kind == DanceRowKind.Off ? 2 : recent.ContainsKey(r.Key) ? 0 : 1;
        var fresh = all.Where(x => !frozen.ContainsKey((x.Row.Key, x.Row.Kind))).ToList();
        foreach (var group in fresh.GroupBy(x => Section(x.Row)))
        {
            int next = frozen.Values.Where(v => v.Section == group.Key).Select(v => v.Pos + 1).DefaultIfEmpty(0).Max();
            var ordered = group.Key switch
            {
                0 => group.OrderBy(x => recent[x.Row.Key]),
                1 => group.OrderBy(x => x.Row.Short, StringComparer.CurrentCultureIgnoreCase)
                          .ThenBy(x => x.Row.Creator ?? "", StringComparer.CurrentCultureIgnoreCase)
                          .ThenBy(x => x.ModName, StringComparer.CurrentCultureIgnoreCase)
                          .ThenBy(x => x.Row.Key.Group, StringComparer.Ordinal).ThenBy(x => x.Row.Key.Option, StringComparer.Ordinal),
                _ => group.OrderBy(x => x.ModName, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Row.Key.Group, StringComparer.Ordinal),
            };
            foreach (var x in ordered) frozen[(x.Row.Key, x.Row.Kind)] = (group.Key, next++);
        }
        var placed = all.Select(x => (x.Row, Place: frozen[(x.Row.Key, x.Row.Kind)])).OrderBy(x => x.Place.Section).ThenBy(x => x.Place.Pos).ToList();
        var rows = new List<DanceRow>(placed.Count + 3);
        bool anyRecent = placed.Any(x => x.Place.Section == 0);
        int last = -1;
        foreach (var (row, place) in placed)
        {
            if (place.Section != last)
            {
                last = place.Section;
                string? heading = place.Section switch
                {
                    0 => Strings.Cue.RecentHeading,
                    1 => anyRecent ? Strings.Cue.AllDancesHeading : null,
                    _ => Strings.Cue.TurnOffHeading,
                };
                if (heading != null)
                    rows.Add(new DanceRow(new DanceKey("", "", place.Section.ToString()), DanceRowKind.Heading, heading, null, "", "", GroupType.Single, null, false, false, null));
            }
            rows.Add(row);
        }
        danceFor = (t, view.Version, Search, Strings.Generation, epoch, rows);
        return rows;
    }

    /// <summary>The Dance tab's state: rows, still looking (no list yet), or no dances anywhere.</summary>
    public DanceListState DanceState(ControllerSnapshot s)
    {
        var view = s.Cue ?? CueView.Empty;
        if (!view.Catalog.DanceGroups.Any() && view.Installed.Count == 0)
            return view.IndexState == DanceIndexState.Ready ? DanceListState.NoDances : DanceListState.Looking;
        return DanceListState.Rows;
    }

    /// <summary>The installed dances are being read (the list may grow).</summary>
    public static bool LookingForDances(ControllerSnapshot s) => (s.Cue ?? CueView.Empty).IndexState == DanceIndexState.Looking;

    private static DanceRow Row(DanceKey key, DanceRowKind kind, string modName, GroupType type, bool hasOff, int count, CueGroup? g,
                                IReadOnlyList<IReadOnlyList<string>?> values, string? warn, string? onName = null)
    {
        bool mixed = values.Distinct(OptionsComparer.Instance).Count() > 1;
        bool selected = values.Count > 0 && !mixed && values[0] is { } v && v.Contains(key.Option);
        bool rowMixed = mixed && values.Any(v => v != null && v.Contains(key.Option));
        string mod = LibraryViewModel.Safe(modName), group = LibraryViewModel.Safe(key.Group);
        string source = string.Format(Strings.Cue.DanceSourceFmt, mod, group);
        if (type == GroupType.Single && !hasOff) source += " · " + Strings.Cue.NoOffNote;
        var notes = new List<string> { count.ToString() };
        if (type == GroupType.Multi) notes.Add(Strings.Cue.PickAnyNote);
        notes.Add(Strings.Cue.DragNote);
        string tip = string.Format(Strings.Cue.DanceRowTipFmt, mod, group, string.Join(" · ", notes));
        if (kind == DanceRowKind.Off)
            return new DanceRow(key, kind, onName != null ? string.Format(Strings.Cue.LineFmt, onName, Strings.Cue.OffValue) : Strings.Cue.OffValue, null, source, tip, type, g, selected, rowMixed, warn);
        bool generic = CueNames.IsGenericOn(key.Option);   // "On" alone says nothing
        var (creator, shortName) = CueNames.Split(generic ? modName : key.Option);
        if (generic && onName != null) shortName = onName;
        return new DanceRow(key, kind, shortName, creator, source, tip, type, g, selected, rowMixed, warn);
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
            var companions = t.Select(x => CueText.CompanionIn(x.Cue, view.Catalog, g.Mod, g.Name)).ToList();
            // a companion counts as this song's value for the row (what the switch writes), marked as needed
            var values = t.Select((x, i) => x.Cue.Get(g.Mod, g.Name)?.Options ?? (companions[i] is { } cv ? new[] { cv.Option } : null)).ToList();
            bool mixed = values.Distinct(OptionsComparer.Instance).Count() > 1;
            bool setHere = !mixed && values.Count > 0 && values[0] != null;
            string? neededBy = setHere && companions.All(c => c != null) ? companions[0]!.Value.NeededBy : null;
            if (neededBy != null) setHere = false;
            var first = t.Count > 0 ? t[0] : null;
            var inherited = first?.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions;
            bool modOn = first != null && first.Before.IsEnabled(g.Mod);
            var value = setHere || neededBy != null ? values[0]! : inherited;
            string shown = mixed ? Strings.Cue.Mixed
                : neededBy != null ? string.Format(Strings.Cue.NeededByFmt, CueText.Value(value), LibraryViewModel.Safe(neededBy))
                : setHere ? CueText.Value(value)
                : string.Format(Strings.Cue.NoChangeInheritedFmt, modOn || !g.SelectsFiles(inherited) ? CueText.Value(inherited) : Strings.Cue.ModOffValue);
            int? from = !setHere && !mixed && neededBy == null && first?.Before.SetAtOf(g.Mod, g.Name) is { } k ? k + 1 : null;
            bool on = first != null && (setHere || neededBy != null ? g.SelectsFiles(value) && (modOn || !mod.IsSongMod) : modOn && g.SelectsFiles(inherited));
            rows.Add(new VfxRow(g, LibraryViewModel.Safe(mod.Name), shown, value, setHere, mixed, from, on, Warn(t, g, view), neededBy));
        }
        vfxFor = (t, view.Version, Strings.Generation, rows);
        return rows;
    }

    public static IEnumerable<VfxRow> Filter(IReadOnlyList<VfxRow> rows, VfxChip chip) => chip switch
    {
        VfxChip.Changed => rows.Where(r => r.SetHere || r.Mixed || r.NeededBy != null),
        VfxChip.On => rows.Where(r => r.On),
        _ => rows,
    };

    // ------------------------------------------------------------------ edits

    public bool CanEdit(ControllerSnapshot s) =>
        Targets(s).Count > 0 && (!(s.Cue ?? CueView.Empty).Catalog.IsEmpty || (s.Cue ?? CueView.Empty).Installed.Count > 0);

    /// <summary>
    /// A row clicked: an Off row sets the group off; a ticked mod's Multi dance toggles that box per song; any other
    /// dance is a pick (its mod added from the panel when needed), replacing the song's dance when from a Single group.
    /// </summary>
    public void PickRow(ControllerSnapshot s, DanceRow row)
    {
        var t = Targets(s);
        if (t.Count == 0 || row.Kind == DanceRowKind.Heading) return;
        if (row.Kind == DanceRowKind.Off && row.Group != null) { Pick(s, row.Group, new[] { row.Key.Option }); return; }
        if (row.Group is { Type: GroupType.Multi } g) { ToggleMulti(s, g, row.Key.Option, !row.Selected); return; }
        postEdit(new EditCommand.PickDance(Ids(t), new CueChange(row.Key.Mod, row.Key.Group, new[] { row.Key.Option }), row.Type == GroupType.Single,
                                           AddToCurrent: row.Type == GroupType.Multi));
    }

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
        var edits = new List<(Guid, CueChange)>();
        foreach (var x in t)
        {
            var now = x.Cue.Get(g.Mod, g.Name)?.Options ?? x.Before.Get(g.Mod, g.Name) ?? g.DefaultOptions;
            var next = g.Options.Select(o => o.Name).Where(n => n == option ? on : now.Contains(n)).ToList();
            edits.Add((x.Row.EntryId, new CueChange(g.Mod, g.Name, next)));
        }
        if (g.Role == CueRole.Dance)   // one command: a dance ticked on counts as used once a song took it
            postEdit(new EditCommand.ToggleDance(edits, on ? new DanceKey(g.Mod, g.Name, option) : null));
        else
            foreach (var (id, change) in edits) postEdit(new EditCommand.EditCue(new[] { id }, new CueEdit.Set(change)));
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
        if (t.Count > 0) postEdit(new EditCommand.EditCue(Ids(t), new CueEdit.ClearRole(CueRole.Dance, (s.Cue ?? CueView.Empty).Installed)));
    }

    /// <summary>A queue line's ✕: clears that part of one song's cue.</summary>
    public void ClearLine(Guid entryId, CueLineKind kind, CueModCatalog catalog, Cue cue, IReadOnlyList<IndexedMod>? installed = null)
    {
        installed ??= Array.Empty<IndexedMod>();
        if (kind == CueLineKind.Dance) postEdit(new EditCommand.EditCue(new[] { entryId }, new CueEdit.ClearRole(CueRole.Dance, installed)));
        else postEdit(new EditCommand.EditCue(new[] { entryId }, new CueEdit.Replace(new Cue(cue.Changes.Where(c => IsDance(c, catalog, installed))))));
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

    /// <summary>A dance row picked up: dropped, it is a pick (replacing the song's dance when from a Single group).</summary>
    public void BeginDrag(DanceRow row)
    {
        if (Dragging != null || row.Kind == DanceRowKind.Heading) return;
        var change = new CueChange(row.Key.Mod, row.Key.Group, new[] { row.Key.Option });
        bool pick = row.Kind == DanceRowKind.Dance;
        Dragging = new CueDrag(change, CueLineKind.Dance, CueNames.IsGenericOn(row.Key.Option) || row.Kind == DanceRowKind.Off ? LibraryViewModel.Safe(row.Short) : CueText.Value(change.Options), pick, pick && row.Type == GroupType.Single);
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
        var was = cues[i].Cue.Get(d.Change.Mod, d.Change.Group)?.Options;
        bool dance = d.Kind == CueLineKind.Dance;
        string? wasText = null;   // of other groups' dances: never the same as this one, whatever its options are called
        if (was == null && dance)
        {
            // What this song would replace: the dance on before it.
            var before = Before(view, cues, i);
            var on = view.Catalog.DanceGroups.Where(g => g.SelectsFiles(before.Effective(g.Mod, g.Name))).ToList();
            if (on.Count == 1 && (on[0].Mod, on[0].Name) == d.Change.Key) was = before.Effective(on[0].Mod, on[0].Name);
            else if (on.Count > 0) wasText = string.Join(", ", on.Select(g => CueText.DanceValue(new CueChange(g.Mod, g.Name, before.Effective(g.Mod, g.Name)), view.Catalog)));
        }
        else if (was == null) was = Before(view, cues, i).Get(d.Change.Mod, d.Change.Group);
        if (was != null && !CueValues.SameOptions(was, d.Change.Options))
            wasText = dance ? CueText.DanceValue(d.Change with { Options = was }, view.Catalog, view.Installed) : CueText.Value(was);
        return wasText != null
            ? string.Format(Strings.Cue.PreviewReplacesFmt, word, d.Label, wasText)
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
        if (d.Panel) postEdit(new EditCommand.PickDance(ids, d.Change, d.Replace));
        else postEdit(new EditCommand.EditCue(ids, new CueEdit.Set(d.Change)));
    }

    private sealed class OptionsComparer : IEqualityComparer<IReadOnlyList<string>?>
    {
        public static readonly OptionsComparer Instance = new();
        public bool Equals(IReadOnlyList<string>? a, IReadOnlyList<string>? b) => a == null || b == null ? a == b : CueValues.SameOptions(a, b);
        public int GetHashCode(IReadOnlyList<string>? v) => v == null ? 0 : v.Count;
    }
}
