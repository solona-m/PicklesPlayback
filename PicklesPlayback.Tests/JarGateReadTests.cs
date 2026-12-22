using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PicklesPlayback.Effects;
using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Jar gates, read side: which options get "Event Jars = jar k" as a companion (docs/design/dances-and-vfx.md, "Jar gates").</summary>
public class JarGateReadTests : IDisposable
{
    private const string JarOption = "ed4b1357-ec96-5692-b0ce-6f4c3050b7fd";
    private const string ShowMenu = "v6 Jar 1 - New Year's";
    private const string EventJars = "v6 Event Jars";

    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    // ------------------------------------------------------------------ real data

    private ModReadResult ReadReal(bool slim)
    {
        var merged = EffectFixtures.Install(slim ? EffectFixtures.Slim : EffectFixtures.Release, JarOption);
        Assert.NotNull(merged.Meta);
        mods.WriteFile("DJ", "meta.json", merged.Meta!.ToJsonString());
        return ModReader.Read(mods.Root, "DJ", CancellationToken.None);
    }

    private static List<(string Group, string Option, OptionCompanion Gate)> Gated(ModReadResult r) =>
        r.Groups.SelectMany(g => g.Options.Where(o => o.Companions is { Count: > 0 }).Select(o => (g.Name, o.Name, o.Companions![0]))).ToList();

    [Theory] // [AC-cue-gates-try-effects-2]
    [InlineData(false)]
    [InlineData(true)]
    public void RealData_OnlyTheJarShowsGetTheJar(bool slim)
    {
        var gated = Gated(ReadReal(slim));
        Assert.Equal(6, gated.Count);   // counted by the code, on release-6.586 + Jar 1 and slim-6.586 + Jar 1
        Assert.All(gated, x =>
        {
            Assert.Equal(ShowMenu, x.Group);
            Assert.Equal(new OptionCompanion(EventJars, "Jar 1 - New Year's"), x.Gate);
        });
    }

