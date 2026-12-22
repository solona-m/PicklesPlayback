using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.EffectWorld;

namespace PicklesPlayback.Tests.Effects;

public class EventCopyTests
{
    private static readonly HashSet<string> None = new(StringComparer.OrdinalIgnoreCase);

    private static EventCopyState Classify(JsonObject local, Func<string, bool>? exists = null, IReadOnlySet<string>? recorded = null) =>
        EventCopy.Classify(local, EffectFixtures.ReleaseShared, EffectFixtures.ReleaseFiles, recorded ?? None,
                           new Dictionary<string, EffectManifest>(StringComparer.OrdinalIgnoreCase) { [EffectFixtures.Jar1] = EffectFixtures.Manifest(EffectFixtures.Jar1) },
                           exists ?? (_ => true));

    [Fact] // [AC-effect-browser-10] [EDGE-effect-browser-46]
    public void Classify_Clean_PartOfMod_Manual()
    {
        // the framework base alone
        var clean = Classify(EffectFixtures.Release);
        Assert.False(clean.Manual);
        Assert.Empty(clean.PartOfMod);

        // Jar 1 there exactly as adding it writes it, not recorded (a renamed folder, Pickles' own event download)
        var withJar = EffectFixtures.Install(EffectFixtures.Release, EffectFixtures.Jar1).Meta!;
        var part = Classify(withJar);
        Assert.False(part.Manual);
        Assert.Contains(EffectFixtures.Jar1, part.PartOfMod);
        // recorded: nothing to classify
        Assert.Empty(Classify(withJar, recorded: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { EffectFixtures.Jar1 }).PartOfMod);

        // its files missing
        Assert.True(Classify(withJar, _ => false).Manual);

        // a jar group changed by hand
        var edited = (JsonObject)withJar.DeepClone();
        var g = ((JsonArray)edited["Groups"]!).OfType<JsonObject>().First(g => (string?)g["Name"] == "v6 Jar 1 - New Year's");
        g["Priority"] = 77;
        Assert.True(Classify(edited).Manual);

        // an option in the jar menu no catalogue publishes
        var unknown = EffectFixtures.Release;
        ((JsonArray)MetaIndexView.Group(unknown, JarRules.JarMenuGroupId)!["Options"]!).Add(UpdateFixtures.Option("Jar 9 - Homemade"));
        Assert.True(Classify(unknown).Manual);
    }
}

public class PrunedMetaMergeTests
{
    /// <summary>Release 2 of the made-up world: H_AN's priority changes.</summary>
    private static JsonObject V2(EffectWorld w, Action<JsonObject> change)
    {
        var v2 = (JsonObject)w.Release.DeepClone();
        v2["Version"] = "6.587";
        change(v2);
        return v2;
    }

    [Fact] // [AC-effect-browser-8]
    public void PrunedHelper_FollowsUpstream_NoKeptYourChange()
    {
        var w = new EffectWorld();
        var local = w.Must(w.Install(w.Slim, Aurora));   // H_AN pruned to Or(Aurora)
        var v2 = V2(w, m => MetaIndexView.Group(m, HAN)!["Priority"] = 3);
        var r = MetaMerge.Merge(w.Release, local, v2, UpdateFixtures.Ident, "6.587");
        Assert.DoesNotContain(r.Notes, n => n.Kind == MergeNoteKind.KeptYourChange);
        var han = MetaIndexView.Group(r.Merged, HAN)!;
        Assert.Equal(3, (int)han["Priority"]!);
        Assert.Equal(Or(Setting(Aurora)).ToJsonString(), han["Condition"]!.ToJsonString());   // pruned again
    }

    [Fact] // [EDGE-effect-browser-30]
    public void PrunedHelper_RemovedUpstream_NotResurrected()
    {
        var w = new EffectWorld();
        var local = w.Must(w.Install(w.Slim, Aurora));
        var v2 = V2(w, m => ((JsonArray)m["Groups"]!).Remove(MetaIndexView.Group(m, HAN)));
        var r = MetaMerge.Merge(w.Release, local, v2, UpdateFixtures.Ident, "6.587");
        Assert.Null(MetaIndexView.Group(r.Merged, HAN));
    }

    [Fact] // [EDGE-effect-browser-30]
    public void PlayerEditedHelper_StillKeptYourChange()
    {
        var w = new EffectWorld();
        var local = w.Must(w.Install(w.Slim, Aurora));
        MetaIndexView.Group(local, HAN)!["Priority"] = 8;
        var v2 = V2(w, m => MetaIndexView.Group(m, HAN)!["Priority"] = 3);
        var r = MetaMerge.Merge(w.Release, local, v2, UpdateFixtures.Ident, "6.587");
        Assert.Contains(r.Notes, n => n.Kind == MergeNoteKind.KeptYourChange);
        Assert.Equal(8, (int)MetaIndexView.Group(r.Merged, HAN)!["Priority"]!);
    }

    [Fact]
    public void SlimWithoutEffects_UnchangedHelpersStayAway()
    {
        // the slim copy has neither helper; the update brings neither back
        var w = new EffectWorld();
        var v2 = V2(w, m => MetaIndexView.Group(m, HAN)!["Priority"] = 3);
        var r = MetaMerge.Merge(w.Release, w.Slim, v2, UpdateFixtures.Ident, "6.587");
        Assert.Null(MetaIndexView.Group(r.Merged, HAN));
        Assert.Null(MetaIndexView.Group(r.Merged, HA));
    }
}
