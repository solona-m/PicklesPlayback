using System;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback;

/// <summary>
/// The plugin's dispose order: cancel the scan (bounded wait), stop updates, release Penumbra, unhook the UI, remove
/// the command and windows, then write any pending config. No Penumbra writes; a failing step doesn't stop the rest.
/// </summary>
internal static class ShutdownSequence
{
    public static readonly TimeSpan ScanWait = TimeSpan.FromSeconds(2);

    public static void Run(Func<Task?> cancelScan, Action stopUpdates, Action disposePenumbra, Action unhookUi,
                           Action removeCommand, Action removeWindows, Action flushConfig, ILogSink log, TimeSpan? scanWait = null)
    {
        Step("scan", () =>
        {
            var running = cancelScan();
            try { running?.Wait(scanWait ?? ScanWait); }
            catch (AggregateException) { /* cancelled or failed: stopped either way */ }
        }, log);
        Step("updates", stopUpdates, log);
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
