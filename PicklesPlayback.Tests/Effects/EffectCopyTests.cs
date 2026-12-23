using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.EffectWorld;

namespace PicklesPlayback.Tests.Effects;

/// <summary>Records of added effects belong to one copy of the DJ mod, not to its folder (#88).</summary>
public class EffectCopyTests
{
    private static string Marker(EffectEnv e) => Path.Combine(e.Env.ModFolder, CopyMarker.FileName);

    private static string StoreFile(EffectEnv e) => Path.Combine(e.Env.State, UpdateFixtures.Ident.ToLowerInvariant(), "effects.json");

    private static EffectEnv WithAurora()
    {
        var e = new EffectEnv();
        e.Add(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Updater.DismissEffect();
        return e;
    }

    private static void ReinstallFullPack(EffectEnv e)
    {
        Directory.Delete(e.Env.ModFolder, true);
        foreach (var (p, d) in e.ReleaseFileBytes) e.Env.WriteFile(p, d);
        e.Env.WriteFile("meta.json", UpdateFixtures.Compact(e.World.Release));
        e.Env.WriteFile(UpdateFormats.PointerFile, UpdateFixtures.B($"{{\"schema\":1,\"identifier\":\"{UpdateFixtures.Ident}\",\"channel\":\"{UpdateEnv.Link}\"}}"));
    }

    [Fact] // [AC-cue-issues-10]
    public void ReinstalledFolder_RecordsIgnored_PartOfMod()
    {
        using var e = WithAurora();
        ReinstallFullPack(e);
        var target = e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _)!;
        Assert.Empty(target.Records);
        var info = InstalledEffects.Classify(e.Catalogue, e.Meta(), _ => true, target.Records, target.InstalledVersion, EventCopyState.Clean)[Aurora];
        Assert.Equal((EffectState.PartOfMod, false), (info.State, info.CanUninstall));
        e.Remove(Aurora);
        Assert.Equal(EffectRefusal.NotRecorded, e.Run().Refusal);
        Assert.True(MetaIndexView.HasOption(e.Meta(), Aurora));
        // and a restart doesn't tie them to the new copy
        e.Env.Build();
        Assert.Empty(e.Records);
    }

    [Fact] // [EDGE-cue-issues-47]
    public void IgnoredRecords_KeptInFile_LoggedOnce()
    {
        using var e = WithAurora();
        ReinstallFullPack(e);
        for (int i = 0; i < 3; i++) e.Updater.Target(e.Env.Root, e.Env.Penumbra.Mods, out _);
        Assert.Single(e.Env.Log.Lines, l => l.Text.Contains("earlier copy"));
        Assert.Contains(Aurora, File.ReadAllText(StoreFile(e)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact] // [EDGE-cue-issues-12]
    public void NoMarkerOrNoId_Trusted()
    {
        using var e = WithAurora();
        File.WriteAllText(Marker(e), "not json");   // there, but it can't be read
        Assert.True(e.Records.ContainsKey(Aurora));
        Assert.Null(CopyMarker.Ensure(e.Env.ModFolder));   // and it isn't replaced
        // a record without an id, and no marker
        var store = new EffectStore(e.Env.State);
        store.Put(UpdateFixtures.Ident, e.Env.ModFolder, Aurora, e.Records[Aurora] with { CopyId = null });
        File.Delete(Marker(e));
        Assert.True(e.Records.ContainsKey(Aurora));
        // the next start ties it to the copy that is there
        e.Env.Build();
        Assert.True(File.Exists(Marker(e)));
        Assert.Equal(CopyMarker.Read(e.Env.ModFolder).Id, e.Records[Aurora].CopyId);
    }

    [Fact] // [EDGE-cue-issues-13]
    public void Marker_IgnoredByMatchUpdateAndCleanup()
    {
        using var e = WithAurora();
        var marker = File.ReadAllBytes(Marker(e));
        var next = (JsonObject)e.World.Release.DeepClone();
        next["Version"] = "6.587";
        var files = e.ReleaseFileBytes.ToDictionary(kv => kv.Key, kv => kv.Value);
        files["venue/off.avfx"] = UpdateFixtures.B("off v2");
        e.Env.Publisher.Publish(next, files);
        e.Env.Check().GetAwaiter().GetResult();
        e.Env.Run(4);
        Assert.Equal(UpdatePhase.Applied, e.Updater.Status.Phase);
        Assert.DoesNotContain(CopyMarker.FileName, e.Updater.Notice!.Kept);
        e.Env.Build();   // the start's cleanup
        Assert.Equal(marker, File.ReadAllBytes(Marker(e)));
        Assert.True(e.Records.ContainsKey(Aurora));
    }

    [Fact] // [EDGE-cue-issues-14]
    public void OldJson_Loads_NameFallback()
    {
        using var e = WithAurora();
        Assert.Equal("Aurora", e.Records[Aurora].Name);
        var json = (JsonObject)JsonNode.Parse(File.ReadAllBytes(StoreFile(e)))!;
        var record = (JsonObject)((JsonObject)((JsonObject)json["copies"]!).First().Value!).First().Value!;
        foreach (var key in new[] { "copyId", "name", "helperHashes", "keptHelpers" }) record.Remove(key);
        File.WriteAllText(StoreFile(e), json.ToJsonString());
        var old = e.Records[Aurora];
        Assert.True(old.IsAdded);
        Assert.Null(old.Name);
        Assert.Empty(old.HelperHashes);
        // not in the catalogue: the option's own name, else none
        var none = e.Catalogue with { Effects = [] };
        var records = new Dictionary<string, EffectRecord> { [Aurora] = old };
        Assert.Equal("Aurora", InstalledEffects.Classify(none, e.Meta(), _ => true, records, "6.586", EventCopyState.Clean)[Aurora].Name);
        Assert.Null(InstalledEffects.Classify(none, e.World.Slim, _ => true, records, "6.586", EventCopyState.Clean)[Aurora].Name);
        // and it still comes out
        e.Remove(Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        Assert.Empty(e.Records);
    }
}
