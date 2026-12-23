using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Booth;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.BoothFixtures;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Booth;

/// <summary>Which files are recognised and what is asked of the server, one check at a time.</summary>
public class BoothRebaserTests
{
    private sealed class Rig : IDisposable
    {
        public readonly string Temp = Path.Combine(Path.GetTempPath(), "cu-booth-" + Guid.NewGuid().ToString("N"));
        public readonly FakePublisher Publisher = new();
        public readonly FakeUpdateSource Source;
        public readonly ObjectStore Objects;
        public DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        public readonly HashSet<string> Keep = new();
        public readonly Dictionary<string, byte[]> Disk = new();
        public bool AtlasOnDisk = true, AtlasMapped = true;
        public string? Record;   // state.json text
        public int Clears;
        private readonly Dictionary<string, byte[][]> versions = new();

        public Rig()
        {
            Source = new FakeUpdateSource(Publisher);
            Objects = new ObjectStore(Path.Combine(Temp, "objects")) { BeforeClear = () => { Clears++; return true; } };
        }

        public string Laptop => Path.Combine(Temp, "textures", "Mod", "laptop-feed");
        public string CopyOf(byte[] b) => Path.Combine(Laptop, "pristine", Sha(b).ToUpperInvariant() + ".avfx");

        /// <summary>A file with its published versions, oldest first; the last is the target.</summary>
        public Rig Add(string key, byte[] disk, params byte[][] published)
        {
            Disk[key] = disk;
            versions[key] = published;
            foreach (var p in published) Publisher.Files[UpdateFormats.ObjectRef(Sha(p))] = p;
            return this;
        }

        public Rig Row(string key, byte[] original, byte[] applied, byte[]? prior = null)
        {
            var root = Record == null ? new System.Text.Json.Nodes.JsonObject { ["Files"] = new System.Text.Json.Nodes.JsonArray() } : System.Text.Json.Nodes.JsonNode.Parse(Record)!.AsObject();
            root["Files"]!.AsArray().Add(new System.Text.Json.Nodes.JsonObject
            {
                ["Relative"] = key.Replace('/', '\\'), ["OriginalSha"] = Sha(original).ToUpperInvariant(), ["AppliedSha"] = Sha(applied).ToUpperInvariant(),
                ["PriorSha"] = prior == null ? null : Sha(prior).ToUpperInvariant(),
            });
            Record = root.ToJsonString();
            return this;
        }

        public (BoothSelection Selection, BoothResult Result, List<string> Requests) Check(CancellationToken ct = default)
        {
            Source.Requests.Clear();
            var disk = new Dictionary<string, (string, string)>();
            foreach (var (k, b) in Disk)
            {
                var p = Path.Combine(Temp, "mod", k);
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                System.IO.File.WriteAllBytes(p, b);
                disk[k] = (k, Sha(b));
            }
            if (Record != null)
            {
                Directory.CreateDirectory(Laptop);
                System.IO.File.WriteAllText(Path.Combine(Laptop, "state.json"), Record);
            }
            var meta = Meta("1", Group("G", "Single", 0, Option("O")));
            var files = FindOption(meta, "G", "O")["Files"]!;
            foreach (var (atlas, rel) in new[] { (LaptopAtlas, "ppe-v6-atlas/l.atex"), (ScreenAtlas, "ppe-v6-atlas/s.atex") })
            {
                if (AtlasMapped) files[atlas] = rel;
                if (AtlasOnDisk) disk[rel] = (rel, new string('a', 64));
            }
            int n = versions.Values.Max(v => v.Length);
            var releases = Enumerable.Range(0, n).Select(i => new Manifest(i + 1, "v" + i, Ident, "M", "", new string('b', 64), 1,
                versions.Select(v => (v.Key, File: v.Value[Math.Max(0, i - (n - v.Value.Length))])).Select(v => new ManifestFile(v.Key, Sha(v.File), v.File.Length)).ToList())).ToList();
            var modified = versions.Select(v => new ModifiedFile(v.Key, Sha(Disk[v.Key]), releases[^1].ByKey[v.Key])).ToList();
            var store = BoothStore.Load(Path.Combine(Temp, "state"), Ident);   // from disk each time, as after a restart
            var editor = new EditorBoothState(Path.Combine(Temp, "textures"), "Mod");
            var rebaser = new BoothRebaser(Path.Combine(Temp, "mod"), Objects, store, editor, () => Now, _ => { });
            var selection = rebaser.Select(modified, releases, editor.Read(), meta, disk, ct);
            try { return (selection, rebaser.Run(selection, Source, Keep, ct).GetAwaiter().GetResult(), [.. Source.Requests]); }
            finally { store.Save(); }
        }