    [Theory] // [EDGE-cue-gates-try-effects-6][EDGE-cue-gates-try-effects-5]
    [InlineData(false)]
    [InlineData(true)]
    public void RealData_NoFrameworkOrBaseMenuAndNeverOff(bool slim)
    {
        var gated = Gated(ReadReal(slim));
        Assert.DoesNotContain(gated, x => x.Group is "v6 Event Size" or "v6 Event Booth" or EventJars);
        Assert.DoesNotContain(gated, x => x.Gate.Option == "Off");
        Assert.DoesNotContain(gated, x => x.Group.StartsWith("V5 ", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ synthetic

    private const string Jars = "aaec8402-e058-5a26-99e3-4704737cbd8e";
    private const string JarsOff = "00000000-0000-0000-0000-00000000a000";
    private const string Jar1 = "00000000-0000-0000-0000-00000000a001";
    private const string Jar2 = "00000000-0000-0000-0000-00000000a002";
    private const string Show = "00000000-0000-0000-0000-00000000b000";
    private const string ShowA = "00000000-0000-0000-0000-00000000b001";
    private const string ShowB = "00000000-0000-0000-0000-00000000b002";
    private const string Base = "00000000-0000-0000-0000-00000000c000";
    private const string BaseOn = "00000000-0000-0000-0000-00000000c001";

    private static string JarMenu(string name = EventJars, string type = "Single") => $$"""
        { "Name": "{{name}}", "Type": "{{type}}", "Id": "{{Jars}}", "Options": [
          { "Name": "Off", "Id": "{{JarsOff}}" }, { "Name": "Jar 1", "Id": "{{Jar1}}" }, { "Name": "Jar 2", "Id": "{{Jar2}}" } ] }
        """;

    private static string ShowGroup(string id = Show, string a = ShowA, string b = ShowB, string extra = "") => $$"""
        { "Name": "Shows", "Type": "Single", "Id": "{{id}}", "Options": [
          { "Name": "Pre-show", "Id": "{{a}}" {{extra}} }, { "Name": "Finale", "Id": "{{b}}" } ] }
        """;

    private static string BaseGroup() => $$"""
        { "Name": "Booth", "Type": "Single", "Id": "{{Base}}", "Options": [
          { "Name": "Off", "Id": "00000000-0000-0000-0000-00000000c0ff" }, { "Name": "On", "Id": "{{BaseOn}}" } ] }
        """;

    private static int routes;

    private static string Route(string condition, string file = "vfx/pickles27.avfx") => $$"""
        { "Name": "route {{Interlocked.Increment(ref routes)}}", "Type": "Single", "Layout": ["Hide"], "Condition": {{condition}},
          "Options": [ { "Name": "On", "Files": { "{{file}}": "x/a.avfx" } } ] }
        """;

    private static string S(string id) => $$"""{ "Type": "Setting", "Setting": "{{id}}" }""";
    private static string And(params string[] c) => $$"""{ "Type": "And", "Conditions": [ {{string.Join(",", c)}} ] }""";
    private static string Or(params string[] c) => $$"""{ "Type": "Or", "Conditions": [ {{string.Join(",", c)}} ] }""";
    private static string Not(string c) => $$"""{ "Type": "Not", "Condition": {{c}} }""";

    private ModReadResult V4(params string[] groups)
    {
        mods.V4("M", "m", groups);
        return ModReader.Read(mods.Root, "M", CancellationToken.None);
    }

    private static OptionInfo Opt(ModReadResult r, string group, string option) =>
        r.Groups.First(g => g.Name == group).Options.First(o => o.Name == option);

    [Fact] // [AC-cue-gates-try-effects-2]
    public void Read_ShowRoutedBehindJar_GetsGate()
    {
        var r = V4(JarMenu(), ShowGroup(), Route(And(S(Jar1), S(ShowA))), Route(And(S(Jar1), S(ShowB))));
        Assert.Equal(new[] { new OptionCompanion(EventJars, "Jar 1") }, Opt(r, "Shows", "Pre-show").Companions);
        Assert.Equal(new[] { new OptionCompanion(EventJars, "Jar 1") }, Opt(r, "Shows", "Finale").Companions);
        Assert.Null(Opt(r, EventJars, "Jar 1").Companions);   // the jar menu itself never
    }

    [Fact] // [EDGE-cue-gates-try-effects-6]
    public void Read_JarSettingInOrOrNotOrNested_NoGate()
    {
        Assert.Null(Opt(V4(JarMenu(), ShowGroup(), Route(And(Or(S(Jar1), S(Jar2)), S(ShowA)))), "Shows", "Pre-show").Companions);
        Assert.Null(Opt(V4(JarMenu(), ShowGroup(), Route(And(Not(S(JarsOff)), S(ShowA)))), "Shows", "Pre-show").Companions);
        Assert.Null(Opt(V4(JarMenu(), ShowGroup(), Route(Or(And(S(Jar1), S(ShowA)), S(BaseOn))), BaseGroup()), "Shows", "Pre-show").Companions);
    }

    [Fact] // [EDGE-cue-gates-try-effects-7]
    public void Read_NestedAndAndOptionCondition_Joined()
    {
        // the jar in a nested And, and the jar on the group while the show sits on the option's condition
        Assert.NotNull(Opt(V4(JarMenu(), ShowGroup(), Route(And(And(S(Jar1), S(BaseOn)), S(ShowA))), BaseGroup()), "Shows", "Pre-show").Companions);
        var split = $$"""
            { "Name": "split", "Type": "Single", "Layout": ["Hide"], "Condition": {{S(Jar1)}},
              "Options": [ { "Name": "On", "Condition": {{S(ShowA)}}, "Files": { "vfx/a.avfx": "x/a.avfx" } } ] }
            """;
        Assert.NotNull(Opt(V4(JarMenu(), ShowGroup(), split), "Shows", "Pre-show").Companions);
    }

    [Fact] // [EDGE-cue-gates-try-effects-8]
    public void Read_OwnFilesOrSingleOff_NoGate()
    {
        var own = V4(JarMenu(), ShowGroup(extra: """, "Files": { "vfx/own.avfx": "x/own.avfx" }"""), Route(And(S(Jar1), S(ShowA))), Route(And(S(Jar1), S(ShowB))));
        Assert.Null(Opt(own, "Shows", "Pre-show").Companions);
        Assert.NotNull(Opt(own, "Shows", "Finale").Companions);
        var off = $$"""
            { "Name": "Shows", "Type": "Single", "Id": "{{Show}}", "Options": [ { "Name": "Off", "Id": "{{ShowA}}" }, { "Name": "Finale", "Id": "{{ShowB}}" } ] }
            """;
        Assert.Null(Opt(V4(JarMenu(), off, Route(And(S(Jar1), S(ShowA))), Route(And(S(Jar1), S(ShowB)))), "Shows", "Off").Companions);
    }

    [Fact] // [EDGE-cue-gates-try-effects-9]
    public void Read_JarOffRequiredOrNoJarMenu_NoGate()
    {
        Assert.Null(Opt(V4(JarMenu(), ShowGroup(), Route(And(S(JarsOff), S(ShowA)))), "Shows", "Pre-show").Companions);
        Assert.Null(Opt(V4(ShowGroup(), Route(And(S(Jar1), S(ShowA)))), "Shows", "Pre-show").Companions);   // no jar menu
        Assert.Null(Opt(V4(JarMenu(type: "Multi"), ShowGroup(), Route(And(S(Jar1), S(ShowA)))), "Shows", "Pre-show").Companions);
    }

    [Fact] // [EDGE-cue-gates-try-effects-10]
    public void Read_GroupSharedAcrossJarsOrWithBase_NoGate()
    {
        // one option behind Jar 1, the other behind Jar 2: the group isn't one jar's
        var two = V4(JarMenu(), ShowGroup(), Route(And(S(Jar1), S(ShowA))), Route(And(S(Jar2), S(ShowB))));
        Assert.Null(Opt(two, "Shows", "Pre-show").Companions);
        Assert.Null(Opt(two, "Shows", "Finale").Companions);
        // the option also drives a base route that needs no jar
        Assert.Null(Opt(V4(JarMenu(), ShowGroup(), Route(And(S(Jar1), S(ShowA))), Route(S(ShowA))), "Shows", "Pre-show").Companions);
    }

    [Fact] // [EDGE-cue-gates-try-effects-11]
    public void Read_UnreadableRouteNamingOption_NoGate()
    {
        var bad = $$"""{ "Type": "AnySetting", "Group": "{{Show}}", "Options": [ "{{ShowA}}" ] }""";
        var r = V4(JarMenu(), ShowGroup(), Route(And(S(Jar1), S(ShowA))), Route(And(S(Jar1), S(ShowB))), Route(bad));
        Assert.Null(Opt(r, "Shows", "Pre-show").Companions);
        Assert.Null(Opt(r, "Shows", "Finale").Companions);   // it names the group
    }

    [Fact] // [EDGE-cue-gates-try-effects-5]
    public void Read_FrameworkModifierGroups_NoGate()
    {
        var size = $$"""
            { "Name": "v6 Event Size", "Type": "Single", "Id": "{{CatalogueFormat.EventSizeGroupId}}", "Options": [
              { "Name": "80%", "Id": "00000000-0000-0000-0000-00000000d001" } ] }
            """;
        var r = V4(JarMenu(), size, Route(And(S(Jar1), S("00000000-0000-0000-0000-00000000d001"))));
        Assert.Null(Opt(r, "v6 Event Size", "80%").Companions);
    }
}
