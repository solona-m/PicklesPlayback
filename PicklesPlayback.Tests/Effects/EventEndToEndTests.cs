using System;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>Event jars on a made-up framework base, through the real updater.</summary>
public class EventEndToEndTests
{
    private static (EffectEnv Env, EffectManifest Jar) Setup(bool gated = true)
    {
        var e = new EffectEnv(framework: true);
        var jar = e.World.Jar("Jar 1 - New Year's", "nye10", gated);
        e.Publish(jar, kind: "event");
        return (e, jar);
    }

    [Fact] // [AC-effect-browser-9] [AC-effect-browser-13] [EDGE-effect-browser-64] [EDGE-effect-browser-44]
    public void EventInstall_PreexistingGroupsUnchanged()
    {
        var (e, jar) = Setup();
        using var owner = e;
        var c = Guid.NewGuid();
        e.Env.Penumbra.Own[c] = null;
        e.Env.Penumbra.Choose(c, "Lights", "Spots");
        var before = e.Meta();
        Assert.Equal(EffectSection.Event, e.Catalogue.Find(jar.OptionId)!.Section);
        Assert.True(e.Add(jar.OptionId));
        var s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        e.Env.Run(2);
        var after = e.Meta();
        foreach (var g in ((JsonArray)before["Groups"]!).OfType<JsonObject>().Where(g => (string?)g["Id"] != JarRules.JarMenuGroupId))
            Assert.Equal(MetaNormalizer.Canon(g), MetaNormalizer.Canon(MetaIndexView.Group(after, (string)g["Id"]!)!));
        var menu = MetaIndexView.Group(after, JarRules.JarMenuGroupId)!;
        Assert.Equal(["Off", "Jar 1 - New Year's"], EffectWorld.OptionNames(menu));
        Assert.Equal(0, (int)menu["DefaultSettings"]!);
        // never on after download: the collection still has Off
        Assert.Equal(["Off"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["v6 Event Jars"]);
        Assert.True(e.Env.Exists("nye10/show.avfx"));
        Assert.Equal(EffectRecord.KindEvent, e.Records[jar.OptionId].Kind);

        // the player picks it, then uninstalls: meta.json as before, the collection back on Off
        e.Env.Penumbra.Choose(c, "v6 Event Jars", "Jar 1 - New Year's");
        e.Updater.DismissEffect();
        e.Remove(jar.OptionId);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
        e.Env.Run(2);
        Assert.Equal(MetaNormalizer.Canon(before), MetaNormalizer.Canon(GroupPlaceholders.Strip(e.Meta())));
        Assert.Equal(MetaIndex.Groups(after).Count, MetaIndex.Groups(e.Meta()).Count);   // the jar's groups stay as placeholders
        Assert.Equal(["Off"], e.Env.Penumbra.OwnSettings(c, UpdateEnv.Dir, "", out _)!["v6 Event Jars"]);
        Assert.False(e.Env.Exists("nye10/show.avfx"));

        // added again: its groups take their placeholders' places, none left over
        e.Updater.DismissEffect();
        Assert.True(e.Add(jar.OptionId));
        s = e.Run();
        Assert.True(s.Phase == EffectPhase.Applied, $"{s.Phase} {s.Refusal} {s.Problem}");
        Assert.Equal(MetaNormalizer.Canon(after), MetaNormalizer.Canon(e.Meta()));
        Assert.True(e.Env.Exists("nye10/show.avfx"));
    }

    [Fact] // [EDGE-effect-browser-50]
    public void UngatedJar_RefusedNoZipRequested()
    {
        var (e, jar) = Setup(gated: false);
        using var owner = e;
        e.Env.Source.Requests.Clear();
        e.Add(jar.OptionId);
        var s = e.Run();
        Assert.Equal(EffectRefusal.EventNotGated, s.Refusal);
        Assert.DoesNotContain(e.Env.Source.Requests, r => r.EndsWith(".zip", StringComparison.Ordinal));
    }

    [Fact] // [EDGE-effect-browser-42]
    public void NoFramework_NeedsMenus_NoZipRequested()
    {
        using var e = new EffectEnv(framework: false);
        var jar = new EffectWorld(framework: true).Jar("Jar 1 - New Year's", "nye10");
        e.Publish(jar, kind: "event");
        e.Env.Source.Requests.Clear();
        e.Add(jar.OptionId);
        Assert.Equal(EffectRefusal.NeedsMenus, e.Run().Refusal);
        Assert.DoesNotContain(e.Env.Source.Requests, r => r.EndsWith(".zip", StringComparison.Ordinal));
    }

    [Fact] // [AC-effect-browser-10] [EDGE-effect-browser-46]
    public void ManualEventCopy_AddAndUninstallRefused()
    {
        var (e, jar) = Setup();
        using var owner = e;
        e.Add(jar.OptionId);
        e.Run();
        e.Updater.DismissEffect();
        // the player then drops in a hand-made event: an option no catalogue publishes
        var meta = e.Meta();
        ((JsonArray)MetaIndexView.Group(meta, JarRules.JarMenuGroupId)!["Options"]!).Add(UpdateFixtures.Option("Jar 9 - Homemade"));
        e.Env.WriteMeta(meta);
        e.Add(EffectWorld.Aurora);
        Assert.Equal(EffectRefusal.ManualEventCopy, e.Run().Refusal);
        e.Updater.DismissEffect();
        e.Remove(jar.OptionId);
        Assert.Equal(EffectRefusal.ManualEventCopy, e.Run().Refusal);
    }

    [Fact] // [EDGE-effect-browser-59]
    public void RenamedFolder_JarShowsAsPartOfMod_OtherAddsWork()
    {
        var (e, jar) = Setup();
        using var owner = e;
        e.Add(jar.OptionId);
        e.Run();
        e.Updater.DismissEffect();
        // the record is for another folder now: the jar matches what adding it writes, so it isn't a manual copy
        var store = new EffectStore(e.Env.State);
        store.Remove(UpdateFixtures.Ident, e.Env.ModFolder, jar.OptionId);
        e.Add(EffectWorld.Aurora);
        Assert.Equal(EffectPhase.Applied, e.Run().Phase);
    }
}