        public void Dispose()
        {
            try { Directory.Delete(Temp, true); } catch (IOException) { }
        }
    }

    private static byte[] Old(string name) => Effect("old", "stock", name);
    private static byte[] New(string name) => Effect("new", "stock", name);
    private static byte[] Made(string name) => Effect("old", "animated", name);
    private static byte[] Odd(byte salt) => Mutate(Made(Desk), r => r.SetInt("Ver", salt));
    private static byte[] OtherScreen(string name) => Mutate(New(name), r => ShiftVertices(ModelOf(r, Particle(r, "custom_screen")), 20, 0.25));

    public static TheoryData<string, int, bool> Outcomes => new()
    {
        { "current", 0, false }, { "refused", 1, false }, { "unknown", 1, false }, { "stock unavailable", 1, false }, { "not tried", 5, false }, { "not ours", 0, false },
        { "missing atlas", 1, false }, { "one version", 0, false }, { "hidden, no record", 0, false },
        { "current", 0, true }, { "refused", 1, true }, { "unknown", 1, true }, { "stock unavailable", 1, true }, { "unpublished original", 1, true }, { "missing atlas", 1, true },
    };

    [Theory] // [AC-booth-realign-3]
    [MemberData(nameof(Outcomes))]
    public void SecondCheckRequestsNothing(string outcome, int review, bool record)
    {
        using var rig = new Rig();
        byte[] made = Made(Desk), original = Old(Desk);
        switch (outcome)
        {
            case "current": original = New(Desk); rig.Add("d.avfx", made = Effect("new", "animated", Desk), Old(Desk), New(Desk)); break;
            case "refused": rig.Add("d.avfx", made, Old(Desk), OtherScreen(Desk)); break;
            case "unknown": rig.Add("d.avfx", made = Odd(1), Old(Desk), New(Desk)); break;
            case "stock unavailable": rig.Add("d.avfx", made, Old(Desk), New(Desk)); rig.Publisher.Files.Remove(UpdateFormats.ObjectRef(Sha(Old(Desk)))); break;
            case "not tried": for (byte i = 1; i <= 5; i++) rig.Add($"d{i}.avfx", Odd(i), Old(Desk), New(Desk)); break;
            case "not ours": rig.Add("d.avfx", B("the player's own"), Old(Desk), New(Desk)); break;
            case "missing atlas": rig.Add("d.avfx", made, Old(Desk), New(Desk)); rig.AtlasOnDisk = false; break;
            case "one version": rig.Add("d.avfx", made, Old(Desk)); break;
            case "hidden, no record": rig.Add("d.avfx", Effect("old", "hidden", Display), Old(Display), New(Display)); break;
            case "unpublished original": original = B("from before the first release"); rig.Add("d.avfx", made, Old(Desk), New(Desk)); break;
        }
        if (record) rig.Row("d.avfx", original, made);
        var first = rig.Check();
        Assert.Equal(review, first.Result.Review);
        Assert.Empty(first.Result.Repairs);
        var second = rig.Check();
        Assert.Empty(second.Requests);
        Assert.Equal(review, second.Result.Review);
        Assert.Empty(second.Result.Repairs);
        Assert.Equal(outcome == "current", second.Result.Files.ContainsKey("d.avfx"));
        Assert.Equal(record, Directory.Exists(rig.Laptop));
        Assert.False(Directory.Exists(Path.Combine(rig.Laptop, "pristine")));
    }

    [Fact] // [EDGE-booth-realign-6]
    public void HiddenOnlyNeedsAnEntry()
    {
        using var rig = new Rig().Add("d.avfx", Effect("old", "hidden", Display), Old(Display), New(Display));
        Assert.Empty(rig.Check().Selection.Candidates);
        rig.Row("d.avfx", Old(Display), Effect("old", "hidden", Display));
        var r = rig.Check().Result;
        Assert.Equal(Sha(Effect("new", "hidden", Display)), r.Files["d.avfx"].Sha);
        Assert.Equal(("Hidden", null, null), (r.Repairs[0].Edit.LaptopMode, r.Repairs[0].Edit.LaptopGen, r.Repairs[0].Edit.ScreenGen));
    }

