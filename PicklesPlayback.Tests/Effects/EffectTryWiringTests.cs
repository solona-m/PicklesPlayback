using System.IO;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Effects;

/// <summary>Where the plugin hooks a try in: pinned in the source (the plugin can't be built in a test).</summary>
public class EffectTryWiringTests
{
    private static string Src(params string[] path) => File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. path]));

    [Fact] // [EDGE-cue-gates-try-effects-27]
    public void SongStart_EndNowBeforeSelect()
    {
        var engine = Src("Playback", "PlaybackEngine.cs");
        Assert.True(Needle.At(engine, "BeforeSongStart?.Invoke();") < Needle.At(engine, "var result = switcher.Select(song!, lib);"));
        Assert.Contains("controller.Engine.BeforeSongStart = () => effectTry.EndAndRemove(Effects.TryEnd.SongStarted);", Src("Plugin.cs"));
    }

    [Fact] // [EDGE-cue-gates-try-effects-29][EDGE-cue-gates-try-effects-30][EDGE-cue-gates-try-effects-72]
    public void AddOrUninstallRequest_EndsTryFirst_GateAndClearEndThenRemove()
    {
        var service = Src("Effects", "EffectService.cs");
        int add = Needle.At(service, "public bool Add(CatalogueEffect e)");
        Assert.True(Needle.At(service, "Tryer?.Stop(TryEnd.ChangeRequested);", add) < Needle.At(service, "updater.RequestEffect(", add));
        int remove = Needle.At(service, "public bool Uninstall(");
        Assert.True(Needle.At(service, "Tryer?.Stop(TryEnd.ChangeRequested);", remove) < Needle.At(service, "updater.RequestEffect(", remove));
        var plugin = Src("Plugin.cs");
        Assert.Contains("ClearEffectTry = () => effectTry?.EndAndRemove(Effects.TryEnd.Applying) ?? true,", plugin);
        // EndAndRemove: EndNow (despawn or forget) first, the mod after
        var tryer = Src("Effects", "EffectTry.cs");
        int end = Needle.At(tryer, "public bool EndAndRemove(");
        Assert.True(Needle.At(tryer, "EndNow(r);", end) < Needle.At(tryer, "host.Penumbra.RemoveEffectTryAll();", end));
        // the updater never removes the mod itself: only through ClearEffectTry
        Assert.DoesNotContain("RemoveEffectTryAll", Src("ModUpdate", "ModUpdater.cs"));
        Assert.DoesNotContain("RemoveEffectTryAll", Src("ModUpdate", "ModUpdater.Effects.cs"));
        Assert.DoesNotContain("RemoveEffectTryAll", Src("ModUpdate", "ObjectStore.cs"));
        Assert.Contains("BeforeClear = host.ClearEffectTry", Src("ModUpdate", "ModUpdater.cs"));
    }

    [Fact] // [AC-cue-gates-try-effects-14][EDGE-cue-gates-try-effects-60][EDGE-cue-gates-try-effects-63]
    public void Plugin_TicksTheTry_AlwaysOn_ReadmeNote()
    {
        var plugin = Src("Plugin.cs");
        Assert.Contains("try { effectTry.Tick(); }", plugin);
        Assert.DoesNotContain("TryEffects", plugin);   // always on: no setting
        Assert.Contains("OnFrameworkThread = () => Framework.IsInFrameworkUpdateThread,", plugin);
        Assert.Contains("ClientState.TerritoryChanged -= OnTerritoryChanged;", plugin);
        Assert.DoesNotContain("TryEffects", Src("Gui", "SettingsWindow.cs"));
        Assert.Contains("public override void OnClose() => vm.WindowClosed();", Src("Gui", "EffectBrowserWindow.cs"));
        var readme = File.ReadAllText(Path.Combine(PlayEmoteTests.SourceRoot(), "..", "README.md"));
        Assert.Contains("Click an effect's picture to play it on your character", readme);
        Assert.DoesNotContain("Try effects on your character", readme);
    }
}
