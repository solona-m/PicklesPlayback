using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

internal static class BrowseFixtures
{
    public static string TempDir()
    {
        var d = Path.Combine(Path.GetTempPath(), "cu-fx-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    public static byte[] CatalogueBytes(string version = "6.586", int count = 1) => Encoding.UTF8.GetBytes(new JsonObject
    {
        ["schema"] = 1, ["kind"] = CatalogueFormat.Kind, ["version"] = version,
        ["source"] = new JsonObject { ["identifier"] = UpdateFixtures.Ident },
        ["effects"] = new JsonArray(Enumerable.Range(0, count).Select(i => (JsonNode)new JsonObject
        {
            ["optionId"] = $"e6183464-954e-5233-a444-1c7c60a9961{i}", ["optionName"] = "Back " + i, ["groupId"] = "11111111-1111-1111-1111-111111111111",
            ["groupName"] = "v6 Back", ["contentHash"] = new string('a', 64), ["optionIndex"] = i + 1, ["creator"] = "Pickles",
            ["package"] = $"packages/{version}/e6183464-954e-5233-a444-1c7c60a9961{i}.zip", ["packageSha256"] = new string('a', 64), ["packageSize"] = 10,
        }).ToArray()),
    }.ToJsonString());
}

public class CatalogueClientTests : IDisposable
{
    private readonly string dir = BrowseFixtures.TempDir();
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    [Fact] // [EDGE-effect-browser-1]
    public async Task Offline_UsesCache_NoCache_Fails()
    {
        var pub = new FakePublisher();
        var site = new FakeUpdateSource(pub);
        pub.Files[CatalogueClient.Path] = BrowseFixtures.CatalogueBytes();
        var client = new CatalogueClient(dir);
        var fresh = await client.Load(site, CancellationToken.None);
        Assert.False(fresh.Offline);
        Assert.Single(fresh.Catalogue!.Effects);

        // a bad copy never replaces the good one
        pub.Files[CatalogueClient.Path] = Encoding.UTF8.GetBytes("{\"schema\":9}");
        var bad = await client.Load(site, CancellationToken.None, force: true);
        Assert.True(bad.Offline);
        Assert.Equal(UpdateProblem.BadManifest, bad.Problem);
        Assert.Single(bad.Catalogue!.Effects);

        site.FailWith = _ => new HttpRequestException("offline");
        var offline = await client.Load(site, CancellationToken.None, force: true);
        Assert.True(offline.Offline);
        Assert.Equal(UpdateProblem.Network, offline.Problem);
        Assert.NotNull(offline.Catalogue);

        var none = await new CatalogueClient(Path.Combine(dir, "empty")).Load(site, CancellationToken.None);
        Assert.Null(none.Catalogue);
        Assert.False(none.Offline);
        Assert.Equal(UpdateProblem.Network, none.Problem);
    }
}

public class PreviewCacheTests : IDisposable
{
    private readonly string dir = BrowseFixtures.TempDir();
    public void Dispose() { try { Directory.Delete(dir, true); } catch (IOException) { } }

    private const string Option = "e6183464-954e-5233-a444-1c7c60a99610";

    private static string Published(byte[] data, string kind = "still") =>
        $"previews/files/{Option}/{UpdateFormats.Sha256(data)[..16]}.{kind}.jpg";