    [Theory] // [EDGE-booth-realign-8]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void MissingAtlasIsReviewed(bool mapped, bool onDisk)
    {
        using var rig = new Rig { AtlasMapped = mapped, AtlasOnDisk = onDisk }.Add("d.avfx", Made(Desk), Old(Desk), New(Desk));
        var (_, result, requests) = rig.Check();
        Assert.Equal((1, 0), (result.Review, result.Repairs.Count));
        Assert.Empty(requests);
        (rig.AtlasMapped, rig.AtlasOnDisk) = (true, true);
        Assert.Single(rig.Check().Result.Repairs);   // not remembered: put right, it is repaired at the next check
    }

    [Fact] // [EDGE-booth-realign-9]
    public void SingleVersionPathIsSkipped()
    {
        using var rig = new Rig().Add("street.avfx", Made(Both), Old(Both)).Add("d.avfx", Made(Desk), Old(Desk), New(Desk));
        var (selection, result, _) = rig.Check();
        Assert.Equal("d.avfx", Assert.Single(selection.Candidates).File.Key);
        Assert.Equal(0, result.Review);
        Assert.False(result.Files.ContainsKey("street.avfx"));
    }

    [Fact] // [EDGE-booth-realign-13]
    public void DamagedCleanCopyIsNotTrusted()
    {
        using var rig = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", Old(Desk), Made(Desk));
        Directory.CreateDirectory(Path.GetDirectoryName(rig.CopyOf(Old(Desk)))!);
        System.IO.File.WriteAllBytes(rig.CopyOf(Old(Desk)), B("damaged"));
        var (_, result, requests) = rig.Check();
        Assert.Contains(UpdateFormats.ObjectRef(Sha(Old(Desk))), requests);
        Assert.Equal(Sha(Effect("new", "animated", Desk)), result.Files["d.avfx"].Sha);
        Assert.Equal(New(Desk), System.IO.File.ReadAllBytes(rig.CopyOf(New(Desk))));
        // a whole one saves the download
        using var whole = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", Old(Desk), Made(Desk));
        Directory.CreateDirectory(Path.GetDirectoryName(whole.CopyOf(Old(Desk)))!);
        System.IO.File.WriteAllBytes(whole.CopyOf(Old(Desk)), Old(Desk));
        Assert.Equal([UpdateFormats.ObjectRef(Sha(New(Desk)))], whole.Check().Requests);
    }

    [Fact] // [EDGE-booth-realign-14]
    public void UnpublishedOriginalIsReviewed()
    {
        using var rig = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", B("V6.45's desk"), Made(Desk));
        var (_, result, requests) = rig.Check();
        Assert.Equal((1, 0), (result.Review, result.Repairs.Count));
        Assert.Empty(requests);
        // the same when the editor was stopped before it replaced the file
        using var stopped = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", B("V6.45's desk"), B("generation 5"), prior: Made(Desk));
        var second = stopped.Check();
        Assert.Equal(1, second.Result.Review);
        Assert.Empty(second.Requests);
    }

    [Theory] // [EDGE-booth-realign-15]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void BadStockObjectAffectsOneFile(bool target, bool missing)
    {
        using var rig = new Rig().Add("a.avfx", Made(Desk), Old(Desk), New(Desk)).Add("b.avfx", Made(Both), Old(Both), New(Both))
            .Row("a.avfx", Old(Desk), Made(Desk)).Row("b.avfx", Old(Both), Made(Both));
        string bad = UpdateFormats.ObjectRef(Sha(target ? New(Desk) : Old(Desk)));
        rig.Source.Tamper = (r, b) => r != bad ? b : missing ? throw new HttpRequestException("404", null, System.Net.HttpStatusCode.NotFound) : B("not it");
        var first = rig.Check().Result;
        Assert.Equal(["b.avfx"], first.Files.Keys);
        Assert.Equal(1, first.Review);
        rig.Source.Tamper = (_, b) => b;   // mended on the server
        Assert.Empty(rig.Check().Result.Repairs.Where(r => r.Edit.Key == "a.avfx"));
        rig.Now += BoothRebaser.RetryAfter;
        Assert.Contains(rig.Check().Result.Repairs, r => r.Edit.Key == "a.avfx");
    }

