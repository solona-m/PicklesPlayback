using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate.Booth;

namespace PicklesPlayback.ModUpdate.Wings;

/// <summary>A dance file to change: its path key, its path and what is in it now.</summary>
public sealed record OldWingFile(string Key, string Path, string Sha, long Size);

/// <summary>A dance the player added that still has the old wings, and the files a removal changes. Not <paramref name="Fixable"/>: it stays as it is.</summary>
public sealed record OldWingDance(string Name, IReadOnlyList<OldWingFile> Files, bool Fixable);

/// <summary>What <see cref="OldWingsStep.Look"/> found. No <paramref name="Dances"/>: it couldn't look, and <paramref name="Problem"/> says why.</summary>
internal sealed record OldWingsLook(IReadOnlyList<OldWingDance>? Dances, UpdateProblem Problem = UpdateProblem.None);

/// <summary>What <see cref="OldWingsStep.Make"/> could do; <paramref name="Problem"/> says why a dance is left out.</summary>
internal sealed record OldWingsMade(IReadOnlyList<OldWingDance> Dances, IReadOnlyList<FileWrite> Writes, UpdateProblem Problem, long NeedBytes = 0);

/// <summary>
/// Dances the player added before the wings moved to a shared timeline (docs/adr/0005): finds them and, when asked, makes
/// copies without the old wing event for the updater to put in. It changes nothing in the mod itself.
/// </summary>
internal sealed partial class OldWingsStep(ModUpdaterHost host, string modFolder, string identifier, ObjectStore objects)
{
    private IReadOnlySet<string> djEffects = new HashSet<string>();

    [GeneratedRegex(@"^chara/human/c\d{4}/animation/a\d{4}/bt_common/emote/dance_male_(loop|start)\.pap$")]
    private static partial Regex StepDance();

    /// <summary>Cue-cumber's copies of the dances it changed. Nothing ever clears them: they may be the player's only ones.</summary>
    public string OriginalsFolder => Path.Combine(host.StateDirectory, "old-dances", identifier);

    /// <summary>The player's own options that replace the Step Dance.</summary>
    public static IEnumerable<JsonObject> Dances(JsonObject meta, IReadOnlySet<string> releaseOptions) =>
        MetaIndex.Groups(meta).SelectMany(MetaIndex.Options).Where(o => !releaseOptions.Contains(MetaIndex.Id(o)) && StepFiles(o).Any());

    private static IEnumerable<(string Game, string File)> Files(JsonObject option) =>
        (option["Files"] as JsonObject ?? []).Select(f => (ModPaths.Norm(f.Key), MetaIndex.Text(f.Value))).Where(f => f.Item2.Length > 0);

    private static IEnumerable<string> StepFiles(JsonObject option) => Files(option).Where(f => StepDance().IsMatch(f.Game)).Select(f => f.File);

    /// <summary>Every dance with the old wings; empty when this release has no shared ones.</summary>
    public OldWingsLook Look(JsonObject meta, IReadOnlySet<string> releaseOptions, Manifest release, IReadOnlyDictionary<string, HashSet<string>> known,
                             IReadOnlyDictionary<string, (string Path, string Sha)> disk, CancellationToken ct)
    {
        if (!host.BuiltInChannels.Keys.Contains(identifier, StringComparer.OrdinalIgnoreCase)) return new OldWingsLook([]);   // not DJ Pickles
        try
        {
            var found = new List<(JsonObject Option, List<string> Firing, bool Fixable)>();
            foreach (var option in Dances(meta, releaseOptions))
            {
                var firing = new List<string>();
                bool fixable = true;
                foreach (var key in StepFiles(option).Select(ModPaths.Norm).Distinct())
                {
                    ct.ThrowIfCancellationRequested();
                    if (!disk.TryGetValue(key, out var file)) { fixable = false; continue; }
                    try
                    {
                        if (!TmbWings.FiresWings(Timeline(file.Path))) continue;
                        firing.Add(key);
                        fixable &= !release.ByKey.ContainsKey(key) && !(known.TryGetValue(key, out var shas) && shas.Contains(file.Sha));
                    }
                    catch (Exception e) when (IsBadFile(e)) { fixable = false; }
                }
                if (firing.Count > 0) found.Add((option, firing, fixable));
            }
            if (found.Count == 0) return new OldWingsLook([]);
            if (!WingSupport.Shared(meta, disk.ContainsKey, out var problem))
            {
                if (problem.Length > 0) host.Log.Info($"[Pickles] Old wings: {found.Count} dance(s) left as they are, {problem}.");
                return new OldWingsLook([]);
            }

            djEffects = Vote(meta, release, disk, ct);
            var uses = Uses(meta);
            return new OldWingsLook(found.Select(f =>
            {
                ct.ThrowIfCancellationRequested();
                var files = f.Fixable ? f.Firing.Select(k => Check(k, f.Option, uses, disk)).ToList() : [];
                bool all = f.Fixable && files.All(x => x != null);
                return new OldWingDance(MetaIndex.Text(f.Option["Name"]), all ? files.OfType<OldWingFile>().ToList() : [], all);
            }).ToList());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            var problem = UpdateProblems.From(e);
            host.Log.Info($"[Pickles] Old wings: couldn't look at the dances ({problem}).");
            return new OldWingsLook(null, problem);
        }
    }

