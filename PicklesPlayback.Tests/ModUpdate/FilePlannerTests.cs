using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

public class FilePlannerTests
{
    private sealed class Case
    {
        public JsonObject Meta = V1().Meta;
        public Dictionary<string, byte[]> Base = V1().Files;
        public Dictionary<string, byte[]> Up = V1().Files;
        public Dictionary<string, byte[]> Disk = V1().Files;
        public List<Dictionary<string, byte[]>> Older = [];

        public UpdatePlan Plan(Dictionary<string, (string Sha, long Size)>? rebased = null)
        {
            var baseFiles = Base.ToDictionary(f => ModPaths.Norm(f.Key), f => Sha(f.Value));
            var known = new Dictionary<string, HashSet<string>>();
            foreach (var set in Older.Append(Base).Append(Up))
                foreach (var (p, d) in set)
                    (known.TryGetValue(ModPaths.Norm(p), out var s) ? s : known[ModPaths.Norm(p)] = []).Add(Sha(d));
            var files = Up.Select(f => new ManifestFile(f.Key, Sha(f.Value), f.Value.Length)).ToList();
            var up = new Manifest(2, "6.46", Ident, "DJ Test Mod", "", new string('a', 64), 1, files);
            var disk = Disk.ToDictionary(f => ModPaths.Norm(f.Key), f => (f.Key, Sha(f.Value)));
            return FilePlanner.Plan(baseFiles, known, up, disk, Meta, rebased);
        }
    }

    [Fact] // [AC-dj-mod-autoupdate-6]
    public void UpdatesAddsDeletesUnmodified()
    {
        var c = new Case();
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        c.Up.Remove("venue/off.avfx");
        FindOption(c.Meta, "Venue", "Off")["Files"] = new JsonObject();
        c.Up["venue/new.avfx"] = B("new");
        FindOption(c.Meta, "Venue", "Nebula")["Files"]!["vfx/new.avfx"] = "venue/new.avfx";
        var p = c.Plan();
        Assert.Equal(["venue/nebula.avfx", "venue/new.avfx"], p.Writes.Select(w => w.Path).Order().ToList());
        Assert.Equal(["venue/off.avfx"], p.Deletes.Select(d => d.Path).ToList());
    }

    [Fact] // [AC-dj-mod-autoupdate-6]
    public void KeepsUserModifiedAndReports()
    {
        var c = new Case();
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        c.Disk["venue/nebula.avfx"] = B("my nebula");
        var p = c.Plan();
        Assert.Empty(p.Writes);
        Assert.Contains(p.Kept, k => k.Path == "venue/nebula.avfx");
    }

    [Fact] // [AC-dj-mod-autoupdate-5]
    public void NeverTouchesUnlistedFiles()
    {
        var c = new Case();
        c.Disk["songs/mine.scd"] = B("song");
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        var p = c.Plan();
        Assert.DoesNotContain(p.Writes, w => w.Path == "songs/mine.scd");
        Assert.DoesNotContain(p.Deletes, d => d.Path == "songs/mine.scd");
    }

    [Fact] // [AC-dj-mod-autoupdate-5] [EDGE-dj-mod-autoupdate-45]
    public void FilesOfDeletedOptionNotDownloaded()
    {
        var c = new Case();
        // the player deleted Aurora (merged meta has no Aurora) and its files
        var opts = Find(c.Meta, "Venue")["Options"]!.AsArray();
        opts.RemoveAt(1);
        c.Disk.Remove("venue/aurora.avfx");
        c.Disk.Remove("venue/aurora.tex");
        c.Up["venue/aurora.avfx"] = B("aurora 2");
        Assert.DoesNotContain(c.Plan().Writes, w => w.Path.StartsWith("venue/aurora", StringComparison.Ordinal));
    }

