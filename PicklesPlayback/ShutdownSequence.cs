using System;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback;

/// <summary>
/// The plugin's dispose order: cancel the scan (bounded wait), stop updates, stop headphone mode's preview (its sound
/// closed, other closes waited for up to <c>SongPreview.ShutdownWait</c>), release the song swap (a held song plays
/// again and its game hooks go), clear the Honorific title Cue-cumber set and
/// release Honorific, remove Cue-cumber's own temporary settings
/// and seek temporary mod in Penumbra (its only Penumbra writes here, and no redraw), release Penumbra (the controller's
/// dispose then deletes the seek's cut files; any still held are swept at the next start), unhook the UI, remove the
/// command and windows, then write any pending config. A failing step doesn't stop the rest.
/// </summary>
internal static class ShutdownSequence
{
    public static readonly TimeSpan ScanWait = TimeSpan.FromSeconds(2);

    public static void Run(Func<Task?> cancelScan, Action stopUpdates, Action stopModUpdates, Action stopPreview, Action releaseSongSwap, Action clearHonorificTitle, Action removeTemporarySettings, Action disposePenumbra, Action unhookUi,
                           Action removeCommand, Action removeWindows, Action flushConfig, ILogSink log, TimeSpan? scanWait = null)
    {
        Step("scan", () =>
        {
            var running = cancelScan();
            try { running?.Wait(scanWait ?? ScanWait); }
            catch (AggregateException) { /* cancelled or failed: stopped either way */ }
        }, log);
        Step("updates", stopUpdates, log);
        Step("DJ mod updates", stopModUpdates, log);   // an apply in progress finishes while Penumbra is still there
        Step("headphone preview", stopPreview, log);
        Step("song swap", releaseSongSwap, log);
        Step("Honorific title", clearHonorificTitle, log);
        Step("Penumbra temporary settings", removeTemporarySettings, log);
        Step("Penumbra", disposePenumbra, log);
        Step("UI", unhookUi, log);
        Step("command", removeCommand, log);
        Step("windows", removeWindows, log);
        Step("settings", flushConfig, log);
    }

    private static void Step(string name, Action step, ILogSink log)
    {
        try { step(); }
        catch (Exception e) { log.Warning($"[Pickles] Unload step '{name}' failed: " + LogText.Describe(e)); }
    }
}