    /// <summary>A scanned file's timeline. The scan leaves out junctions, so reading by its path stays in the mod.</summary>
    private TmbTimeline Timeline(string path) => new(PapFile.ReadTimeline(Path.Combine(modFolder, path)));

    /// <summary>What can be wrong with one file, as opposed to a disk that doesn't answer.</summary>
    private static bool IsBadFile(Exception e) => e is WingFormatException or UpdateException or ArgumentException or IndexOutOfRangeException;

    /// <summary>The effects of the DJ block, by the release's own dances here. The same for old and new releases, wings aside.</summary>
    private HashSet<string> Vote(JsonObject meta, Manifest release, IReadOnlyDictionary<string, (string Path, string Sha)> disk, CancellationToken ct)
    {
        var dances = new List<TmbTimeline>();
        var loops = MetaMerge.FilesEntries(meta).Where(f => ModPaths.Norm(f.Game) is var game && StepDance().IsMatch(game) && game.EndsWith("_loop.pap", StringComparison.Ordinal));
        foreach (var key in loops.Select(f => ModPaths.Norm(f.File)).Distinct())
        {
            ct.ThrowIfCancellationRequested();
            if (!disk.TryGetValue(key, out var file) || !release.ByKey.TryGetValue(key, out var own) || own.Sha256 != file.Sha) continue;
            try
            {
                var t = Timeline(file.Path);
                if (!t.BrokenPaths().Any()) dances.Add(t);
            }
            catch (Exception e) when (IsBadFile(e)) { }
        }
        return TmbWings.DjEffects(dances);
    }

    /// <summary>Each file and who uses it: the option (null for the default data and anything unusual) and as what.</summary>
    private static ILookup<string, (JsonObject? Option, string Game)> Uses(JsonObject meta)
    {
        var all = MetaIndex.Groups(meta).SelectMany(MetaIndex.Options).Select(o => (Option: (JsonObject?)o, Source: o))
            .Concat(MetaIndex.Groups(meta).SelectMany(g => (g["Containers"] as JsonArray ?? []).OfType<JsonObject>()).Select(c => (Option: (JsonObject?)null, Source: c)));
        if (meta["DefaultData"] is JsonObject dd) all = all.Append((null, dd));
        return all.SelectMany(x => Files(x.Option ?? x.Source).Select(f => (Key: ModPaths.Norm(f.File), x.Option, f.Game)))
                  .ToLookup(x => x.Key, x => (x.Option, x.Game));
    }

    /// <summary>The file, when it is this dance's alone and the wings come out of it cleanly; else null.</summary>
    private OldWingFile? Check(string key, JsonObject option, ILookup<string, (JsonObject? Option, string Game)> uses, IReadOnlyDictionary<string, (string Path, string Sha)> disk)
    {
        if (!uses[key].All(u => ReferenceEquals(u.Option, option) && StepDance().IsMatch(u.Game))) return null;
        try
        {
            byte[] now = File.ReadAllBytes(ModPaths.ResolveInside(modFolder, disk[key].Path));
            Without(now);
            return new OldWingFile(key, disk[key].Path, disk[key].Sha, now.Length);
        }
        catch (Exception e) when (IsBadFile(e)) { return null; }
    }

    private byte[] Without(byte[] pap)
    {
        var file = PapFile.Parse(pap);
        return file.WithTimeline(TmbWings.Strip(file.Timeline, djEffects));
    }

    /// <summary>
    /// After <see cref="Look"/>: the dances without their old wings, in the object store, with the originals put aside. A
    /// dance comes whole or not at all. The caller holds the store's lock.
    /// </summary>
    public OldWingsMade Make(IReadOnlyList<OldWingDance> dances, CancellationToken ct)
    {
        long need = 2 * dances.Sum(d => d.Files.Sum(f => f.Size)) + BoothStep.SpareBytes;
        if (host.FreeBytes(host.StateDirectory) is long free && free < need) return new OldWingsMade([], [], UpdateProblem.DiskFull, need);
        var done = new List<OldWingDance>();
        var writes = new List<FileWrite>();
        var problem = UpdateProblem.None;
        foreach (var dance in dances)
        {
            try
            {
                var made = new List<FileWrite>();
                foreach (var f in dance.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    byte[] now = File.ReadAllBytes(ModPaths.ResolveInside(modFolder, f.Path));
                    if (UpdateFormats.Sha256(now) != f.Sha) throw new UpdateException(UpdateProblem.Failed, "changed since the scan");
                    byte[] clean = Without(now);
                    Keep(f, now);
                    made.Add(new FileWrite(f.Path, objects.Put(clean), clean.Length, f.Sha, Generated: true));
                }
                writes.AddRange(made);
                done.Add(dance);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException || IsBadFile(e))
            {
                problem = UpdateProblems.From(e);
                host.Log.Info($"[Pickles] Old wings: a dance couldn't be prepared ({problem}).");
            }
        }
        return new OldWingsMade(done, writes, problem);
    }

    private void Keep(OldWingFile f, byte[] content)
    {
        string to = Path.Combine(OriginalsFolder, f.Sha[..8], f.Path.Replace('/', '\\'));
        if (File.Exists(to) && Fingerprinter.HashFile(to) == f.Sha) return;
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        File.WriteAllBytes(to + ".part", content);
        if (Fingerprinter.HashFile(to + ".part") != f.Sha) throw new IOException("the copy differs");
        File.Move(to + ".part", to, overwrite: true);
    }
}
