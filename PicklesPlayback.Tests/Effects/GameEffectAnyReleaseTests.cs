using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using PicklesPlayback.Effects;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>
/// A game effect (one option, a swap to the game's own .avfx, no files, no helpers) doesn't depend on the DJ mod's release:
/// it can be added from an effect list made for another release. Pickles' own effects can't.
/// </summary>
public class GameEffectAnyReleaseTests
{
    private const string Meditate = "0000000a-0000-0000-0000-0000000000aa";

    /// <summary>A game effect as published in 6.58-game-loops; with <paramref name="keepFiles"/>, one that also ships files.</summary>
    private static string PublishGameEffect(EffectEnv env, bool keepFiles = false)
    {
        var m = env.World.Manifest(EffectWorld.Nebula);
        var option = (JsonObject)m.Option.DeepClone();
        option["Id"] = Meditate;
        option["Name"] = "Meditate";
        List<PackageFile> files = keepFiles ? m.Files.ToList() : [];
        if (!keepFiles) option.Remove("Files");
        option["FileSwaps"] = new JsonObject { ["vfx/alinapickle2.avfx"] = "vfx/action/ab_2kt008/eff/ab_2kt008c1t.avfx" };
        env.Publish(m with { OptionId = Meditate, Option = option, Helpers = [], SharedHelpers = [], Files = files,
                             ContentHash = EffectManifestFormat.ContentHash(option, [], [], files) }, section: EffectSection.Untested);
        return Meditate;
    }

    [Fact]
    public void OtherReleasesList_GameEffectAddable_PicklesEffectsStillBlocked()
    {
        using var env = new EffectEnv();
        var id = PublishGameEffect(env);
        var info = InstalledEffects.Classify(env.Catalogue, env.World.Slim, _ => true, new Dictionary<string, EffectRecord>(), "6.585", EventCopyState.Clean);
        Assert.True(info[id].CanAdd);
        Assert.Equal(EffectRefusal.None, info[id].AddBlocked);
        Assert.False(info[EffectWorld.Aurora].CanAdd);
        Assert.Equal(EffectRefusal.VersionMismatch, info[EffectWorld.Aurora].AddBlocked);
    }

    [Fact]
    public void OtherReleasesList_GameEffectAdded()
    {
        using var env = new EffectEnv();
        var id = PublishGameEffect(env);
        var other = env.Catalogue with { Version = "6.587" };
        Assert.True(env.Updater.RequestEffect(new EffectRequest(EffectAction.Add, id, "Meditate", other.Find(id), other)));
        Assert.Equal(EffectPhase.Applied, env.Run().Phase);
        Assert.True(MetaIndexView.HasOption(env.Meta(), id));
    }

    [Fact]
    public void OtherReleasesList_PackageWithFiles_RefusedAfterReadingIt()
    {
        // listed as a game effect, but its package ships files: those were made for the list's release
        using var env = new EffectEnv();
        var id = PublishGameEffect(env, keepFiles: true);
        var other = env.Catalogue with { Version = "6.587" };
        env.Updater.RequestEffect(new EffectRequest(EffectAction.Add, id, "Meditate", other.Find(id), other));
        Assert.Equal(EffectRefusal.VersionMismatch, env.Run().Refusal);
        Assert.False(MetaIndexView.HasOption(env.Meta(), id));
    }
}
