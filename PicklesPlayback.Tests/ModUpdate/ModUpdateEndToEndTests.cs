using System.Text.Json.Nodes;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.UpdateFixtures;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>Whole updates: a published release, an installed mod in a temp Penumbra folder, ticks until applied.</summary>
public class ModUpdateEndToEndTests
{
    /// <summary>Release 1 installed, release 2 = release 1 with <paramref name="change"/> applied.</summary>
    internal static UpdateEnv Setup(Action<JsonObject, Dictionary<string, byte[]>> change, Action<UpdateEnv>? customise = null)
    {
        var (m1, f1) = V1();
        var env = new UpdateEnv().Install(m1, f1);
        env.Publisher.Publish(m1, f1);
        customise?.Invoke(env);
        var (m2, f2) = V1();
        m2["Version"] = "6.46";
        change(m2, f2);
        env.Publisher.Publish(m2, f2, notes: "New nebula colours.");
        return env;
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public void DownloadsOnlyChangedFiles()
    {
        using var env = Setup((_, f) => f["venue/nebula.avfx"] = B("nebula v2"));
        env.Run();
        Assert.True(env.Updater.Status.Phase == UpdatePhase.Applied, env.Updater.Status + " | " + string.Join(" / ", env.Log.Lines.Select(l => l.Text)));
        Assert.Equal("nebula v2", System.Text.Encoding.UTF8.GetString(env.ReadFile("venue/nebula.avfx")));
        var objectsFetched = env.Source.Requests.Where(r => r.StartsWith("objects/", StringComparison.Ordinal)).ToList();
        // release 1's meta (the base), release 2's meta, and the one changed file: nothing else
        Assert.Equal(3, objectsFetched.Count);
        Assert.Contains(ObjectRef(Sha(B("nebula v2"))), objectsFetched);
        Assert.Equal("6.46", env.Meta()["Version"]!.GetValue<string>());
        Assert.Single(env.Chat);
    }

    [Fact] // [AC-update-parallel-download-2] [EDGE-update-parallel-download-1]
    public void ManyNewFiles_AllApplied_EachRequestedOnce()
    {
        var added = Enumerable.Range(0, 40).ToDictionary(i => $"wings/{i:00}.avfx", i => B("wing " + i));
        added["wings/same a.avfx"] = added["wings/same b.avfx"] = B("same wing");
        using var env = Setup((_, f) => { foreach (var (k, v) in added) f[k] = v; });
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.All(added, a => Assert.Equal(a.Value, env.ReadFile(a.Key)));
        var fetched = env.Source.Requests.Where(r => r.StartsWith("objects/", StringComparison.Ordinal)).ToList();
        Assert.Equal(fetched.Distinct().Count(), fetched.Count);
    }

    /// <summary>Updated to 6.46, then deleted and installed again from the 6.45 pack. The releases differ only in their menus.</summary>
    private static UpdateEnv Reinstalled(Action<JsonObject>? edit = null)
    {
        var env = Setup((m, _) => Find(m, "Lights")["Options"]!.AsArray().Add(Option("Strobe", ("vfx/strobe.avfx", "venue/off.avfx"))));
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Directory.Delete(env.ModFolder, true);
        env.Updater.Dispose();
        var (m1, f1) = V1();
        edit?.Invoke(m1);
        env.Install(m1, f1);
        env.Updater.CheckNow();
        return env;
    }

    private static bool HasStrobe(UpdateEnv env) =>
        Find(env.Meta(), "Lights")["Options"]!.AsArray().Any(o => o!["Name"]!.GetValue<string>() == "Strobe");

    [Fact]
    public void OlderPackInstalledAgainIsUpdated()
    {
        using var env = Reinstalled();
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.True(HasStrobe(env));
        Assert.Equal("6.46", env.Meta()["Version"]!.GetValue<string>());
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
    }

    [Fact]
    public void OlderPackInstalledAgainKeepsNewEdits()
    {
        using var env = Reinstalled(m => Find(m, "Lights")["Options"]!.AsArray().Add(Option("My Lights", ("vfx/mine.avfx", "venue/off.avfx"))));
        env.Run();
        Assert.True(HasStrobe(env));
        Assert.Contains(Find(env.Meta(), "Lights")["Options"]!.AsArray(), o => o!["Name"]!.GetValue<string>() == "My Lights");
    }

    private static void DeleteStrobe(UpdateEnv env, string? version = null)
    {
        var meta = env.Meta();
        var options = Find(meta, "Lights")["Options"]!.AsArray();
        options.Remove(options.Single(o => o!["Name"]!.GetValue<string>() == "Strobe"));
        if (version != null) meta["Version"] = version;
        env.WriteMeta(meta);
    }

    private static JsonObject WithStrobe(JsonObject meta)
    {
        Find(meta, "Lights")["Options"]!.AsArray().Add(Option("Strobe", ("vfx/strobe.avfx", "venue/off.avfx")));
        return meta;
    }

    [Fact]
    public void AVersionThePlayerWroteKeepsTheRememberedRelease()
    {
        using var env = Setup((m, _) => WithStrobe(m));
        env.Run();
        DeleteStrobe(env, "my mix");   // no published release has this version
        var (m3, f3) = V1();
        m3["Version"] = "6.47";
        Find(WithStrobe(m3), "Lights")["Options"]!.AsArray().Add(Option("Flash", ("vfx/flash.avfx", "venue/off.avfx")));
        env.Publisher.Publish(m3, f3, "6.47");
        env.Updater.CheckNow();
        env.Run();
        // matched again by files alone it would be 6.47, and the new Flash would count as deleted by the player
        Assert.Contains(Find(env.Meta(), "Lights")["Options"]!.AsArray(), o => o!["Name"]!.GetValue<string>() == "Flash");
        Assert.False(HasStrobe(env));
    }

    [Fact]
    public void AReleaseWhoseMetaHasAnOlderVersionIsNotAReinstall()
    {
        var (m1, f1) = V1();
        using var env = new UpdateEnv().Install(m1, f1);
        env.Publisher.Publish(m1, f1);
        var (m2, f2) = V1();
        env.Publisher.Publish(WithStrobe(m2), f2, "6.46");   // its meta.json still says 6.45
        env.Run();
        Assert.True(HasStrobe(env));
        DeleteStrobe(env);
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal(UpdatePhase.UpToDate, env.Updater.Status.Phase);
        Assert.False(HasStrobe(env));
    }

    private static string ObjectRef(string sha) => UpdateFormats.ObjectRef(sha);

    [Fact] // [AC-dj-mod-autoupdate-5]
    public void EditorCustomisedModSurvives()
    {
        using var env = Setup(
            (m, f) =>
            {
                f["venue/aurora.avfx"] = B("aurora v2");
                f["common/4/table.mdl"] = B("table model v2");
            },
            e =>
            {
                // the Playlist Editor's changes: a song group, a dance option with its PAP, an edited table picture
                var meta = e.Meta();
                meta["Groups"]!.AsArray().Add(new JsonObject
                {
                    ["Version"] = 0, ["Name"] = "My Songs", ["Description"] = "", ["Priority"] = 0, ["Type"] = "Single", ["DefaultSettings"] = 0,
                    ["Options"] = new JsonArray(new JsonObject { ["Name"] = "Song A", ["Files"] = new JsonObject { ["sound/a.scd"] = "songs/a.scd" } }),
                });
                Find(meta, "Lights")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "My Dance", ["Files"] = new JsonObject { ["chara/dance.pap"] = "dances/mine.pap" } });
                e.WriteMeta(meta);
                e.WriteFile("songs/a.scd", B("my song"));
                e.WriteFile("dances/mine.pap", B("my dance"));
                e.WriteFile("common/4/eq55.atex", B("my table picture"));
            });
        env.Run();
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Equal("my song", S(env.ReadFile("songs/a.scd")));
        Assert.Equal("my dance", S(env.ReadFile("dances/mine.pap")));
        Assert.Equal("my table picture", S(env.ReadFile("common/4/eq55.atex")));
        Assert.Equal("aurora v2", S(env.ReadFile("venue/aurora.avfx")));
        Assert.Equal("table model v2", S(env.ReadFile("common/4/table.mdl")));
        var meta = env.Meta();
        Assert.Equal("songs/a.scd", Find(meta, "My Songs")["Options"]![0]!["Files"]!["sound/a.scd"]!.GetValue<string>());
        Assert.Contains(Find(meta, "Lights")["Options"]!.AsArray(), o => o!["Name"]!.GetValue<string>() == "My Dance");
    }

    [Fact] // [AC-dj-mod-autoupdate-7] [EDGE-dj-mod-autoupdate-30]
    public void EditedPictureKeptAndWarned()
    {
        using var env = Setup((_, f) => f["common/4/table.mdl"] = B("table model v2"), e => e.WriteFile("common/4/eq55.atex", B("my picture")));
        env.Run();
        Assert.Equal("my picture", S(env.ReadFile("common/4/eq55.atex")));
        Assert.Equal("table model v2", S(env.ReadFile("common/4/table.mdl")));
        Assert.Contains("table", env.Updater.Notice!.Panels);
    }

    [Fact] // [AC-dj-mod-autoupdate-8] [EDGE-dj-mod-autoupdate-64] [EDGE-dj-mod-autoupdate-67]
    public void SettingsKeptAcrossCollections()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var inherits = Guid.NewGuid();
        using var env = Setup(
            (m, _) =>
            {
                // a new group inserted before Venue, and a new option inserted before Nebula
                m["Groups"]!.AsArray().Insert(0, Group("Fog", "Single", 1, Option("None"), Option("Thick", ("vfx/fog.avfx", "venue/off.avfx"))));
                Find(m, "Venue")["Options"]!.AsArray().Insert(2, Option("Comet", ("vfx/venue.avfx", "venue/off.avfx")));
            },
            e =>
            {
                e.Penumbra.Own[a] = null;
                e.Penumbra.Choose(a, "Venue", "Nebula");
                e.Penumbra.Choose(a, "Lights", "Lasers");
                e.Penumbra.Own[b] = null;
                e.Penumbra.Choose(b, "Venue", "Aurora");
                e.Penumbra.Choose(b, "Lights", "Spots", "Lasers");
                e.Penumbra.Own[inherits] = null;
            });
        env.Run(6);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        var sa = env.Penumbra.OwnSettings(a, UpdateEnv.Dir, "", out _)!;
        var sb = env.Penumbra.OwnSettings(b, UpdateEnv.Dir, "", out _)!;
        Assert.Equal(["Nebula"], sa["Venue"]);
        Assert.Equal(["Lasers"], sa["Lights"]);
        Assert.Equal(["Thick"], sa["Fog"]);   // the new group gets its default, not Venue's shifted value
        Assert.Equal(["Aurora"], sb["Venue"]);
        Assert.Equal(["Spots", "Lasers"], sb["Lights"]);
        Assert.Null(env.Penumbra.Own[inherits]);
    }

    [Fact] // [AC-dj-mod-autoupdate-9]
    public void SkipsFromRelease1To3()
    {
        var (m1, f1) = V1();
        using var env = new UpdateEnv().Install(m1, f1);
        env.Publisher.Publish(m1, f1);
        var (m2, f2) = V1();
        f2["venue/nebula.avfx"] = B("nebula only in 2");
        env.Publisher.Publish(m2, f2, "6.46");
        var (m3, f3) = V1();
        f3["venue/nebula.avfx"] = B("nebula 3");
        env.Publisher.Publish(m3, f3, "6.47");
        env.Run();
        Assert.Equal("nebula 3", S(env.ReadFile("venue/nebula.avfx")));
        Assert.DoesNotContain(ObjectRef(Sha(B("nebula only in 2"))), env.Source.Requests);
    }

    [Fact] // [EDGE-dj-mod-autoupdate-29]
    public void RollbackReleaseApplies()
    {
        using var env = Setup((_, f) => f["venue/nebula.avfx"] = B("nebula broken"));
        env.Run();
        Assert.Equal("nebula broken", S(env.ReadFile("venue/nebula.avfx")));
        // Pickles points the channel back to release 1
        env.Publisher.WriteChannel(1);
        env.Updater.CheckNow();
        env.Run();
        Assert.Equal("nebula", S(env.ReadFile("venue/nebula.avfx")));
    }

    [Fact] // [EDGE-dj-mod-autoupdate-18]
    public void HostileManifestWritesNothing()
    {
        using var env = Setup((_, f) => f["../outside.dll"] = B("evil"));
        var before = Snapshot(env.ModFolder);
        env.Run();
        Assert.NotEqual(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.False(File.Exists(Path.Combine(env.Root, "outside.dll")));
        Assert.Equal(before, Snapshot(env.ModFolder));
    }

    [Fact] // [AC-dj-mod-autoupdate-4] [EDGE-dj-mod-autoupdate-31]
    public void EditorChangedBetweenDownloadAndApply()
    {
        using var env = Setup((_, f) =>
        {
            f["venue/nebula.avfx"] = B("nebula v2");
            f["lights/spots.avfx"] = B("spots v2");
        });
        env.Song = true;                 // stage, but don't apply yet
        env.Run(2);
        Assert.Equal(UpdatePhase.Waiting, env.Updater.Status.Phase);
        // the editor adds an option and edits a planned file, same size and write time
        var meta = env.Meta();
        Find(meta, "Venue")["Options"]!.AsArray().Add(new JsonObject { ["Name"] = "Mine", ["Files"] = new JsonObject() });
        env.WriteMeta(meta);
        var spots = Path.Combine(env.ModFolder, "lights", "spots.avfx");
        var time = File.GetLastWriteTimeUtc(spots);
        File.WriteAllBytes(spots, B("SPOTS"));
        File.SetLastWriteTimeUtc(spots, time);
        env.Song = false;
        env.Run(6);
        Assert.Equal(UpdatePhase.Applied, env.Updater.Status.Phase);
        Assert.Equal("nebula v2", S(env.ReadFile("venue/nebula.avfx")));
        Assert.Equal("SPOTS", S(env.ReadFile("lights/spots.avfx")));
        Assert.Contains(Find(env.Meta(), "Venue")["Options"]!.AsArray(), o => o!["Name"]!.GetValue<string>() == "Mine");
    }

    private static string S(byte[] b) => System.Text.Encoding.UTF8.GetString(b);

    internal static Dictionary<string, string> Snapshot(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
                 .ToDictionary(f => Path.GetRelativePath(folder, f), f => Sha(File.ReadAllBytes(f)));
}
