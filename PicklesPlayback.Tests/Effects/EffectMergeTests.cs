using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.EffectWorld;

namespace PicklesPlayback.Tests.Effects;

public class EffectMergeTests
{
    [Fact] // [EDGE-effect-browser-13]
    public void SharedHelper_ReplacedWhenPruneEqual_SurvivesOtherUninstall()
    {
        var w = new EffectWorld();
        var ra = w.Install(w.Slim, Aurora);
        var a = w.Must(ra);
        Assert.Equal(Or(Setting(Aurora)).ToJsonString(), w.Find(a, HAN)["Condition"]!.ToJsonString());
        Assert.Equal(new[] { HA, HAN }, ra.InsertedHelpers.OrderBy(x => x == HAN).ToArray());
        var rn = w.Install(a, Nebula);
        var an = w.Must(rn);
        Assert.Empty(rn.InsertedHelpers);   // H_AN was already there: replaced, not inserted
        Assert.Equal(w.ReleaseGroup(HAN).ToJsonString(), w.Find(an, HAN).ToJsonString());
        // Aurora goes: H_AN stays for Nebula, H_A goes
        var n = w.Must(EffectMerge.Uninstall(an, w.Release, Aurora, w.Record(w.Manifest(Aurora), ra)));
        Assert.Null(MetaIndexView.Group(n, HA));
        Assert.Equal(Or(Setting(Nebula)).ToJsonString(), w.Find(n, HAN)["Condition"]!.ToJsonString());
        // Nebula goes too: nothing needs H_AN
        var none = w.Must(EffectMerge.Uninstall(n, w.Release, Nebula, w.Record(w.Manifest(Nebula), rn)));
        Assert.Null(MetaIndexView.Group(none, HAN));
        Assert.Equal(MetaNormalizer.Canon(w.Slim), MetaNormalizer.Canon(none));
    }

    [Fact] // [EDGE-effect-browser-14]
    public void EditedHelper_HelperEdited()
    {
        var w = new EffectWorld();
        var a = w.Must(w.Install(w.Slim, Aurora));
        w.Find(a, HAN)["Priority"] = 5;
        Assert.Equal(EffectRefusal.HelperEdited, w.Install(a, Nebula).Refusal);
    }

    [Fact] // [EDGE-effect-browser-12]
    public void Install_OptionPresent_NoInsert()
    {
        var w = new EffectWorld();
        Assert.Equal(EffectRefusal.PartOfMod, w.Install(w.Release, Aurora).Refusal);
    }

    [Fact] // [AC-effect-browser-10] [EDGE-effect-browser-11]
    public void NameClash_Refused()
    {
        var w = new EffectWorld();
        var local = w.Slim;
        ((JsonArray)w.Find(local, Venue)["Options"]!).Add(UpdateFixtures.Option("aurora"));   // the player's own, other Id
        var before = MetaNormalizer.Canon(local);
        Assert.Equal(EffectRefusal.NameClash, w.Install(local, Aurora).Refusal);
        Assert.Equal(before, MetaNormalizer.Canon(local));
    }

    [Fact] // [EDGE-effect-browser-9]
    public void MissingOrMultiGroup_NeedsMenus()
    {
        var w = new EffectWorld();
        var local = w.Slim;
        w.Find(local, Venue)["Type"] = "Multi";
        Assert.Equal(EffectRefusal.NeedsMenus, w.Install(local, Aurora).Refusal);
        ((JsonArray)local["Groups"]!).RemoveAt(0);
        Assert.Equal(EffectRefusal.NeedsMenus, w.Install(local, Aurora).Refusal);
    }

    [Fact] // [EDGE-effect-browser-26]
    public void ReleaseValuesOrFileShasDiffer_VersionMismatch()
    {
        var w = new EffectWorld();
        var m = w.Manifest(Aurora);
        var changed = (JsonObject)m.Option.DeepClone();
        changed["Description"] = "re-released";
        Assert.Equal(EffectRefusal.VersionMismatch, w.Install(w.Slim, m with { Option = changed }).Refusal);
        var files = m.Files.Select((f, i) => i == 0 ? f with { Sha256 = new string('d', 64) } : f).ToList();
        Assert.Equal(EffectRefusal.VersionMismatch, w.Install(w.Slim, m with { Files = files }).Refusal);
        var helper = m.Helpers[0] with { Value = (JsonObject)m.Helpers[0].Value.DeepClone() };
        helper.Value["Priority"] = 9;
        Assert.Equal(EffectRefusal.VersionMismatch, w.Install(w.Slim, m with { Helpers = [helper] }).Refusal);
    }

    [Fact] // [EDGE-effect-browser-36]
    public void DefaultKeptById_ResetWhenRemoved()
    {
        var w = new EffectWorld();
        // the full pack has Aurora first; the slim copy only Off, which is the default
        var venue = (JsonArray)w.Find(w.Release, Venue)["Options"]!;
        var aurora = venue[1]!;
        venue.RemoveAt(1);
        venue.Insert(0, aurora);
        w.Find(w.Release, Venue)["DefaultSettings"] = 1;
        w.Indexes[Aurora] = 0;
        var m = w.Manifest(Aurora);
        var r = w.Install(w.Slim, m);
        var a = w.Must(r);
        Assert.Equal(new[] { "Aurora", "Off" }, OptionNames(w.Find(a, Venue)));
        Assert.Equal(1, (int)w.Find(a, Venue)["DefaultSettings"]!);   // still Off
        // the player made Aurora the default; it goes, the default goes back to the first option
        w.Find(a, Venue)["DefaultSettings"] = 0;
        var u = w.Must(EffectMerge.Uninstall(a, w.Release, Aurora, w.Record(m, r)));
        Assert.Equal(0, (int)w.Find(u, Venue)["DefaultSettings"]!);
    }