    [Fact] // [EDGE-booth-realign-18]
    public void CleanCopyFailureStopsBeforeMoreDownloads()
    {
        using var rig = new Rig().Add("a.avfx", Made(Desk), Old(Desk), New(Desk)).Add("b.avfx", Made(Both), Old(Both), New(Both))
            .Add("c.avfx", Made(Display), Old(Display), New(Display))
            .Row("a.avfx", Old(Desk), Made(Desk)).Row("b.avfx", Old(Both), Made(Both));
        Directory.CreateDirectory(rig.Laptop);
        System.IO.File.WriteAllText(Path.Combine(rig.Laptop, "pristine"), "a file where the folder should be");
        var (_, result, requests) = rig.Check();
        Assert.Equal(["c.avfx"], result.Files.Keys);   // the one without a record needs no clean copy
        Assert.DoesNotContain(requests, r => new[] { Desk, Both }.Any(n => r == UpdateFormats.ObjectRef(Sha(Old(n))) || r == UpdateFormats.ObjectRef(Sha(New(n)))));
        Assert.Equal(2, result.Review);
        System.IO.File.Delete(Path.Combine(rig.Laptop, "pristine"));
        Assert.Equal(3, rig.Check().Result.Repairs.Count);
    }

    [Fact] // [EDGE-booth-realign-28]
    public void StopsAfterThreeUnknownAndContinuesLater()
    {
        using var rig = new Rig();
        for (byte i = 1; i <= 7; i++) rig.Add($"d{i}.avfx", Odd(i), Old(Desk), New(Desk));
        byte[] gone = Mutate(Old(Desk), r => r.SetInt("Ver", 99));
        rig.Add("a.avfx", Mutate(Made(Desk), r => r.SetInt("Ver", 98)), gone, New(Desk));   // first in order, and its stock isn't there
        rig.Publisher.Files.Remove(UpdateFormats.ObjectRef(Sha(gone)));
        Dictionary<string, BoothVerdict> Verdicts() => System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(Path.Combine(rig.Temp, "state", Ident, "booth.json")))
            .RootElement.GetProperty("Findings").EnumerateObject().ToDictionary(p => p.Name, p => (BoothVerdict)p.Value.GetProperty("Verdict").GetInt32());

        Assert.Equal(8, rig.Check().Result.Review);
        var v = Verdicts();
        Assert.Equal(BoothVerdict.StockUnavailable, v["a.avfx"]);
        Assert.All(new[] { "d1", "d2", "d3" }, d => Assert.Equal(BoothVerdict.Unknown, v[d + ".avfx"]));
        Assert.All(new[] { "d4", "d5", "d6", "d7" }, d => Assert.Equal(BoothVerdict.NotTried, v[d + ".avfx"]));
        rig.Now += BoothRebaser.RetryAfter;
        Assert.Equal(8, rig.Check().Result.Review);
        Assert.Equal(BoothVerdict.Unknown, Verdicts()["d6.avfx"]);
        Assert.Equal(BoothVerdict.NotTried, Verdicts()["d7.avfx"]);