    [Fact] // [EDGE-effect-browser-4]
    public async Task ShaOrPrefixMismatch_Discarded_NotRetried()
    {
        var pub = new FakePublisher();
        var site = new FakeUpdateSource(pub);
        var good = new byte[] { 1, 2, 3 };
        string path = Published(good);
        pub.Files[path] = new byte[] { 9, 9, 9 };   // the name's prefix doesn't match the bytes
        var cache = new PreviewCache(dir);
        cache.UseVersion("6.586");
        Assert.Null(await cache.Get(site, path, null, 100, CancellationToken.None));
        pub.Files[path] = good;
        Assert.Null(await cache.Get(site, path, null, 100, CancellationToken.None));   // not asked for again this session
        Assert.Single(site.Requests, path);

        // the prefix matches but the catalogue's sha doesn't
        var other = new byte[] { 4, 5, 6 };
        string p2 = Published(other);
        pub.Files[p2] = other;
        Assert.Null(await cache.Get(site, p2, new string('0', 64), 100, CancellationToken.None));
        Assert.False(File.Exists(cache.LocalPath(p2)));

        var third = new byte[] { 7, 8 };
        string p3 = Published(third);
        pub.Files[p3] = third;
        var local = await cache.Get(site, p3, UpdateFormats.Sha256(third), 100, CancellationToken.None);
        Assert.Equal(third, File.ReadAllBytes(local!));
        await cache.Get(site, p3, UpdateFormats.Sha256(third), 100, CancellationToken.None);
        Assert.Single(site.Requests, p3);   // cached
    }

    [Fact] // [EDGE-effect-browser-33]
    public async Task OverCapDeletesOldest_VersionChangeClears()
    {
        var pub = new FakePublisher();
        var site = new FakeUpdateSource(pub);
        var cache = new PreviewCache(dir);
        cache.UseVersion("6.586");
        var data = new byte[] { 1 };
        string p = Published(data);
        pub.Files[p] = data;
        var local = (await cache.Get(site, p, null, 100, CancellationToken.None))!;
        Assert.True(File.Exists(local));
        cache.UseVersion("6.586");
        Assert.True(File.Exists(local));
        cache.UseVersion("6.587");
        Assert.False(File.Exists(local));

        // over its cap: refused and not stored
        var big = new byte[200];
        string pb = Published(big);
        pub.Files[pb] = big;
        Assert.Null(await cache.Get(site, pb, null, 100, CancellationToken.None));
        Assert.False(File.Exists(cache.LocalPath(pb)));
    }
}

public class InstalledEffectsTests
{
    private static Dictionary<string, EffectRecord> Recorded(params string[] ids) =>
        ids.ToDictionary(id => id, id => new EffectRecord(EffectRecord.Done, EffectRecord.Add, EffectRecord.KindEffect, false, EffectWorld.Venue, "6.586", [], new Dictionary<string, string>()),
                         StringComparer.OrdinalIgnoreCase);

    [Fact] // [AC-effect-browser-2]
    public void FullModAllPresent_SlimOnlyPresent_EditedStillInstalled_FilesMissingFlagged()
    {
        using var env = new EffectEnv();
        var w = env.World;
        // the full release: everything there, none recorded → part of the mod
        var full = InstalledEffects.Classify(env.Catalogue, w.Release, _ => true, Recorded(), "6.586", EventCopyState.Clean);
        Assert.All(full.Values, i => Assert.Equal(EffectState.PartOfMod, i.State));
        Assert.All(full.Values, i => Assert.False(i.CanAdd || i.CanUninstall));
        // the slim copy: neither present, both can be added
        var slim = InstalledEffects.Classify(env.Catalogue, w.Slim, _ => true, Recorded(), "6.586", EventCopyState.Clean);
        Assert.All(slim.Values, i => Assert.Equal(EffectState.NotInstalled, i.State));
        Assert.All(slim.Values, i => Assert.True(i.CanAdd));
        // added here: installed and can come out, even with an edited option name
        var edited = (JsonObject)w.Release.DeepClone();
        var venue = MetaIndex.Find(edited, EffectWorld.Venue)!;
        foreach (var o in MetaIndex.Options(venue).Where(o => MetaIndex.Id(o) == EffectWorld.Aurora)) o["Name"] = "My Aurora";
        var added = InstalledEffects.Classify(env.Catalogue, edited, p => !p.Contains("nebula"), Recorded(EffectWorld.Aurora, EffectWorld.Nebula), "6.586", EventCopyState.Clean);
        Assert.Equal(EffectState.Installed, added[EffectWorld.Aurora].State);
        Assert.True(added[EffectWorld.Aurora].CanUninstall);
        Assert.Equal(EffectState.FilesMissing, added[EffectWorld.Nebula].State);
        Assert.True(added[EffectWorld.Nebula].CanUninstall);
    }

