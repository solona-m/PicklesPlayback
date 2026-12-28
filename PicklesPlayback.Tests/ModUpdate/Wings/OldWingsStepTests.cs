using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;
using static PicklesPlayback.Tests.Support.WingMod;
using W = PicklesPlayback.Tests.Support.WingFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Wings;

/// <summary>Which of the player's dances a check offers to change, and which it leaves (docs/adr/0005).</summary>
public class OldWingsStepTests
{
    private static IReadOnlyList<OldWingDance> Look(UpdateEnv env)
    {
        env.Run(1);
        Assert.True(env.Updater.Status.Phase == UpdatePhase.UpToDate, OldWingsUpdateTests.Why(env));
        return env.Updater.Status.OldWings ?? [];
    }

    private static void OnlyGoodIsFixable(IReadOnlyList<OldWingDance> dances, bool badListed = true)
    {
        Assert.Equal(["Good"], dances.Where(d => d.Fixable).Select(d => d.Name));
        Assert.Equal(badListed ? ["Bad"] : [], dances.Where(d => !d.Fixable).Select(d => d.Name));
    }

    private static UpdateEnv WithGood(Action<JsonObject, Dictionary<string, byte[]>> add) => Install(add: (m, f) =>
    {
        add(m, f);
        AddDance(m, f, "Good", File("good/loop.pap", W.Old()));
    });

    [Theory] // [EDGE-old-dance-wings-4]
    [InlineData("truncated")]
    [InlineData("wrong version")]
    [InlineData("oversized timeline")]
    [InlineData("bad pointer")]
    [InlineData("not a pap")]
    public void CorruptPap_NextToAGoodDance(string kind)
    {
        byte[] bad = W.Old();
        if (kind == "truncated") bad = bad[..^40];
        if (kind == "wrong version") bad[4] = 9;
        if (kind == "oversized timeline") bad = [.. bad, .. new byte[PapFile.MaxTimeline]];
        if (kind == "not a pap") bad = B("hello");
        if (kind == "bad pointer")
        {
            int start = BitConverter.ToInt32(bad, 0x16);
            var t = new TmbTimeline(PapFile.Parse(bad).Timeline);
            foreach (var e in t.Entries.Where(e => e.Magic == "TMTR")) BitConverter.GetBytes(int.MaxValue).CopyTo(bad, start + e.Body + 4);
        }
        using var env = WithGood((m, f) => AddDance(m, f, "Bad", File("bad/loop.pap", bad), File("bad/other.pap", W.Old(), OtherRace)));
        OnlyGoodIsFixable(Look(env));
    }

    [Theory] // [EDGE-old-dance-wings-4] [EDGE-old-dance-wings-9]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnUnreadableOrMissingFile_NotListed(bool missing)
    {
        using var env = WithGood((m, f) =>
        {
            AddDance(m, f, "Bad", File("bad/loop.pap", W.Old()[..^40]));
            if (missing) f.Remove("bad/loop.pap");
        });
        OnlyGoodIsFixable(Look(env), badListed: false);
    }

    [Fact] // [EDGE-old-dance-wings-25]
    public void PathOver400Characters_ListedAsKept()
    {
        string path = string.Join('/', Enumerable.Repeat(new string('d', 100), 4)) + "/loop.pap";
        using var env = WithGood((m, f) => AddDance(m, f, "Bad", File(path, W.Old())));
        OnlyGoodIsFixable(Look(env));
    }

    [Theory] // [EDGE-old-dance-wings-6]
    [InlineData("another option")]
    [InlineData("the default data")]
    [InlineData("another emote")]
    public void SharedFile_Left(string user)
    {
        using var env = WithGood((m, f) =>
        {
            AddDance(m, f, "Bad", File("bad/loop.pap", W.Old()));
            const string other = "chara/human/c0101/animation/a0001/bt_common/emote/wave.pap";
            if (user == "another option") FindOption(m, "Venue", "Off")["Files"]![other] = "bad\\loop.pap";
            else if (user == "the default data") m["DefaultData"]!["Files"]![other] = "bad/LOOP.pap";
            else FindOption(m, MyGroup, "Bad")["Files"]![other] = "bad/loop.pap";
        });
        OnlyGoodIsFixable(Look(env));
    }