    [Fact] // [AC-dj-mod-autoupdate-6] [EDGE-dj-mod-autoupdate-52]
    public void OlderPublishedShaIsHealed()
    {
        var c = new Case();
        var older = V1().Files;
        older["venue/nebula.avfx"] = B("nebula 0");
        c.Older.Add(older);
        c.Disk["venue/nebula.avfx"] = B("nebula 0");   // left at an older release
        var p = c.Plan();
        Assert.Contains(p.Writes, w => w.Path == "venue/nebula.avfx");
        Assert.Equal(1, p.Repaired);
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void KeptPictureNearChangedFilesWarns()
    {
        var c = new Case();
        c.Disk["venue/aurora.tex"] = B("my aurora picture");
        c.Up["venue/aurora.avfx"] = B("aurora 2");
        Assert.Contains(c.Plan().PictureWarnings, w => w.Path == "venue/aurora.tex");
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void KeptKnownPictureFileWarns()
    {
        var c = new Case();
        c.Disk["common/4/eq55.atex"] = B("mine");
        c.Up["common/4/eq55.atex"] = B("pickles' new table picture");
        var w = Assert.Single(c.Plan().PictureWarnings);
        Assert.Equal("table", w.Panel);
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void EditedPictureNotAnnouncedWhenReleaseLeavesItAlone()
    {
        var c = new Case();
        c.Disk["common/4/eq55.atex"] = B("mine");
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        var p = c.Plan();
        Assert.Empty(p.PictureWarnings);
        Assert.Empty(p.Kept);
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void KeptUnrelatedFileNoWarning()
    {
        var c = new Case();
        c.Disk["lights/spots.avfx"] = B("my spots");
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        Assert.Empty(c.Plan().PictureWarnings);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-5]
    public void UpstreamDeleteOfModifiedFileKeeps()
    {
        var c = new Case();
        c.Up.Remove("venue/off.avfx");
        FindOption(c.Meta, "Venue", "Off")["Files"] = new JsonObject();
        c.Disk["venue/off.avfx"] = B("my off");
        var p = c.Plan();
        Assert.Empty(p.Deletes);
        Assert.Contains(p.Kept, k => k.Path == "venue/off.avfx" && k.PicklesRemoved);
        Assert.Contains(p.PictureWarnings, w => w.Path == "venue/off.avfx");   // her moved/removed art: the player's copy stays behind
    }

    [Fact] // [EDGE-dj-mod-autoupdate-6]
    public void UpstreamDeleteStillReferencedKeeps()
    {
        var c = new Case();
        c.Up.Remove("venue/off.avfx");   // removed upstream, but the merged meta (player's option) still uses it
        Assert.Empty(c.Plan().Deletes);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-7]
    public void UpstreamAddOverUserFileKeepsUser()
    {
        var c = new Case();
        c.Disk["venue/new.avfx"] = B("player's file");
        c.Up["venue/new.avfx"] = B("pickles' file");
        FindOption(c.Meta, "Venue", "Nebula")["Files"]!["vfx/new.avfx"] = "venue/new.avfx";
        var p = c.Plan();
        Assert.DoesNotContain(p.Writes, w => w.Path == "venue/new.avfx");
        Assert.Contains(p.Kept, k => k.Path == "venue/new.avfx");
    }

    [Fact] // [EDGE-dj-mod-autoupdate-33]
    public void MissingReferencedFileRestored()
    {
        var c = new Case();
        c.Disk.Remove("lights/lasers.avfx");
        var p = c.Plan();
        Assert.Contains(p.Writes, w => w.Path == "lights/lasers.avfx");
        Assert.Equal(1, p.Repaired);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-34]
    public void CaseAndSlashNormalised()
    {
        var c = new Case();
        var d = c.Disk["venue/nebula.avfx"];
        c.Disk.Remove("venue/nebula.avfx");
        c.Disk["Venue\\Nebula.AVFX"] = d;
        Assert.True(c.Plan().Empty);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-51]
    public void UnsafeLocalFilesValueIgnored()
    {
        var c = new Case();
        FindOption(c.Meta, "Venue", "Nebula")["Files"]!["vfx/x.avfx"] = "../../outside.avfx";
        var p = c.Plan();
        Assert.DoesNotContain(p.Writes, w => w.Path.Contains("..", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-56]
    public void DefaultDataFilesReferenced()
    {
        var c = new Case();
        c.Up["common/shared.avfx"] = B("shared");
        c.Meta["DefaultData"]!["Files"]!["vfx/shared.avfx"] = "common/shared.avfx";
        c.Disk["common/shared.avfx"] = B("shared");
        c.Base["common/shared.avfx"] = B("shared");
        c.Disk.Remove("common/shared.avfx");
        Assert.Contains(c.Plan().Writes, w => w.Path == "common/shared.avfx");
    }

    [Fact] // [EDGE-update-parallel-download-1]
    public void SameContentAtSeveralPaths_DownloadedOnce()
    {
        var c = new Case();
        c.Up["wings/a.avfx"] = c.Up["wings/b.avfx"] = c.Up["wings/c.avfx"] = B("same wing");
        var p = c.Plan();
        Assert.Equal(["wings/a.avfx", "wings/b.avfx", "wings/c.avfx"], p.Writes.Select(w => w.Path).Order());
        // parallel downloads of one object would write the same .part file
        Assert.Equal((Sha(B("same wing")), (long)B("same wing").Length), Assert.Single(p.Downloads));
    }

    [Fact] // [AC-booth-realign-1]
    public void RebasedFileIsWrittenNotKeptNorDownloaded()
    {
        var c = new Case();
        c.Up["venue/nebula.avfx"] = B("nebula 2");
        c.Up["venue/aurora.avfx"] = B("aurora 2");
        c.Disk["venue/nebula.avfx"] = B("the player's");
        c.Disk["venue/aurora.avfx"] = B("right already");
        var plain = c.Plan();
        Assert.Equal(["venue/aurora.avfx", "venue/nebula.avfx"], plain.Modified.Select(m => m.Key).Order());
        Assert.Equal(2, plain.Kept.Count);
        Assert.Equal(0, plain.Rebased);
        var p = c.Plan(new Dictionary<string, (string, long)> { ["venue/nebula.avfx"] = (Sha(B("made here")), 9), ["venue/aurora.avfx"] = (Sha(B("right already")), 13) });
        var w = Assert.Single(p.Writes);
        Assert.Equal(new FileWrite("venue/nebula.avfx", Sha(B("made here")), 9, Sha(B("the player's")), Generated: true), w);
        Assert.Empty(p.Downloads);
        Assert.Empty(p.Kept);
        Assert.Equal(1, p.Rebased);
    }
}
