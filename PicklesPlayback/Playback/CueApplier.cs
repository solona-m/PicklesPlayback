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

public enum CueSkipKind { ReadFailed, ModOff, Change, NotOurs, Companion, MusicUnread, MusicSong, EffectsNotReady, EffectsFailed, EffectsOtherDance, NotMoved, KeepsOwnPlace, KeepsBoothPlace }

/// <summary>Something a cue apply or a restore didn't do, for the change log (which words it).</summary>
/// <param name="Companion">For <see cref="CueSkipKind.Companion"/>: the choice <paramref name="Group"/> needs that wasn't set as asked.</param>
internal sealed record CueSkip(CueSkipKind Kind, string Mod, string? Group = null, CueProblem Problem = CueProblem.None, int Code = 0,
                               OptionCompanion? Companion = null, CompanionProblem CompanionProblem = default, string? Other = null)
{
    /// <summary><see cref="CueSkipKind.NotMoved"/>: why; null: its moved copy isn't ready yet.</summary>
    public MoveOutcome? Move { get; init; }
}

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
/// <param name="danceCopy">A dance file's copy with the DJ mod's effects by mod and source; null: not ready yet (<see cref="DanceCopyStore"/>).</param>
internal sealed class CueApplier(IPenumbraControl penumbra, Func<CueModCatalog> catalog, Func<string?>? modRoot = null,
                                 Func<string, bool>? isDanceLoop = null, Func<string, string, IReadOnlyList<string>?>? danceMusic = null,
                                 Func<string, string, DanceCopy?>? danceCopy = null)
{
    private const int MaxMusicPaths = 32;

    /// <summary>The last redirect: its dance files, its music paths that play the song, and all of it as Penumbra has it.</summary>
    private sealed record Mapping(Guid Collection, IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Music, IReadOnlyDictionary<string, string> All)
    {
        public static readonly Mapping None = new(Guid.Empty, new Dictionary<string, string>(), Array.Empty<string>(), new Dictionary<string, string>());
    }

    private Mapping mapped = Mapping.None;
    private bool? placeTold;   // the change log said that a dance keeps its place although a venue's booth came (true) or went (false)

    /// <summary>The cued dances' own music paths that play the song's file now. A jump maps them to its cut as well.</summary>
    public IReadOnlyList<string> MusicPaths => penumbra.HasDanceRedirect ? mapped.Music : Array.Empty<string>();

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
    /// <paramref name="emoteMayRun"/>: where this allows it (<see cref="CueResult.Refreshable"/>), the dance emote runs again in place of a redraw.
    /// </summary>
    public CueResult Apply(QueueModel queue, Guid entryId, Song? song = null, bool emoteMayRun = false)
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
        var (redirected, otherDance, unmapped) = RedirectDances(coll.Id, cat, song, wrote, danceChanged, emoteMayRun && wrote && refreshable, writes, warnings, skipped);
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
        bool dance = Mapped(null).Files.Count > 0, changed = RemoveRedirect(writes, warnings);
        return writes.Count == 0 ? CueResult.None : new CueResult(writes, warnings, [], [], changed && dance, changed);
    }

    /// <summary>
    /// Makes the cued dances' files win where another mod's always-on dance would (docs/design/dances-and-vfx.md, "Which
    /// dance wins"), their own music play the song, and the DJ mod's effects show on them. Changed: Penumbra's map did.
    /// OtherDance: its dance files did. Unmapped: the losses that remain (no usable file, or refused).
    /// </summary>
    /// <param name="danceChanged">The settings written so far start the dance's loop again.</param>
    /// <param name="emoteInstead">...by running the emote, with no redraw, as long as this leaves the map as it is.</param>
    private (bool Changed, bool OtherDance, IReadOnlyList<DanceLoss> Unmapped) RedirectDances(Guid collection, CueModCatalog cat, Song? song, bool settingsWritten, bool danceChanged, bool emoteInstead,
                                                                                              List<PenumbraWrite> writes, List<string> warnings, List<CueSkip> skipped)
    {
        var none = new Dictionary<string, string>();
        var losses = DanceOverride.Losses(CuedDances.ToList(), cat, live, dir => priorities.GetValueOrDefault(dir));
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var unmapped = new List<DanceLoss>();
        var last = Mapped(collection);
        var before = last.Files;
        var loops = OwnLoops(cat);
        var music = OwnMusic(loops, cat, song, skipped);
        string? root = losses.Count > 0 || loops.Count > 0 ? modRoot?.Invoke() : null;
        // A dance has one file for up to 18 races, and each check looks at every folder above it.
        var resolved = new Dictionary<(string Mod, string Source), string?>(DanceMusicStore.KeyComparer);
        string? Resolve(string mod, string source) => string.IsNullOrEmpty(root) ? null
            : resolved.TryGetValue((mod, source), out string? known) ? known
            : resolved[(mod, source)] = SongSource.TryResolve(root, mod, source, out string full) && File.Exists(full) ? full : null;
        foreach (var l in losses)
            if (l.Source != null && Resolve(l.Mod, l.Source) is { } file) map[l.Path] = file;
            else unmapped.Add(l);
        string? songFile = null;
        if (music.Count > 0 && (string.IsNullOrEmpty(root) || SongSource.PickSource(song!.SongFiles) is not { } source
                                || !SongSource.TryResolve(root, song.Key.ModDirectory, source, out songFile) || !File.Exists(songFile)))
        {
            foreach (string mod in music.Values.Distinct(StringComparer.Ordinal)) skipped.Add(new CueSkip(CueSkipKind.MusicSong, mod));
            music.Clear();
        }
        var sounds = music.Keys.ToDictionary(path => path, _ => songFile!, StringComparer.Ordinal);
        bool wentAway = false;
        // Another file would need a redraw, which starts the song again: then a dance stays where it stands.
        bool restarts = danceChanged && !(emoteInstead && sounds.Count == 0);
        var atBooth = new HashSet<string>(StringComparer.Ordinal);
        var effects = string.IsNullOrEmpty(root) ? none : Effects(loops, map, losses, before, Resolve, settingsWritten, restarts, Uncover, atBooth, skipped);

        // What Penumbra refuses is tried again with less: the effects go first, then the music. The dance itself matters most.
        SeekRedirectOutcome? outcome = null;
        IReadOnlyDictionary<string, string>? tried = null;
        foreach (var (copies, songs) in new[] { (effects, sounds), (none, sounds), (none, none) })
        {
            var files = All(copies, songs);
            if (files.Count == 0 || tried != null && Same(tried, files)) continue;
            tried = files;
            outcome = Set(copies, songs);
            if (outcome is not (SeekRedirectOutcome.AddFailed or SeekRedirectOutcome.AddFailedAfterRemove)) break;
        }
        if (outcome == null) RemoveRedirect(writes, warnings);   // nothing to map
        else if (outcome is SeekRedirectOutcome.AddFailed or SeekRedirectOutcome.AddFailedAfterRemove || outcome == SeekRedirectOutcome.RemoveFailed && wentAway) mapped = Mapping.None;
        bool changed = !Same(last.All, Mapped(collection).All), other = !Same(before, Mapped(collection).Files);
        bool stands = outcome is null or SeekRedirectOutcome.Set or SeekRedirectOutcome.Unchanged;   // else: a loss is helped only where its file is mapped
        return (changed || wentAway, other, stands ? unmapped : losses.Where(l => !map.TryGetValue(l.Path, out string? file) || Mapped(collection).Files.GetValueOrDefault(l.Path) != file).ToList());

        Dictionary<string, string> All(IReadOnlyDictionary<string, string> copies, IReadOnlyDictionary<string, string> songs)
        {
            var all = new Dictionary<string, string>(map, StringComparer.Ordinal);
            foreach (var (path, file) in copies.Concat(songs)) all[path] = file;
            return all;
        }

        // The last song's map goes, so Penumbra tells whose file a dance path really has: today's map without the effects.
        bool Uncover()
        {
            if (All(none, sounds).Count > 0) return Set(none, sounds) is SeekRedirectOutcome.Set or SeekRedirectOutcome.Unchanged;
            return !penumbra.HasDanceRedirect || RemoveRedirect(writes, warnings);
        }

        SeekRedirectOutcome Set(IReadOnlyDictionary<string, string> copies, IReadOnlyDictionary<string, string> songs)
        {
            var files = All(copies, songs);
            var r = penumbra.SetDanceRedirect(collection, files);
            wentAway |= r.Outcome == SeekRedirectOutcome.AddFailedAfterRemove;
            if (r.Outcome is SeekRedirectOutcome.Set or SeekRedirectOutcome.Unchanged)
                mapped = new Mapping(collection, files.Where(f => !songs.ContainsKey(f.Key)).ToDictionary(StringComparer.Ordinal), songs.Keys.ToList(), files);
            if (r.Outcome == SeekRedirectOutcome.Unchanged) return r.Outcome;
            writes.Add(new PenumbraWrite(PenumbraWriteKind.SetDanceRedirect, collection, "", null, null, r.Result) { PlaysSong = songs.Count > 0, ShowsEffects = copies.Count > 0, MovesDance = copies.Values.Any(atBooth.Contains) });
            if (r.Outcome == SeekRedirectOutcome.RemoveFailed && penumbra.HasDanceRedirect && !warnings.Contains(StaysOn(r.Result))) warnings.Add(StaysOn(r.Result));   // the last dance's
            return r.Outcome;
        }
    }

    /// <summary>
    /// The copies to map, by path, while an effect of the DJ mod is on: only where the cued dance's own file is what plays, or another
    /// dance would come on. A copy stays while its dance does, also when the effects go off: taking it away restarts the song.
    /// </summary>
    /// <param name="won">The dance paths this apply maps because the dance would lose them.</param>
    /// <param name="settingsWritten">This apply changed a mod's options, so who has a path may have changed too.</param>
    /// <param name="restarts">The dance's loop starts again whatever this maps, so it may take another place.</param>
    /// <param name="atBooth">Gets the files that stand at a venue's booth.</param>
    /// <param name="uncover">Takes the last song's map off; false: refused.</param>
    private Dictionary<string, string> Effects(IReadOnlyList<(string Mod, string Path, string Source)> loops, IReadOnlyDictionary<string, string> won, IReadOnlyList<DanceLoss> losses,
                                               IReadOnlyDictionary<string, string> before, Func<string, string, string?> resolve, bool settingsWritten, bool restarts, Func<bool> uncover,
                                               HashSet<string> atBooth, List<CueSkip> skipped)
    {
        var effects = new Dictionary<string, string>(StringComparer.Ordinal);
        bool? told = placeTold;
        placeTold = null;
        if (danceCopy == null) return effects;
        var wanted = loops.Select(l => (l.Mod, l.Path, l.Source, Copy: danceCopy(l.Mod, l.Source))).Where(l => l.Copy is null or { Failed: true } or { File: not null }).ToList();
        if (wanted.Count == 0) return effects;
        bool on = DjEffects.Slots.Any(IsOn);
        if (!on) wanted.RemoveAll(l => l.Copy == null || !before.TryGetValue(l.Path, out string? now) || !l.Copy.Is(now));

        void Skip(string mod, CueSkipKind why)
        {
            var skip = new CueSkip(why, mod);
            if (on && !skipped.Contains(skip)) skipped.Add(skip);
        }
        var ready = new List<(string Mod, string Path, string Own, DanceCopy Copy)>();
        foreach (var l in wanted)
            if (l.Copy == null) Skip(l.Mod, CueSkipKind.EffectsNotReady);
            else if (l.Copy.Failed || resolve(l.Mod, l.Source) is not { } own) Skip(l.Mod, CueSkipKind.EffectsFailed);
            else ready.Add((l.Mod, l.Path, own, l.Copy));

        // A path of the last map answers with that map: known only if it was this dance's and nothing changed since.
        bool Known((string Mod, string Path, string Own, DanceCopy Copy) l) => won.ContainsKey(l.Path)
            || before.TryGetValue(l.Path, out string? now) && !settingsWritten && (l.Copy.Is(now) || SameFile(now, l.Own));
        if (ready.Any(l => before.ContainsKey(l.Path) && !Known(l)) && !uncover()) return effects;
        bool venue = on && ready.Count > 0 && IsOn(DjEffects.Booth);
        foreach (var l in ready)
        {
            bool ours = Known(l) || losses.All(x => x.Path != l.Path) && penumbra.ResolvePlayerPath(l.Path) is { } plays && (SameFile(plays, l.Own) || l.Copy.Is(plays));
            string? now = before.GetValueOrDefault(l.Path);
            bool bare = l.Copy.WithoutWings != null && DjEffects.IsStepDance(l.Path)
                && (IsOn(DjEffects.StepDanceTimeline) || now != null && l.Copy.IsWithoutWings(now) && !IsOn(DjEffects.Wings));
            string At(bool booth) => l.Copy.Pick(booth, bare) is { } f && (!booth || File.Exists(f)) ? f : l.Copy.Pick(false, bare)!;
            // The place is chosen when a dance starts. One that goes on keeps it: another file would start it again, and the song.
            bool goesOn = !restarts && now != null && l.Copy.Is(now);
            string file = At(goesOn ? l.Copy.IsMoved(now!) : venue);
            if (goesOn && !SameFile(file, now!)) (goesOn, file) = (false, At(venue));   // with or without the wings: it starts again anyway
            if (!ours) Skip(l.Mod, CueSkipKind.EffectsOtherDance);
            else if (!File.Exists(file)) Skip(l.Mod, CueSkipKind.EffectsFailed);
            else
            {
                effects[l.Path] = file;
                bool moved = l.Copy.IsMoved(file);
                if (moved) atBooth.Add(file);
                if (goesOn && !SameFile(file, At(venue)))
                {
                    placeTold = venue;
                    if (told != venue) Once(new CueSkip(venue ? CueSkipKind.KeepsOwnPlace : CueSkipKind.KeepsBoothPlace, l.Mod));
                }
                else if (!goesOn && venue && !moved && l.Copy.Move?.Outcome != MoveOutcome.StandsRight)
                    Once(new CueSkip(CueSkipKind.NotMoved, l.Mod) { Move = l.Copy.Move is { Outcome: not MoveOutcome.Moved } m ? m.Outcome : null });
            }
        }
        return effects;

        void Once(CueSkip skip) { if (!skipped.Any(s => s.Kind == skip.Kind && s.Mod == skip.Mod)) skipped.Add(skip); }
    }

    private bool IsOn(string path) => penumbra.ResolvePlayerPath(path) is { Length: > 0 } file && !SameFile(file, path);

    private static bool SameFile(string a, string b) => string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    // The emote loops of the cued Single dances in force, by game path. Newest first: a loop a newer dance replaces doesn't play.
    private List<(string Mod, string Path, string Source)> OwnLoops(CueModCatalog cat)
    {
        var loops = new List<(string, string, string)>();
        if (isDanceLoop == null) return loops;
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in CuedDances)
            if (cat.Find(c.Mod, c.Group) is { Type: GroupType.Single } g)
                loops.AddRange(c.Options.Select(g.Option).OfType<CueOption>().SelectMany(o => DanceMusic.LoopFiles(o, isDanceLoop))
                                .Where(f => owned.Add(f.Key)).Select(f => (c.Mod, f.Key, f.Value)));
        return loops;
    }

    // The music paths of those loops, each with its mod.
    private Dictionary<string, string> OwnMusic(IReadOnlyList<(string Mod, string Path, string Source)> loops, CueModCatalog cat, Song? song, List<CueSkip> skipped)
    {
        var music = new Dictionary<string, string>(StringComparer.Ordinal);
        if (song == null || danceMusic == null) return music;
        foreach (var (mod, source) in loops.Select(l => (l.Mod, l.Source)).Distinct(DanceMusicStore.KeyComparer))
        {
            if (danceMusic(mod, source) is not { } own)
            {
                var unread = new CueSkip(CueSkipKind.MusicUnread, mod);
                if (!skipped.Contains(unread)) skipped.Add(unread);
                continue;
            }
            // A path the song itself brings plays the song already.
            if (own.Any(p => song.GamePaths.Contains(p, StringComparer.OrdinalIgnoreCase))) continue;
            if (music.Count < MaxMusicPaths && DanceMusic.Pick(own, cat.Mod(mod)!) is { } path) music.TryAdd(path, mod);
        }
        return music;
    }

    // The dance files Penumbra has mapped now, in this collection (null: any). It forgets them at a restart, so this does too.
    private Mapping Mapped(Guid? collection) => penumbra.HasDanceRedirect && (collection == null || collection == mapped.Collection) ? mapped : Mapping.None;

    private static bool Same(IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b) =>
        a.Count == b.Count && a.All(f => b.TryGetValue(f.Key, out string? p) && p == f.Value);

    private static string StaysOn(IpcResult r) => string.Format(Strings.Cue.DanceCleanupFailedFmt, r.Message);

    private bool RemoveRedirect(List<PenumbraWrite> writes, List<string> warnings)
    {
        if (!penumbra.HasDanceRedirect) return false;
        var r = penumbra.RemoveDanceRedirects();
        writes.Add(new PenumbraWrite(PenumbraWriteKind.RemoveDanceRedirect, Guid.Empty, "", null, null, r));
        if (!r.Ok) warnings.Add(StaysOn(r));
        else mapped = Mapping.None;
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
