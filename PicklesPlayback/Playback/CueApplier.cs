using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>
/// A mod as it was just before Cue-cumber's first dance &amp; VFX write to it since the last restore: what Stop puts
/// back. <see cref="Touched"/> grows with every later write; only those groups are restored.
/// </summary>
internal sealed record CueBaselineMod(Guid Collection, string ModDirectory, string ModName, bool HadState, bool Enabled, bool Temporary,
                                      IReadOnlyDictionary<string, IReadOnlyList<string>> Selected, HashSet<string> Touched)
{
    /// <summary>The group's value at baseline, or null when the setting didn't name it (or there was none).</summary>
    public IReadOnlyList<string>? ValueOf(string group)
    {
        if (!HadState) return null;
        foreach (var kv in Selected)
            if (string.Equals(kv.Key, group, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        return null;
    }
}

public enum CueSkipKind { ReadFailed, ModOff, Change, NotOurs, Companion, MusicUnread, MusicSong }

/// <summary>Something a cue apply or a restore didn't do, for the change log (which words it).</summary>
/// <param name="Companion">For <see cref="CueSkipKind.Companion"/>: the choice <paramref name="Group"/> needs that wasn't set as asked.</param>
internal sealed record CueSkip(CueSkipKind Kind, string Mod, string? Group = null, CueProblem Problem = CueProblem.None, int Code = 0,
                               OptionCompanion? Companion = null, CompanionProblem CompanionProblem = default, string? Other = null);

/// <summary>What a cue apply or a restore did, for the change log, the warnings and the emote.</summary>
/// <param name="Skipped">What wasn't done, and why (the change log words it).</param>
/// <param name="DanceChanged">A Dance group's effective value changed, or a VFX group's between options that bring dance files (the emote's loop restarts after the redraw).</param>
/// <param name="Wrote">At least one write was accepted.</param>
internal sealed record CueResult(IReadOnlyList<PenumbraWrite> Writes, IReadOnlyList<string> Warnings,
                                 IReadOnlyList<(string ModDirectory, string Group)> NoOffGroups, IReadOnlyList<CueSkip> Skipped,
                                 bool DanceChanged, bool Wrote)
{
    public static readonly CueResult None = new([], [], [], [], false, false);

    /// <summary>Something was written, every write was accepted, no mod was turned on or off, and every option added to or
    /// removed from a changed group changes only dance and VFX files: running the dance emote again can show it without a
    /// redraw (docs/design/dance-vfx-swap.md).</summary>
    public bool Refreshable { get; init; }
}

/// <summary>
/// Writes the dances &amp; VFX a song's cue calls for, after its song switch and before the one redraw, and puts them
/// back on Stop. Every write is a Cue-cumber temporary setting, one per mod with all its changes, or the temporary mod
/// that makes a cued dance win (<see cref="DanceOverride"/>); the saved collection is never written. Framework thread only.
/// </summary>
/// <param name="isDanceLoop">A game path is a dance emote's loop (<see cref="Emotes.EmoteCatalog.DanceEmotes"/>).</param>
/// <param name="danceMusic">A dance file's own music paths by mod and source; null: not read yet (<see cref="DanceMusicStore"/>).</param>
internal sealed class CueApplier(IPenumbraControl penumbra, Func<CueModCatalog> catalog, Func<string?>? modRoot = null,
                                 Func<string, bool>? isDanceLoop = null, Func<string, string, IReadOnlyList<string>?>? danceMusic = null)
{
    private const int MaxMusicPaths = 32;

    // The last redirect's two parts: the dance files in one collection, and the music paths that play the song.
    private (Guid Collection, IReadOnlyDictionary<string, string> Files) mappedDance = (Guid.Empty, new Dictionary<string, string>());
    private IReadOnlyList<string> mappedMusic = Array.Empty<string>();

    /// <summary>The cued dances' own music paths that play the song's file now. A jump maps them to its cut as well.</summary>
    public IReadOnlyList<string> MusicPaths => penumbra.HasDanceRedirect ? mappedMusic : Array.Empty<string>();

    /// <summary>The song is heard through a dance's own sound: the game's song hooks can't see it, and running the emote again restarts it.</summary>
    public bool PlaysMusic => MusicPaths.Count > 0;

    private readonly Dictionary<string, CueBaselineMod> baseline = new(StringComparer.Ordinal);
    private CueValues live = CueValues.Empty;
    private IReadOnlyList<CueChange> cued = Array.Empty<CueChange>();   // the last apply's cued dances, newest first
    private readonly Dictionary<string, int> priorities = new(StringComparer.Ordinal);   // as last read

    /// <summary>The cued dances on now, newest first (Multi groups' too).</summary>
    public IEnumerable<CueChange> CuedDances => cued.Where(InForce);

    /// <summary>The mods the last apply's cued dances come from, until Stop: they stay in the catalog, also when nothing was written to them.</summary>
    public IEnumerable<string> CuedMods => cued.Select(c => c.Mod).Distinct(StringComparer.Ordinal);

    /// <summary>The game paths of the cued Single dances on now, newest first: what the dance's emote is found from.</summary>
    public IReadOnlyList<IReadOnlyList<string>> CuedDancePaths => CuedDances
        .Select(c => (Change: c, Group: catalog().Find(c.Mod, c.Group)!)).Where(x => x.Group.Type == GroupType.Single)
        .Select(x => (IReadOnlyList<string>)x.Group.DancePathsOf(x.Change.Options).ToList()).ToList();

    /// <summary>The mod whose cued dance is on now; null: the DJ's own setup (docs/design/song-start-log.md).</summary>
    public string? DanceMod => CuedDances.FirstOrDefault()?.Mod;

    private bool InForce(CueChange c) => live.IsEnabled(c.Mod) && catalog().Find(c.Mod, c.Group) is { Role: CueRole.Dance }
        && live.Get(c.Mod, c.Group) is { } v && CueValues.SameOptions(v, c.Options);

    /// <summary>Something for a Stop to put back.</summary>
    public bool HasChanges => baseline.Count > 0 || penumbra.HasDanceRedirect;

    /// <summary>The songs the last apply folded, in order, the applied one last (see <see cref="CueHistory"/>). Empty
    /// after a Stop.</summary>
    public IReadOnlyList<CuePlayed> History { get; private set; } = Array.Empty<CuePlayed>();

    /// <summary>Another queue was loaded: the songs played before don't count for it.</summary>
    public void ForgetHistory()
    {
        if (History.Count == 0) return;
        History = Array.Empty<CuePlayed>();
        Version++;
    }

    /// <summary>The values Cue-cumber last saw or wrote for the ticked mods.</summary>
    public CueValues Live => live;

    public IReadOnlyDictionary<string, CueBaselineMod> Baseline => baseline;

    /// <summary>Goes up whenever <see cref="Live"/> or the baseline changes.</summary>
    public int Version { get; private set; }

    /// <summary>Groups written this set, per mod.</summary>
    public IReadOnlySet<(string Mod, string Group)> Touched =>
        baseline.Values.SelectMany(b => b.Touched.Select(g => (b.ModDirectory, g))).ToHashSet();

    /// <summary>
    /// The fold's starting values: touched groups at their baseline, the rest as read (or Live, for the panel). A song
    /// mod's enabled state always comes from the read; another mod with a baseline starts from its baseline state.
    /// </summary>
    public CueValues InitialFrom(CueValues read, CueModCatalog cat)
    {
        var values = new Dictionary<(string, string), IReadOnlyList<string>>();
        var enabled = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var mod in cat.Mods)
        {
            baseline.TryGetValue(mod.Directory, out var b);
            enabled[mod.Directory] = !mod.IsSongMod && b != null ? b.HadState && b.Enabled : read.IsEnabled(mod.Directory);
            foreach (var g in mod.Groups)
            {
                var key = (mod.Directory, g.Name);
                if (b != null && b.Touched.Contains(g.Name)) values[key] = b.ValueOf(g.Name) ?? g.DefaultOptions;
                else values[key] = read.Get(mod.Directory, g.Name) ?? g.DefaultOptions;
            }
        }
        return new CueValues(values, enabled);
    }

    /// <summary>The panel's starting values, from Live.</summary>
    public CueValues PanelInitial() => InitialFrom(live, catalog());

    /// <summary>
    /// Applies the fold through <paramref name="entryId"/> (<see cref="CueHistory.Steps"/>): writes each mod whose target differs from what's on now.
    /// No IPC at all when nothing is ticked or nothing is managed. <paramref name="song"/>: what a cued dance's own music is replaced with.
    /// </summary>
    public CueResult Apply(QueueModel queue, Guid entryId, Song? song = null)
    {
        var cat = catalog();
        int n = queue.IndexOf(entryId);
        if (n < 0) return CueResult.None;
        if (cat.IsEmpty) return NothingCued();
        var queued = queue.CueRows;
        // Every cue that can name a managed group: the queue's, and those of played songs since removed.
        List<Cue> Named() => queued.Select(q => q.Cue).Concat(History.Where(h => queue.IndexOf(h.EntryId) < 0).Select(h => h.Cue)).ToList();
        var cues = Named();
        var touched = Touched;
        // Managed groups: touched or named by a valid queued cue. Nothing managed: nothing to read or write.
        if (touched.Count == 0 && !cues.Any(c => c.Changes.Any(x => CueFolding.Validate(x, cat) == CueProblem.None))) return NothingCued();

        var coll = penumbra.PlayerCollection();
        if (!coll.Ok) return CueResult.None;
        DropOtherCollections(coll.Id);
        touched = Touched;
        cues = Named();

        // One read per mod: every mod with a managed group, and every mod with a Dance group (conflict candidates).
        var domainMods = touched.Select(t => t.Mod)
            .Concat(cues.SelectMany(c => c.Changes).Where(x => CueFolding.Validate(x, cat) == CueProblem.None).Select(x => x.Mod))
            .Concat(cat.DanceMods.Select(m => m.Directory))
            .Distinct(StringComparer.Ordinal).ToList();
        var reads = new Dictionary<string, ModState?>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var skipped = new List<CueSkip>();
        foreach (var dir in domainMods)
        {
            var mod = cat.Mod(dir);
            if (mod == null) continue;   // unticked mid-set: restored at Stop, not written now
            var r = penumbra.CurrentSettings(coll.Id, dir, mod.Name);
            if (!r.Result.Ok)
            {
                warnings.Add(string.Format(Strings.Cue.ReadFailedFmt, mod.Name, r.Result.Message));
                skipped.Add(new CueSkip(CueSkipKind.ReadFailed, dir, Code: r.Result.Code));
                continue;
            }
            reads[dir] = r.State;
            priorities[dir] = r.State?.Priority ?? 0;
        }
        var readValues = CueValues.Of(cat.Mods.Select(m =>
        {
            if (reads.TryGetValue(m.Directory, out var st)) { var (v, e) = CueValues.Resolve(st, m); return (v, e, m.Directory); }
            // Not read (failed, or no managed group): Live if known, else defaults and off. It is never written.
            var (dv, de) = CueValues.Resolve(null, m);
            foreach (var g in m.Groups) if (live.Get(m.Directory, g.Name) is { } lv) dv[(m.Directory, g.Name)] = lv;
            return (dv, live.Has(m.Directory) ? live.IsEnabled(m.Directory) : de, m.Directory);
        }));
        var steps = CueHistory.Steps(History, queued, n);
        int own = steps.Count - 1;   // this song's step
        var fold = CueFolding.Fold(CueHistory.FoldInput(steps, queued), own, cat, InitialFrom(readValues, cat), touched);

        var writes = new List<PenumbraWrite>();
        bool danceChanged = false, wrote = false, refreshable = true;
        foreach (var dir in fold.Domain.Select(d => d.Mod).Distinct(StringComparer.Ordinal))
        {
            var mod = cat.Mod(dir);
            if (mod == null || !reads.TryGetValue(dir, out var state)) continue;
            bool now = state?.Enabled ?? false, target = fold.IsEnabled(dir);
            if (!now && !target)
            {
                // Off and staying off: nothing to write. A song mod that's off with cue values on it gets a note.
                if (mod.IsSongMod && fold.SetAt.Keys.Any(k => k.Mod == dir))
                {
                    skipped.Add(new CueSkip(CueSkipKind.ModOff, dir));
                    warnings.Add(string.Format(Strings.Cue.ModOffFmt, mod.Name));
                }
                continue;
            }
            var changes = new Dictionary<string, IReadOnlyList<string>?>(StringComparer.Ordinal);
            foreach (var g in mod.Groups)
            {
                if (g.Role == CueRole.LeaveAlone || !fold.Domain.Contains((dir, g.Name))) continue;
                var cur = readValues.Get(dir, g.Name) ?? g.DefaultOptions;
                var tgt = fold.Get(dir, g.Name) ?? g.DefaultOptions;
                if (!CueValues.SameOptions(cur, tgt)) changes[g.Name] = tgt;
            }
            bool? enabled = mod.IsSongMod || target == now ? null : target;   // cues never turn a song mod on or off
            if (changes.Count == 0 && enabled == null) continue;

            bool fresh = !baseline.ContainsKey(dir);
            if (fresh)
                baseline[dir] = new CueBaselineMod(coll.Id, dir, mod.Name, state != null, now, state?.Temporary ?? false,
                                                   state?.Selected ?? new Dictionary<string, IReadOnlyList<string>>(), new HashSet<string>(StringComparer.Ordinal));
            var result = penumbra.SetOptions(coll.Id, dir, mod.Name, changes, enabled);
            writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOptions, coll.Id, dir, null, null, result) { Groups = changes, Enabled = enabled });
            refreshable &= enabled == null && result.Ok && changes.All(c => OnlyDanceVfx(mod, c.Key, readValues.Get(dir, c.Key), c.Value));
            if (!result.Ok)
            {
                if (fresh) baseline.Remove(dir);
                warnings.Add(string.Format(Strings.Cue.WriteFailedFmt, mod.Name, result.Message));
                continue;
            }
            wrote = true;
            baseline[dir].Touched.UnionWith(changes.Keys);
            foreach (var g in mod.Groups.Where(g => g.Role != CueRole.LeaveAlone && fold.Domain.Contains((dir, g.Name))))
            {
                var before = now ? readValues.Get(dir, g.Name) ?? g.DefaultOptions : Array.Empty<string>();
                var after = target ? fold.Get(dir, g.Name) ?? g.DefaultOptions : Array.Empty<string>();
                if (CueValues.SameOptions(before, after)) continue;
                if (g.Role != CueRole.Dance)
                {
                    // A VFX selector that refits the dance (a booth switch, a wing height): the emote restarts, but it isn't the dance.
                    danceChanged |= before.Concat(after).Any(o => g.Option(o)?.MovesDance == true);
                    continue;
                }
                danceChanged = true;
            }
        }

        // Live: what the reads said, with the accepted writes on top.
        var liveValues = new Dictionary<(string, string), IReadOnlyList<string>>(readValues.Values.ToDictionary(kv => kv.Key, kv => kv.Value));
        var liveEnabled = new Dictionary<string, bool>(readValues.Enabled, StringComparer.Ordinal);
        foreach (var w in writes.Where(w => w.Result.Ok))
        {
            foreach (var (g, v) in w.Groups!) if (v != null) liveValues[(w.ModDirectory, g)] = v;
            if (w.Enabled is { } e) liveEnabled[w.ModDirectory] = e;
        }
        SetLive(new CueValues(liveValues, liveEnabled));
        History = steps.Select(x => new CuePlayed(x.EntryId, x.Cue)).ToList();
        cued = fold.CuedDances.Reverse().Select(k => new CueChange(k.Mod, k.Group, fold.Get(k.Mod, k.Group)!)).ToList();
        Version++;
        var (redirected, otherDance, unmapped) = RedirectDances(coll.Id, cat, song, writes, warnings, skipped);
        wrote |= redirected;
        danceChanged |= otherDance;   // music alone isn't another dance: the emote's loop would start the song again
        refreshable &= !redirected && !PlaysMusic;   // another file on a path the dance has loaded: only a redraw is known to show it

        // This song's own cue: why a change didn't apply, and dance overlaps that have no Off.
        foreach (var (change, problem) in CueFolding.Problems(queue.Entries[n].Cue, cat, null))
        {
            warnings.Add(string.Format(Strings.Cue.SkippedFmt, change.Group, CueFolding.Describe(problem)));
            skipped.Add(new CueSkip(CueSkipKind.Change, change.Mod, change.Group, problem));
        }
        // This song's companions (jar gates) that couldn't be set, or that two of its changes disagreed on.
        foreach (var issue in fold.CompanionProblems.Where(x => x.Index == own))
        {
            var c = issue.Companion;
            warnings.Add(issue.Problem == CompanionProblem.Conflict
                ? string.Format(Strings.Cue.CompanionConflictFmt, issue.Other, issue.NeededBy.Group, c.Group)
                : string.Format(Strings.Cue.SkippedFmt, issue.NeededBy.Group,
                                string.Format(Strings.Cue.CompanionMissingFmt, c.Group, c.Option, CueFolding.Describe(issue.Problem))));
            skipped.Add(new CueSkip(CueSkipKind.Companion, issue.NeededBy.Mod, issue.NeededBy.Group, Companion: c,
                                    CompanionProblem: issue.Problem, Other: issue.Other));
        }
        var noOff = fold.NoOff.Where(x => x.Index == own).Select(x => x.Group).Where(StillInTheWay)
            // ...and what beats this song's dance although the song sets that group too.
            .Concat(unmapped.Where(l => queue.Entries[n].Cue.Changes.Any(c => c.Mod == l.Mod)).SelectMany(l => l.Rivals)).Distinct().ToList();
        foreach (var g in noOff) warnings.Add(Messages.GroupHasNoOff(g.Group));
        return new CueResult(writes, warnings, noOff, skipped, danceChanged, wrote) { Refreshable = wrote && refreshable };

        // A Single dance's files win, by priority or by the redirect, unless one couldn't be mapped; a Multi dance has no such help.
        bool StillInTheWay((string Mod, string Group) rival)
        {
            if (unmapped.Any(l => l.Rivals.Contains(rival))) return true;
            var g = cat.Find(rival.Mod, rival.Group)!;
            var paths = g.DancePathsOf(fold.Get(rival.Mod, rival.Group) ?? g.DefaultOptions).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return queue.Entries[n].Cue.Changes.Any(c => c.Key != rival && CueFolding.Validate(c, cat) == CueProblem.None
                && cat.Find(c.Mod, c.Group) is { Role: CueRole.Dance, Type: GroupType.Multi } m && m.DancePathsOf(c.Options).Any(paths.Contains));
        }
    }

    // No cue names a managed group any more: no cued dance, so nothing for the redirect to do.
    private CueResult NothingCued()
    {
        cued = Array.Empty<CueChange>();
        var writes = new List<PenumbraWrite>();
        var warnings = new List<string>();
        bool dance = MappedDance(null).Count > 0, changed = RemoveRedirect(writes, warnings);
        return writes.Count == 0 ? CueResult.None : new CueResult(writes, warnings, [], [], changed && dance, changed);
    }

    /// <summary>
    /// Makes the cued dances' files win where another mod's always-on dance would (docs/design/dances-and-vfx.md, "Which
    /// dance wins"), and their own music play the song. Changed: Penumbra's map did. OtherDance: its dance files did.
    /// Unmapped: the losses that remain (no usable file, or refused).
    /// </summary>
    private (bool Changed, bool OtherDance, IReadOnlyList<DanceLoss> Unmapped) RedirectDances(Guid collection, CueModCatalog cat, Song? song,
                                                                                              List<PenumbraWrite> writes, List<string> warnings, List<CueSkip> skipped)
    {
        var losses = DanceOverride.Losses(CuedDances.ToList(), cat, live, dir => priorities.GetValueOrDefault(dir));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var unmapped = new List<DanceLoss>();
        var before = MappedDance(collection);
        var music = OwnMusic(cat, song, skipped);
        string? root = losses.Count > 0 || music.Count > 0 ? modRoot?.Invoke() : null;
        foreach (var l in losses)
            if (!string.IsNullOrEmpty(root) && l.Source != null && SongSource.TryResolve(root, l.Mod, l.Source, out string file) && File.Exists(file)) map[l.Path] = file;
            else unmapped.Add(l);
        string? songFile = null;
        if (music.Count > 0 && (string.IsNullOrEmpty(root) || SongSource.PickSource(song!.SongFiles) is not { } source
                                || !SongSource.TryResolve(root, song.Key.ModDirectory, source, out songFile) || !File.Exists(songFile)))
        {
            foreach (string mod in music.Values.Distinct(StringComparer.Ordinal)) skipped.Add(new CueSkip(CueSkipKind.MusicSong, mod));
            music.Clear();
        }
        if (map.Count == 0 && music.Count == 0)
        {
            bool removed = RemoveRedirect(writes, warnings);
            return (removed, removed && before.Count > 0, unmapped);
        }
        var all = new Dictionary<string, string>(map, StringComparer.Ordinal);
        foreach (string path in music.Keys) all[path] = songFile!;
        var outcome = Set(all);
        bool wentAway = outcome == SeekRedirectOutcome.AddFailedAfterRemove;
        if (outcome is SeekRedirectOutcome.AddFailed or SeekRedirectOutcome.AddFailedAfterRemove && map.Count > 0 && music.Count > 0)
        {
            music.Clear();   // the dance itself matters more than its music
            outcome = Set(map);
        }
        switch (outcome)
        {
            case SeekRedirectOutcome.Set or SeekRedirectOutcome.Unchanged:
                (mappedDance, mappedMusic) = ((collection, map), music.Keys.ToList());
                return (outcome == SeekRedirectOutcome.Set, outcome == SeekRedirectOutcome.Set && !Same(before, map), unmapped);
            case SeekRedirectOutcome.RemoveFailed when !wentAway:   // the last map stays whole
                return (false, false, losses);
            default:
                ForgetMapped();
                return (wentAway, wentAway && before.Count > 0, losses);
        }

        SeekRedirectOutcome Set(IReadOnlyDictionary<string, string> files)
        {
            var r = penumbra.SetDanceRedirect(collection, files);
            if (r.Outcome == SeekRedirectOutcome.Unchanged) return r.Outcome;
            writes.Add(new PenumbraWrite(PenumbraWriteKind.SetDanceRedirect, collection, "", null, null, r.Result) { PlaysSong = music.Count > 0 });
            if (r.Outcome == SeekRedirectOutcome.RemoveFailed && penumbra.HasDanceRedirect) warnings.Add(StaysOn(r.Result));   // the last dance's
            return r.Outcome;
        }
    }

    // The music paths of the cued Single dances in force, each with its mod. Newest first: a loop a newer dance replaces doesn't play.
    private Dictionary<string, string> OwnMusic(CueModCatalog cat, Song? song, List<CueSkip> skipped)
    {
        var music = new Dictionary<string, string>(StringComparer.Ordinal);
        if (song == null || isDanceLoop == null || danceMusic == null) return music;
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CuedDances)
        {
            if (cat.Find(c.Mod, c.Group) is not { Type: GroupType.Single } g) continue;
            bool unread = false;
            foreach (var o in c.Options.Select(g.Option).OfType<CueOption>())
                foreach (string source in DanceMusic.LoopFiles(o, isDanceLoop).Where(f => owned.Add(f.Key)).Select(f => f.Value).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (danceMusic(c.Mod, source) is not { } own) { unread = true; continue; }
                    // A path the song itself brings plays the song already.
                    if (own.Any(p => song.GamePaths.Contains(p, StringComparer.OrdinalIgnoreCase))) continue;
                    if (music.Count < MaxMusicPaths && DanceMusic.Pick(own, cat.Mod(c.Mod)!) is { } path) music.TryAdd(path, c.Mod);
                }
            if (unread) skipped.Add(new CueSkip(CueSkipKind.MusicUnread, c.Mod));
        }
        return music;
    }

    // The dance files Penumbra has mapped now, in this collection (null: any). It forgets them at a restart, so this does too.
    private IReadOnlyDictionary<string, string> MappedDance(Guid? collection) =>
        penumbra.HasDanceRedirect && (collection == null || collection == mappedDance.Collection) ? mappedDance.Files : new Dictionary<string, string>();

    private void ForgetMapped() => (mappedDance, mappedMusic) = ((Guid.Empty, new Dictionary<string, string>()), Array.Empty<string>());

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out string? p) && p == f.Value);

    private static string StaysOn(IpcResult r) => string.Format(Strings.Cue.DanceCleanupFailedFmt, r.Message);

    private bool RemoveRedirect(List<PenumbraWrite> writes, List<string> warnings)
    {
        if (!penumbra.HasDanceRedirect) return false;
        var r = penumbra.RemoveDanceRedirects();
        writes.Add(new PenumbraWrite(PenumbraWriteKind.RemoveDanceRedirect, Guid.Empty, "", null, null, r));
        if (!r.Ok) warnings.Add(StaysOn(r));
        else ForgetMapped();
        return r.Ok;   // refused: still tracked, so the next switch, Stop or unload tries again
    }

    // Stop: the redirect goes whatever else can be put back; it needs no character.
    private CueResult DropDances()
    {
        cued = Array.Empty<CueChange>();
        var writes = new List<PenumbraWrite>();
        var warnings = new List<string>();
        bool removed = RemoveRedirect(writes, warnings);
        return writes.Count == 0 ? CueResult.None : new CueResult(writes, warnings, [], [], false, removed);
    }

    // Every option selected before or after but not both is a known, dance/VFX-only option of the group.
    private static bool OnlyDanceVfx(CueMod mod, string group, IReadOnlyList<string>? before, IReadOnlyList<string>? after)
    {
        var g = mod.Groups.FirstOrDefault(x => x.Name == group);
        if (g == null) return false;
        var b = before ?? g.DefaultOptions;
        var a = after ?? g.DefaultOptions;
        var changed = b.Except(a, StringComparer.Ordinal).Concat(a.Except(b, StringComparer.Ordinal));
        return changed.All(n => g.Options.FirstOrDefault(o => o.Name == n) is { Refreshable: true });
    }

    /// <summary>
    /// Puts every touched group back as it was before Play, then forgets the baseline. Returns before any IPC when
    /// nothing was written. The dance redirect goes too. <paramref name="isSongMod"/>: from the current library (a mod unticked mid-set still counts).
    /// </summary>
    public CueResult Restore(Func<string, bool> isSongMod)
    {
        if (baseline.Count == 0) return DropDances();
        var writes = new List<PenumbraWrite>();
        var warnings = new List<string>();
        RemoveRedirect(writes, warnings);
        var coll = penumbra.PlayerCollection();
        // The settings are kept: the next Stop that can, restores.
        if (!coll.Ok) return writes.Count == 0 ? CueResult.None : new CueResult(writes, warnings, [], [], false, writes.All(w => w.Result.Ok));
        DropOtherCollections(coll.Id);
        var skipped = new List<CueSkip>();
        var failed = new HashSet<string>(StringComparer.Ordinal);   // kept in the baseline: the next Stop tries again
        foreach (var b in baseline.Values.ToList())
        {
            bool song = isSongMod(b.ModDirectory);
            if (!song && !b.Temporary)
            {
                var (outcome, res) = penumbra.RemoveOwnTemporary(coll.Id, b.ModDirectory, b.ModName);
                writes.Add(new PenumbraWrite(PenumbraWriteKind.RemoveOwnTemporary, coll.Id, b.ModDirectory, null, null, res) { Removal = outcome });
                if (outcome is TempRemoval.Removed or TempRemoval.NoneThere) continue;
                if (outcome == TempRemoval.NotOurs) { skipped.Add(new CueSkip(CueSkipKind.NotOurs, b.ModDirectory)); continue; }
                var fallback = b.Touched.ToDictionary(g => g, g => b.ValueOf(g), StringComparer.Ordinal);
                WriteBack(b, fallback, b.HadState && b.Enabled, fallback: true);
                continue;
            }
            var groups = b.Touched.ToDictionary(g => g, g => b.ValueOf(g), StringComparer.Ordinal);
            WriteBack(b, groups, song ? null : b.HadState && b.Enabled, fallback: false);
        }

        // Only over Cue-cumber's own setting: one the player or another plugin put there since is left alone, and
        // where none is left (reloaded, or the bar clicked) none is created.
        void WriteBack(CueBaselineMod b, Dictionary<string, IReadOnlyList<string>?> groups, bool? enabled, bool fallback)
        {
            var (outcome, r) = penumbra.SetOptionsIfOurs(coll.Id, b.ModDirectory, b.ModName, groups, enabled);
            switch (outcome)
            {
                case TempWrite.NotOurs: skipped.Add(new CueSkip(CueSkipKind.NotOurs, b.ModDirectory)); return;
                case TempWrite.NoneThere: return;
                case TempWrite.QueryFailed: break;   // no write was made: the warning alone
                default:
                    writes.Add(new PenumbraWrite(PenumbraWriteKind.SetOptions, coll.Id, b.ModDirectory, null, null, r)
                               { Groups = groups, Enabled = enabled, Restore = !fallback, Fallback = fallback });
                    if (r.Ok) return;
                    break;
            }
            failed.Add(b.ModDirectory);
            warnings.Add(string.Format(Strings.Cue.WriteFailedFmt, b.ModName, r.Message));
        }
        ForgetHistory();
        cued = cued.Where(c => failed.Contains(c.Mod)).ToList();   // a dance that couldn't be put back is still on
        if (failed.Count == 0) DropBaseline();
        else
        {
            foreach (var dir in baseline.Keys.Where(k => !failed.Contains(k)).ToList()) baseline.Remove(dir);
            Version++;
        }
        RefreshLive();
        return new CueResult(writes, warnings, [], skipped, false, writes.Any(w => w.Result.Ok));
    }

    /// <summary>
    /// Stop's silence removed every Cue-cumber temporary setting, so the saved settings are back: nothing to write.
    /// Removes the dance redirect, forgets the baseline and re-reads the panel's values. No IPC at all with no redirect and
    /// an empty baseline.
    /// </summary>
    public CueResult SavedSettingsBack()
    {
        var dances = DropDances();
        ForgetHistory();
        if (baseline.Count == 0) return dances;
        DropBaseline();
        RefreshLive();
        return dances;
    }

    /// <summary>Forgets the baseline without writing.</summary>
    public void DropBaseline()
    {
        ForgetHistory();
        if (baseline.Count == 0) return;
        baseline.Clear();
        Version++;
    }

    /// <summary>Re-reads the ticked mods into <see cref="Live"/> (the panel's view). No-op when nothing is ticked.</summary>
    public void RefreshLive()
    {
        var cat = catalog();
        if (cat.IsEmpty) { if (live.Enabled.Count > 0) SetLive(CueValues.Empty); return; }
        var coll = penumbra.PlayerCollection();
        if (!coll.Ok) return;
        var mods = new List<(Dictionary<(string, string), IReadOnlyList<string>>, bool, string)>();
        foreach (var m in cat.Mods)
        {
            var r = penumbra.CurrentSettings(coll.Id, m.Directory, m.Name);
            if (!r.Result.Ok) continue;
            var (v, e) = CueValues.Resolve(r.State, m);
            mods.Add((v, e, m.Directory));
        }
        SetLive(CueValues.Of(mods));
    }

    private void SetLive(CueValues next)
    {
        bool same = next.Enabled.Count == live.Enabled.Count && next.Enabled.All(kv => live.Enabled.TryGetValue(kv.Key, out bool e) && e == kv.Value)
                    && next.Values.Count == live.Values.Count
                    && next.Values.All(kv => live.Values.TryGetValue(kv.Key, out var v) && CueValues.SameOptions(v, kv.Value));
        live = next;
        if (!same) Version++;
    }

    // The character moved to another collection: its baseline there is stale and is dropped without writing.
    private void DropOtherCollections(Guid collection)
    {
        foreach (var dir in baseline.Where(kv => kv.Value.Collection != collection).Select(kv => kv.Key).ToList())
        {
            baseline.Remove(dir);
            Version++;
            if (baseline.Count == 0) ForgetHistory();
        }
    }
}