    [Fact] // [EDGE-effect-browser-49]
    public void ImplicitDefault_NewOptionNeverAtIndexZero_ExplicitDefaultKeptById()
    {
        var w = new EffectWorld(implicitDefault: true);
        var venue = (JsonArray)w.Find(w.Release, Venue)["Options"]!;
        var aurora = venue[1]!;
        venue.RemoveAt(1);
        venue.Insert(0, aurora);
        w.Indexes[Aurora] = 0;
        var a = w.Must(w.Install(w.Slim, Aurora));
        Assert.Equal(new[] { "Off", "Aurora" }, OptionNames(w.Find(a, Venue)));
        Assert.False(w.Find(a, Venue).ContainsKey("DefaultSettings"));
    }

    [Fact] // [EDGE-effect-browser-39]
    public void OutOfOrderInstalls_KeepFullPackOrder()
    {
        var w = new EffectWorld();
        var n = w.Must(w.Install(w.Slim, Nebula));
        var an = w.Must(w.Install(n, Aurora));
        Assert.Equal(new[] { "Off", "Aurora", "Nebula" }, OptionNames(w.Find(an, Venue)));
        Assert.Equal(new[] { "Venue", "Lights", "H_A", "H_AN" },
                     ((JsonArray)an["Groups"]!).OfType<JsonObject>().Select(g => (string)g["Name"]!).ToArray());
    }

    [Fact] // [AC-effect-browser-10] [EDGE-effect-browser-43]
    public void AddedContent_ReusesIdOrPath_ChangesBase()
    {
        var w = new EffectWorld();
        var ok = w.Added("Sparkle");
        var r = w.Install(w.Slim, ok, EffectSection.Untested);
        Assert.True(r.Ok, $"{r.Refusal} {r.Detail}");
        Assert.Equal(EffectRefusal.ChangesBase, w.Install(w.Slim, w.Added("Sparkle", helperId: HA), EffectSection.Untested).Refusal);   // a release group Id
        Assert.Equal(EffectRefusal.ChangesBase, w.Install(w.Slim, w.Added("Sparkle", file: "Venue/Off.avfx"), EffectSection.Untested).Refusal);   // a release file, case aside
        // the option Id of something the release has
        var reuse = ok with { OptionId = Aurora.ToUpperInvariant() };
        Assert.NotEqual(EffectRefusal.None, w.Install(w.Slim, reuse, EffectSection.Untested).Refusal);
    }

    [Fact] // [EDGE-effect-browser-10]
    public void ForeignSettingOrParentSetting_ResolvedAgainstLocalPlusPackage_NeedsMenus()
    {
        var w = new EffectWorld();
        const string nowhere = "deadbeef-0000-0000-0000-000000000000";
        var m = w.Added("Sparkle");
        Assert.Equal(EffectRefusal.NeedsMenus, w.Install(w.Slim, w.Added("Sparkle", condition: Setting(nowhere)), EffectSection.Untested).Refusal);
        Assert.Equal(EffectRefusal.NeedsMenus, w.Install(w.Slim, w.Added("Sparkle", parent: nowhere), EffectSection.Untested).Refusal);
        // one that names a menu the player has resolves
        var withLocal = w.Added("Sparkle", condition: Setting(Off));
        Assert.True(w.Install(w.Slim, withLocal, EffectSection.Untested).Ok);
        // and one that names its own option
        Assert.True(w.Install(w.Slim, m, EffectSection.Untested).Ok);
    }

    [Fact] // [EDGE-effect-browser-64]
    public void PostMergeAssertion_ForcedViolation_ChangesBase()
    {
        // a package group whose prune would reach an existing group can't: only the package's groups are pruned, and
        // an added helper that takes an existing group's Id is refused before anything is written
        var w = new EffectWorld();
        var m = w.Added("Sparkle", helperId: Id("grp:Lights"));
        var r = w.Install(w.Slim, m, EffectSection.Untested);
        Assert.Equal(EffectRefusal.ChangesBase, r.Refusal);
        Assert.Null(r.Meta);
    }

    [Fact] // [AC-effect-browser-4]
    public void AddedContent_InstallThenUninstall_Identical()
    {
        var w = new EffectWorld();
        var m = w.Added("Sparkle");
        var r = w.Install(w.Slim, m, EffectSection.Untested);
        var u = w.Must(EffectMerge.Uninstall(w.Must(r), w.Release, m.OptionId, w.Record(m, r)));
        Assert.Equal(MetaNormalizer.Canon(w.Slim), MetaNormalizer.Canon(u));
    }

    [Fact]
    public void Uninstall_NotThere_NotRecorded_InRelease_PartOfMod()
    {
        var w = new EffectWorld();
        var m = w.Added("Sparkle");
        var rec = new EffectRecord(EffectRecord.Done, EffectRecord.Add, EffectRecord.KindGame, false, Venue, "6.586", [], new System.Collections.Generic.Dictionary<string, string>());
        Assert.Equal(EffectRefusal.NotRecorded, EffectMerge.Uninstall(w.Slim, w.Release, m.OptionId, rec).Refusal);
        // a later release took the added option in: it is part of the mod now
        Assert.Equal(EffectRefusal.PartOfMod, EffectMerge.Uninstall(w.Release, w.Release, Aurora, rec with { Release = false }).Refusal);
    }

    private static string Id(string s) => UpdateFixtures.Id(s);
}