    [Fact] // [EDGE-old-dance-wings-7]
    public void OneFileManyBodies_ListedOnce()
    {
        byte[] old = W.Old();
        using var env = Install(add: (m, f) => AddDance(m, f, "Mine", File("mine/loop.pap", old), File("mine\\LOOP.pap", old, OtherRace), (W.Start(Race), "mine/loop.pap", old)));
        Assert.Equal("mine/loop.pap", Assert.Single(Assert.Single(Look(env)).Files).Key);
    }

    [Fact] // [EDGE-old-dance-wings-8]
    public void PicklesFileInPlayersOption_NotFixable()
    {
        byte[] published = W.Old("vfx/theirs.avfx");
        using var env = WithGood((m, f) => AddDance(m, f, "Bad", File("dances/old/loop.pap", published)));
        var (meta, files) = Release(shared: false);
        files["dances/old/loop.pap"] = published;
        env.Publisher.Publish(meta, files);      // as an older release: the newest is put back below
        env.Publisher.WriteChannel(1);
        env.Run(1);
        var dances = env.Updater.Status.OldWings!;
        OnlyGoodIsFixable(dances);
    }

    [Theory] // [EDGE-old-dance-wings-9]
    [InlineData("missing")]
    [InlineData("outside")]
    [InlineData("junction")]
    public void MissingOutsideOrJunction_Left(string kind)
    {
        string path = kind == "outside" ? "../outside/loop.pap" : "linked/loop.pap";
        using var env = WithGood((m, f) =>
        {
            AddDance(m, f, "Bad", File("bad/loop.pap", W.Old()));
            FindOption(m, MyGroup, "Bad")["Files"]![W.Loop(OtherRace)] = path;
        });
        string outside = Path.Combine(env.Root, "outside");
        Directory.CreateDirectory(outside);
        System.IO.File.WriteAllBytes(Path.Combine(outside, "loop.pap"), W.Old());
        if (kind == "junction")
        {
            using var mk = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(env.ModFolder, "linked")}\" \"{outside}\"") { CreateNoWindow = true, UseShellExecute = false })!;
            mk.WaitForExit();
            Assert.True(Directory.Exists(Path.Combine(env.ModFolder, "linked")));
        }
        OnlyGoodIsFixable(Look(env));
        if (kind == "junction") Directory.Delete(Path.Combine(env.ModFolder, "linked"));
    }

    [Fact] // [EDGE-old-dance-wings-14]
    public void NoReleaseDance_NothingFixable()
    {
        using var env = new UpdateEnv();
        env.BuiltIn[Ident] = UpdateEnv.Link;
        (JsonObject, Dictionary<string, byte[]>) Without()
        {
            var (m, f) = Release();
            foreach (var o in Find(m, PublishedGroup)["Options"]!.AsArray()) o!["Files"] = new JsonObject();
            foreach (var k in f.Keys.Where(k => k.EndsWith(".pap")).ToList()) f.Remove(k);
            return (m, f);
        }
        var (meta, files) = Without();
        env.Publisher.Publish(meta, files);
        (meta, files) = Without();
        AddDance(meta, files, "Mine", File("mine/loop.pap", W.Old()));
        env.Install(meta, files);
        Assert.False(Assert.Single(Look(env)).Fixable);
    }

    [Theory] // [EDGE-old-dance-wings-25]
    [InlineData("bad~1/loop.pap")]
    [InlineData(" bad/loop.pap")]
    public void PathStagingRefuses_ListedAsKept(string path)
    {
        using var env = WithGood((m, f) => AddDance(m, f, "Bad", File(path, W.Old())));
        OnlyGoodIsFixable(Look(env));
        env.Updater.RemoveOldWings();
        env.Run(2);
        Assert.Equal(W.Old(), env.ReadFile(path));
        Assert.Equal(W.Clean(), env.ReadFile("good/loop.pap"));
    }
}