    [Fact] // [EDGE-effect-browser-12]
    public void FilesMissing_PartOfModLabel_NoAdd()
    {
        using var env = new EffectEnv();
        var info = InstalledEffects.Classify(env.Catalogue, env.World.Release, p => !p.Contains("aurora"), new Dictionary<string, EffectRecord>(), "6.586", EventCopyState.Clean);
        Assert.Equal(EffectState.PartOfModFilesMissing, info[EffectWorld.Aurora].State);
        Assert.False(info[EffectWorld.Aurora].CanAdd);
        Assert.False(info[EffectWorld.Aurora].CanUninstall);
        Assert.Equal(EffectState.PartOfMod, info[EffectWorld.Nebula].State);
    }

    [Fact] // [EDGE-effect-browser-25]
    public void VersionMismatch_AddBlocked_UninstallStillOffered()
    {
        using var env = new EffectEnv();
        var info = InstalledEffects.Classify(env.Catalogue, env.World.Slim, _ => true, Recorded(), "6.585", EventCopyState.Clean);
        Assert.All(info.Values, i => Assert.Equal(EffectRefusal.VersionMismatch, i.AddBlocked));
        Assert.All(info.Values, i => Assert.False(i.CanAdd));
        var installed = InstalledEffects.Classify(env.Catalogue, env.World.Release, _ => true, Recorded(EffectWorld.Aurora), "6.585", EventCopyState.Clean);
        Assert.True(installed[EffectWorld.Aurora].CanUninstall);
    }
}

public class EffectServiceTests
{
    [Fact] // [AC-effect-browser-2] [AC-effect-browser-3]
    public void Load_ClassifiesTheCopy_AddThenRefreshShowsInstalled()
    {
        using var env = new EffectEnv();
        env.Env.Publisher.Files[CatalogueClient.Path] = Encoding.UTF8.GetBytes(CatalogueJson(env));
        using var service = new EffectService(env.Updater, () => env.Env.Source, env.Env.State, env.Env.Log);
        service.Load();
        var s = Wait(service, x => !x.Loading);
        Assert.NotNull(s.Catalogue);
        Assert.NotNull(s.Target);
        Assert.Equal(EffectState.NotInstalled, s.Info[EffectWorld.Aurora].State);
        Assert.True(service.Add(s.Catalogue!.Find(EffectWorld.Aurora)!));
        env.Run(20);
        Assert.Equal(EffectPhase.Applied, service.Change.Phase);
        var after = Wait(service, x => x.Info.TryGetValue(EffectWorld.Aurora, out var i) && i.State == EffectState.Installed);
        Assert.True(after.Info[EffectWorld.Aurora].CanUninstall);
    }

    private static string CatalogueJson(EffectEnv env)
    {
        var node = new JsonObject
        {
            ["schema"] = 1, ["kind"] = CatalogueFormat.Kind, ["version"] = "6.586", ["source"] = new JsonObject { ["identifier"] = UpdateFixtures.Ident },
            ["effects"] = new JsonArray(env.Catalogue.Effects.Select(e => (JsonNode)new JsonObject
            {
                ["optionId"] = e.OptionId, ["optionName"] = e.OptionName, ["groupId"] = e.GroupId, ["groupName"] = e.GroupName, ["contentHash"] = e.ContentHash,
                ["optionIndex"] = e.OptionIndex, ["creator"] = e.Creator, ["package"] = e.Package, ["packageSha256"] = e.PackageSha256, ["packageSize"] = e.PackageSize,
            }).ToArray()),
        };
        return node.ToJsonString();
    }

    private static EffectBrowserState Wait(EffectService service, Func<EffectBrowserState, bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until)
        {
            var s = service.State;
            if (done(s)) return s;
            Thread.Sleep(20);
        }
        throw new TimeoutException("the effect state didn't settle");
    }
}
