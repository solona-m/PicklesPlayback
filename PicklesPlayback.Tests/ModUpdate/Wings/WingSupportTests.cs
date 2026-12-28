using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Wings;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate.Wings;

/// <summary>Whether a pack has the shared wings (docs/adr/0005).</summary>
public class WingSupportTests
{
    private static bool Shared(JsonObject meta, Dictionary<string, byte[]> files, out string problem) =>
        WingSupport.Shared(meta, k => files.Keys.Any(f => ModPaths.Norm(f) == k), out problem);

    private static JsonObject ById(JsonObject meta, string id) =>
        meta["Groups"]!.AsArray().OfType<JsonObject>().First(g => g["Id"]!.GetValue<string>() == id);

    [Fact] // [AC-old-dance-wings-7] [EDGE-old-dance-wings-12]
    public void SharedPack_WhateverItsVersionNamesAndDefaults()
    {
        var (meta, files) = WingMod.Release();
        meta["Version"] = "1.0";
        ById(meta, WingSupport.WingsGroup)["Name"] = "Ailes";
        ById(meta, WingSupport.WingsGroup)["DefaultSettings"] = 0;   // Wings Off
        Assert.True(Shared(meta, files, out var problem));
        Assert.Equal("", problem);
    }

    [Fact] // [AC-old-dance-wings-7]
    public void OlderPack_Unsupported()
    {
        var (meta, files) = WingMod.Release(shared: false);
        Assert.False(Shared(meta, files, out var problem));
        Assert.Equal("", problem);
    }

    [Fact] // [EDGE-old-dance-wings-10]
    public void OlderPackWithADepthMenu_Unsupported()
    {
        var (meta, files) = WingMod.Release();
        var depth = ById(meta, WingSupport.Sliders[1]).DeepClone();
        (meta, files) = WingMod.Release(shared: false);
        meta["Groups"]!.AsArray().Add(depth);
        Assert.False(Shared(meta, files, out var problem));
        Assert.Equal("", problem);
    }

    [Theory] // [EDGE-old-dance-wings-11]
    [InlineData("a combination")]
    [InlineData("a timeline file")]
    [InlineData("a slider")]
    [InlineData("the wings menu")]
    [InlineData("the designs")]
    [InlineData("off")]
    public void PartlyThere_UnsupportedWithAReason(string missing)
    {
        var (meta, files) = WingMod.Release();
        var groups = meta["Groups"]!.AsArray();
        var wings = ById(meta, WingSupport.WingsGroup);
        switch (missing)
        {
            case "a combination": groups.RemoveAt(groups.Count - 1); break;
            case "a timeline file": files.Remove(files.Keys.First(f => f.EndsWith(".tmb"))); break;
            case "a slider": groups.Remove(ById(meta, WingSupport.Sliders[1])); break;
            case "the wings menu": groups.Remove(wings); break;
            case "the designs": wings["Options"]!.AsArray().RemoveAt(1); break;
            default: wings["Options"]!.AsArray().RemoveAt(0); break;
        }
        Assert.False(Shared(meta, files, out var problem));
        Assert.NotEqual("", problem);
    }

    [Fact] // [EDGE-old-dance-wings-11]
    public void AnyOtherConditionProvesNothing()
    {
        var (meta, files) = WingMod.Release();
        foreach (var g in meta["Groups"]!.AsArray().OfType<JsonObject>())
            if (g["Condition"] is JsonObject c) c["Type"] = "Or";
        Assert.False(Shared(meta, files, out _));
    }
}
