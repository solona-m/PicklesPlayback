using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>
/// The embedded scroller effect, re-checked on every run (tools/title-vfx/check_title_avfx.py checks it against its two
/// sources at each build). The parts copied unchanged from the sources are pinned by hash: the scheduler, timelines 1-3
/// and binder from Rainbow Adventure's pickles7.avfx, and particle 39 of the Test 22 parent's night_100.avfx.
/// </summary>
public class TitleVfxAssetTests
{
    private const string ShellScheduler = "7c1ee94957566a789b6db76df7607bbb34037bbc611cdeafb6ed484df3f57ef2";
    private const string ShellClipTimelines = "2132b8077fc2aa7f745347bdf385fef359bd17190b7e494fffede621990d587d";
    private const string ShellBinder = "cd2421a05444d3e2c68327a4c29f8ef966987d715c3d8bb82bff67da1070aa02";
    private const string DonorParticleKept = "c7915c8904dd9ca403649e090cab02770d9471c72fee9da5fa9da088215e5b63";
    private const string DonorDataKept = "f621147cbbd7b8b409fc6fa96a62b3e578d3b94ee15ebe4052a1c2a89a982718";
    private const string DonorTc1Kept = "1e9d89eb73f5f043a371fdf343e04778b68204556b9cbdd5043625c10daaa6d2";
    private static readonly HashSet<string> ChangedParticleFields = ["RBDT", "Scl", "Rot", "Pos", "Col", "UvSt", "Data", "TC1"];