        // one that is recognised, refused or not, says these are the editor's: all are tried
        using var other = new Rig().Add("a.avfx", Made(Desk), Old(Desk), OtherScreen(Desk));
        for (byte i = 1; i <= 5; i++) other.Add($"d{i}.avfx", Odd(i), Old(Desk), New(Desk));
        other.Check();
        Assert.DoesNotContain("\"Verdict\":4", System.IO.File.ReadAllText(Path.Combine(other.Temp, "state", Ident, "booth.json")));
    }

    [Fact] // [EDGE-booth-realign-29]
    public void CancelStopsBetweenFiles()
    {
        using var rig = new Rig().Add("a.avfx", Made(Desk), Old(Desk), New(Desk)).Add("b.avfx", Made(Both), Old(Both), New(Both))
            .Row("a.avfx", Old(Desk), Made(Desk)).Row("b.avfx", Old(Both), Made(Both));
        using var cts = new CancellationTokenSource();
        rig.Source.Tamper = (r, b) => { if (r == UpdateFormats.ObjectRef(Sha(New(Desk)))) cts.Cancel(); return b; };   // unloaded while the first file is made
        Assert.ThrowsAny<OperationCanceledException>(() => rig.Check(cts.Token));
        Assert.DoesNotContain(UpdateFormats.ObjectRef(Sha(Old(Both))), rig.Source.Requests);
        Assert.False(Directory.Exists(Path.Combine(rig.Laptop, "pristine")));
    }

    [Fact] // [EDGE-booth-realign-31]
    public void DropsOnlyWhatItFetched()
    {
        using var rig = new Rig().Add("a.avfx", Made(Desk), Old(Desk), New(Desk)).Add("b.avfx", Made(Both), Old(Both), OtherScreen(Both));
        string tried = rig.Objects.Put(B("an effect being tried"));
        rig.Objects.Put(Old(Desk));                 // was there before
        rig.Keep.Add(Sha(OtherScreen(Both)));       // the update writes it too
        rig.Check();
        bool Has(byte[] b) => System.IO.File.Exists(rig.Objects.PathOf(Sha(b)));
        Assert.True(System.IO.File.Exists(rig.Objects.PathOf(tried)));
        Assert.True(Has(Old(Desk)) && Has(New(Desk)) && Has(Effect("new", "animated", Desk)) && Has(OtherScreen(Both)));
        Assert.False(Has(Old(Both)));               // fetched for the look only
        Assert.True(rig.Objects.Has(Sha(New(Desk)), New(Desk).Length));
        Assert.True(rig.Objects.Has(Sha(OtherScreen(Both)), OtherScreen(Both).Length));
        Assert.Equal(0, rig.Clears);
    }

    [Fact] // [EDGE-booth-realign-31]
    public void NobodyElseSeesAFileFetchedForTheLook()
    {
        using var rig = new Rig().Add("a.avfx", Made(Desk), Old(Desk), New(Desk));
        bool? seen = null;
        rig.Source.Tamper = (r, b) =>
        {   // the older desk is in the store while the target is fetched
            if (r == UpdateFormats.ObjectRef(Sha(New(Desk))) && System.IO.File.Exists(rig.Objects.PathOf(Sha(Old(Desk))))) seen = rig.Objects.Has(Sha(Old(Desk)), Old(Desk).Length);
            return b;
        };
        rig.Row("a.avfx", Old(Desk), Made(Desk)).Check();
        Assert.Equal(false, seen);
    }

    [Fact] // [EDGE-booth-realign-24]
    public void ChangedRecordOriginalIsCheckedAgain()
    {
        using var rig = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk));
        rig.Publisher.Files.Remove(UpdateFormats.ObjectRef(Sha(Old(Desk))));
        Assert.Equal(1, rig.Check().Result.Review);
        rig.Publisher.Files[UpdateFormats.ObjectRef(Sha(Old(Desk)))] = Old(Desk);
        Assert.Empty(rig.Check().Selection.Candidates);
        rig.Row("d.avfx", Old(Desk), Made(Desk));
        Assert.Single(rig.Check().Result.Repairs);          // stored without a record: not used once there is one
        rig.Record = null;
        System.IO.File.Delete(Path.Combine(rig.Laptop, "state.json"));
        Assert.Single(rig.Check().Selection.Candidates);    // and the reverse
    }

    [Fact] // [AC-booth-realign-1]
    public void PriorShaMatchIsRepairedLikeAppliedSha()
    {
        // the editor was stopped before it wrote generation 5; the file still plays generation 2
        using var rig = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", Old(Desk), B("generation 5"), prior: Made(Desk));
        var repair = Assert.Single(rig.Check().Result.Repairs);
        Assert.Equal(2, repair.Edit.ScreenGen);
        Assert.Equal(Sha(Old(Desk)), repair.RecordOriginal);
    }

    [Fact] // [EDGE-booth-realign-23]
    public void RecordNamingTheTargetIsNotBelievedForThePriorFile()
    {
        // undone after a crash: the old booth is back, under a record that already names the new one
        using var rig = new Rig().Add("d.avfx", Made(Desk), Old(Desk), New(Desk)).Row("d.avfx", New(Desk), Effect("new", "animated", Desk), prior: Made(Desk));
        var repair = Assert.Single(rig.Check().Result.Repairs);
        Assert.Equal((Sha(Effect("new", "animated", Desk)), Sha(New(Desk))), (repair.Edit.GeneratedSha, repair.RecordOriginal));

        // and one that really is on the new booth is right as it is
        using var right = new Rig().Add("d.avfx", Effect("new", "animated", Desk), Old(Desk), New(Desk)).Row("d.avfx", New(Desk), B("generation 5"), prior: Effect("new", "animated", Desk));
        var (_, result, _) = right.Check();
        Assert.Empty(result.Repairs);
        Assert.Equal(0, result.Review);
        Assert.True(result.Files.ContainsKey("d.avfx"));
        Assert.Empty(right.Check().Requests);
    }
}