    private static readonly byte[] Bytes = TitleVfxAsset.Embedded();
    private static AvfxChunk Root => AvfxChunk.Read(Bytes).Single();
    private static AvfxChunk Particle => Root.One("Ptcl");
    private static JsonElement Constants => JsonDocument.Parse(File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "TitleVfx", "title-vfx.json"))).RootElement;

    [Fact] // [AC-title-scroller-8]
    public void Asset_Counts_Sc1Tl4Em1Pr1Ef0Bd1Tx1Md1()
    {
        var root = Root;
        Assert.Equal("AVFX", root.Tag);
        var counts = new[] { "ScCn", "TlCn", "EmCn", "PrCn", "EfCn", "BdCn", "TxCn", "MdCn" }.Select(t => root.One(t).Int);
        Assert.Equal(new[] { 1, 4, 1, 1, 0, 1, 1, 1 }, counts);
        foreach (var (tag, n) in new[] { ("Schd", 1), ("TmLn", 4), ("Emit", 1), ("Ptcl", 1), ("Bind", 1), ("Tex", 1), ("Modl", 1) })
            Assert.Equal(n, root.All(tag).Count);
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_SchedulerTriggersAndClipTimelinesKept()
    {
        Assert.Equal(ShellScheduler, AvfxChunk.Hash([Root.One("Schd")]));
        Assert.Equal(ShellClipTimelines, AvfxChunk.Hash(Root.All("TmLn").Skip(1)));
        var t0 = Root.All("TmLn")[0];
        Assert.Equal(1, t0.One("TICn").Int);
        var item = AvfxChunk.Read(t0.One("Item").Payload).ToDictionary(c => c.Tag, c => c.Int);
        Assert.Equal((1, 0, 0), (item["bEna"], item["BdNo"], item["EmNo"]));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_Binder_000()
    {
        var bind = Root.One("Bind");
        Assert.Equal(ShellBinder, AvfxChunk.Hash([bind]));
        var props = bind.One("PrpS");
        Assert.Equal(new[] { 0, 0, 0 }, new[] { "BPT", "BPTP", "BPID" }.Select(t => props.One(t).Int));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_ShellEqualsRainbowAdventure_ExceptListedChanges()
    {
        var root = Root.Children;
        Assert.Equal(2, root.Single(c => c.Tag == "DLST").Int);   // the donor root's light source (InGame)
        var emit = Root.One("Emit");
        Assert.Equal(-1f, emit.One("Life").One("Val").Float);
        var item = emit.One("ItPr").Children.ToDictionary(c => c.Tag, c => c);
        Assert.Equal((1, 0, 1, 1, 0), (item["bEnb"].Int, item["TgtB"].Int, item["CrTm"].Int, item["CrCn"].Int, item["bOvr"].Int));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_ParticleEqualsDonor_ExceptListedFields()
    {
        var p = Particle;
        Assert.Equal(DonorParticleKept, AvfxChunk.Hash(p.Children.Where(c => !ChangedParticleFields.Contains(c.Tag))));
        Assert.Equal(DonorDataKept, AvfxChunk.Hash(p.One("Data").Children.Where(c => c.Tag != "MdNo")));
        Assert.Equal(DonorTc1Kept, AvfxChunk.Hash(p.One("TC1").Children.Where(c => c.Tag != "TLst")));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_MdNoAndTLst_ReadAsOneByte()
    {
        var md = Particle.One("Data").One("MdNo");
        var tl = Particle.One("TC1").One("TLst");
        Assert.Equal((1, 0), (md.Payload.Length, md.Int));
        Assert.Equal((1, 0), (tl.Payload.Length, tl.Int));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_Particle_ApprovedTexturedModelMaterial_Rmt8_AddMax_RepeatUv_RgbUnassigned()
    {
        var p = Particle;
        Assert.Equal(5, p.One("PrVT").Int);    // Model
        Assert.Equal(8, p.One("RMT").Int);     // the approved draw mode
        Assert.Equal(4, p.One("RBDT").Int);    // billboard on Y
        var tc1 = p.One("TC1");
        Assert.Empty(tc1.All("TxNo"));
        var v = new[] { "bEna", "TFT", "TBUT", "TBVT", "TCCT", "TCAT" }.Select(t => tc1.One(t).Int);
        Assert.Equal(new[] { 1, 1, 0, 0, 1, 1 }, v);   // on, Add, Max, Repeat both ways
        foreach (var stage in new[] { "TC2", "TN", "TR", "TD", "TP" }) Assert.Equal(0, p.One(stage).One("bEna").Int);
        var col = p.One("Col");
        Assert.Empty(col.All("RGB"));
        var alpha = Assert.Single(col.One("A").Keys());
        Assert.Equal(Constants.GetProperty("alpha").GetSingle(), alpha.Value);
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_SteadyStateLiveParticles_IsOne()
    {
        // One creation (CrTm 1, CrCn 1, emitter CrC 1) of a particle that lives as long as the effect (life -1): no respawn.
        var emit = Root.One("Emit");
        Assert.Equal(1f, Assert.Single(emit.One("CrC").Keys()).Value);
        Assert.Equal(-1f, Particle.One("Life").One("Val").Float);
        Assert.Equal(1, emit.One("PrCn").Int);
        Assert.Equal(0, emit.One("EmCn").Int);
        Assert.Single(emit.All("ItPr"));
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_ScrollPeriodDividesLife()
    {
        // Life -1 lives as long as the effect, so the scroll's repeat never restarts mid-way.
        var scroll = Particle.One("UvSt").One("Scr").One("X");
        Assert.Equal(1, scroll.One("BvPo").Int);   // Repeat
        Assert.Equal(-1f, Particle.One("Life").One("Val").Float);
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_UvScaleMatchesConstants_ScrollLinearRepeat()
    {
        var uv = Particle.One("UvSt");
        Assert.Equal(new[] { "CUvT", "Scl", "Scr" }, uv.Children.Select(c => c.Tag));
        float scale = (float)TitleVfxTuning.VisibleWidth / TitleVfxTuning.StripWidth;
        Assert.Equal(scale, Assert.Single(uv.One("Scl").One("X").Keys()).Value);
        int frames = Constants.GetProperty("scrollFrames").GetInt32();
        Assert.Equal(new[] { ((short)0, (short)1, 0f), ((short)frames, (short)1, 1f) }, uv.One("Scr").One("X").Keys());
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_VertexLayoutPinned_CentredUv_Uv2EqualsUv1_WindingMatchesDonorModel()
    {
        var model = Root.One("Modl");
        Assert.Equal(new[] { "VDrw", "VIdx" }, model.Children.Select(c => c.Tag));
        var v = model.One("VDrw").Payload;
        Assert.Equal(4 * 36, v.Length);
        var idx = model.One("VIdx").Payload;
        Assert.Equal(new ushort[] { 0, 1, 2, 0, 2, 3 }, Enumerable.Range(0, idx.Length / 2).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(idx.AsSpan(i * 2))));
        float hx = Constants.GetProperty("panelWidth").GetSingle() / 2, hy = Constants.GetProperty("panelHeight").GetSingle() / 2;
        for (int i = 0; i < 4; i++)
        {
            var s = v.AsSpan(i * 36, 36).ToArray();
            float H(int at) => (float)BinaryPrimitives.ReadHalfLittleEndian(s.AsSpan(at));
            Assert.Equal(hx, Math.Abs(H(0)), 3);
            Assert.Equal(hy, Math.Abs(H(2)), 3);
            Assert.Equal((0f, 1f), (H(4), H(6)));
            Assert.Equal(new byte[] { 128, 128, 255, 127, 255, 128, 128, 127, 255, 255, 255, 255 }, s[8..20]);
            var uv1 = (H(20), H(22));
            Assert.Equal(0.5f, Math.Abs(uv1.Item1));
            Assert.Equal(0.5f, Math.Abs(uv1.Item2));
            Assert.Equal(uv1, (H(24), H(26)));
            Assert.Equal(uv1, (H(28), H(30)));
            Assert.Equal(uv1, (H(32), H(34)));
        }
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_CullingBoxContainsPanel()
    {
        var root = Root;
        Assert.Equal(1, root.One("bCul").Int);
        Assert.Equal(Constants.GetProperty("panelY").GetSingle(), root.One("CBPy").Float);
        float extent = Math.Max(Constants.GetProperty("panelWidth").GetSingle(), Constants.GetProperty("panelHeight").GetSingle()) / 2;
        foreach (var axis in new[] { "CBSx", "CBSy", "CBSz" }) Assert.True(root.One(axis).Float / 2 >= extent, axis);
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_Budgets_NoSteps()
    {
        var curves = new List<AvfxChunk>();
        void Walk(AvfxChunk node, int depth)
        {
            if (depth > 6) return;
            List<AvfxChunk> kids;
            try { kids = node.Children; } catch (InvalidDataException) { return; }
            if (kids.Count == 0 || kids.Any(k => k.Tag.Any(ch => !char.IsAsciiLetterOrDigit(ch)) || k.Tag.Length == 0)) return;
            if (kids.Any(k => k.Tag == "Keys")) curves.Add(node);
            foreach (var k in kids.Where(k => k.Payload.Length >= 8 && k.Tag is not ("Keys" or "VDrw" or "VIdx" or "Item" or "Trgr" or "Clip")))
                Walk(k, depth + 1);
        }
        Walk(Root, 0);
        Assert.NotEmpty(curves);
        foreach (var c in curves)
        {
            var keys = c.Keys();
            Assert.Equal(c.One("KeyC").Int, keys.Count);
            Assert.True(keys.Count <= 127);
            Assert.All(keys, k => Assert.True(k.Frame <= 15000));
            Assert.All(keys, k => Assert.NotEqual(2, (int)k.Type));   // no Step keys
        }
    }

    [Fact] // [AC-title-scroller-8]
    public void Asset_Sha256_MatchesToolsReadme()
    {
        string sha = Convert.ToHexString(SHA256.HashData(Bytes)).ToLowerInvariant();
        string readme = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "tools", "title-vfx", "README.md"));
        Assert.Contains($"`PicklesPlayback/TitleVfx/title_scroller.avfx` | {Bytes.Length:N0} | `{sha}`", readme);
    }

    [Fact] // [AC-title-scroller-8]
    public void ToolsReadme_RecordsLifecycleAndDonor()
    {
        string readme = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "tools", "title-vfx", "README.md"));
        Assert.Contains("**Lifecycle used:** confirmed from the donor", readme);
        Assert.Contains("particle 39", readme);
        Assert.Contains("DJ_Pickles_Three_Heart_Laser_Volume_Test_22.pmp", readme);
        Assert.Contains("offline parse: PASS", readme);
        foreach (var check in new[] { "VFXEditor round-trip: UNVERIFIED", "in game: UNVERIFIED", "paired viewer: UNVERIFIED" })
            Assert.Contains(check, readme);
    }

    [Fact] // [EDGE-title-scroller-35]
    public void Asset_ForId_PatchesOnlySixteenBytes_PlaceholderOnce()
    {
        const string id = "0123456789abcdef";
        var patched = TitleVfxAsset.ForId(id);
        Assert.Equal(Bytes.Length, patched.Length);
        var diff = Enumerable.Range(0, Bytes.Length).Where(i => Bytes[i] != patched[i]).ToList();
        Assert.InRange(diff.Count, 1, 16);
        Assert.True(diff[^1] - diff[0] < 16);
        string text = Encoding.ASCII.GetString(patched);
        Assert.Contains($"vfx/cuecumber/title-{id}.atex\0", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(Encoding.ASCII.GetString(Bytes), "vfx/cuecumber/title-0{16}\\.atex"));
        Assert.Throws<ArgumentException>(() => TitleVfxAsset.ForId("0123456789ABCDEF"));
        Assert.Throws<ArgumentException>(() => TitleVfxAsset.ForId("0123"));
        Assert.Throws<InvalidOperationException>(() => TitleVfxAsset.Patch(Bytes.Concat(Bytes).ToArray(), id));
        Assert.Equal(Root.One("Tex").Payload.Length, AvfxChunk.Read(patched).Single().One("Tex").Payload.Length);
    }

    [Fact] // [AC-title-scroller-8]
    public void Constants_JsonMatchesTuning_TriggerIsPickles20_SingleSource()
    {
        Assert.Equal("vfx/pickles20.avfx", TitleVfxTuning.Trigger);
        Assert.Equal(Constants.GetProperty("trigger").GetString(), TitleVfxTuning.Trigger);
        Assert.Equal("vfx/cuecumber/title-0000000000000000.atex", TitleVfxTuning.TexturePath(TitleVfxTuning.PlaceholderId));
        Assert.Equal((4096, 128, 1024), (TitleVfxTuning.StripWidth, TitleVfxTuning.StripHeight, TitleVfxTuning.VisibleWidth));
        // The build script reads the same file; nothing else in the plugin spells the trigger out.
        foreach (var f in Directory.GetFiles(PlayEmoteTests.SourceRoot(), "*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("\"vfx/pickles20.avfx\"", File.ReadAllText(f), StringComparison.Ordinal);
        Assert.Contains("title-vfx.json", File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "tools", "title-vfx", "build_title_avfx.py")));
        Assert.True(TitleVfxTuning.IsId(TitleVfxTuning.NewId()));
        Assert.NotEqual(TitleVfxTuning.NewId(), TitleVfxTuning.NewId());
    }

    [Fact] // [AC-title-scroller-4]
    public void TestStripAtex_PassesHeaderAndMipChecks()
    {
        var atex = File.ReadAllBytes(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "tools", "title-vfx", "test_strip.atex"));
        Assert.Equal(699_456, atex.Length);
        Assert.Equal(0x00800000u, BinaryPrimitives.ReadUInt32LittleEndian(atex));
        Assert.Equal(0x3431u, BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(4)));
        Assert.Equal((4096, 128, 1), (BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(8)), BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(10)),
                                      BinaryPrimitives.ReadUInt16LittleEndian(atex.AsSpan(12))));
        Assert.Equal((11, 0), ((int)atex[14], (int)atex[15]));
        Assert.Equal(new uint[] { 0, 1, 2 }, Enumerable.Range(0, 3).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(16 + i * 4))));
        int w = 4096, h = 128;
        uint offset = 80;
        for (int i = 0; i < 13; i++)
        {
            uint got = BinaryPrimitives.ReadUInt32LittleEndian(atex.AsSpan(28 + i * 4));
            if (i >= 11) { Assert.Equal(0u, got); continue; }
            Assert.Equal(offset, got);
            offset += (uint)(Math.Max(4, w) * Math.Max(4, h));
            w = Math.Max(1, w / 2);
            h = Math.Max(1, h / 2);
        }
        Assert.Equal((uint)atex.Length, offset);
    }
}
