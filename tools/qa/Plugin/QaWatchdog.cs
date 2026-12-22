using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Qa;

/// <summary>
/// Cleans up after an agent whose lease ran out: its song and game settings first, then the original plugin build. Never
/// swaps under a song. Settings the game can't take back yet hold the swap up for a while, not for ever: staying on a build
/// that saves nothing is worse. Whatever holds it up is said in chat, at most every ten minutes.
/// </summary>
internal sealed class QaWatchdog(LeaseStore leases, QaInstall install, string pluginFolder, Func<CancellationToken, Task<bool>> restoreAbandoned,
                                 Func<bool> settingsPending, Func<bool> songActive, Func<bool> songLeftOn, Func<string, Task> say, ILogSink log, Func<DateTimeOffset> now)
{
    public const string Owner = "(harness cleanup)";
    public static readonly TimeSpan WarnEvery = TimeSpan.FromMinutes(10), SettingsWait = TimeSpan.FromMinutes(5);

    private DateTimeOffset? endedAt, warnedAt;
    private bool saidPending, saidLeftOn;

    public async Task StepAsync(CancellationToken token)
    {
        if (leases.Live() != null) { endedAt = null; return; }
        endedAt ??= now();

        bool failed = false;
        try
        {
            bool restored = await restoreAbandoned(token).ConfigureAwait(false), pending = settingsPending();
            if (restored && !(pending && saidPending))
                log.Info("[Pickles] QA harness: the lease ended; " + (pending ? "some game settings can't go back yet." : "the game's settings are back."));
            saidPending = pending;
        }
        catch (Exception e) when (!token.IsCancellationRequested)
        {
            failed = true;
            log.Debug("[Pickles] QA harness: couldn't put the game's settings back (" + LogText.Describe(e) + ").");
        }

        if (install.Deployed() is not { } deployed || !QaInstall.SameFolder(deployed.Folder, pluginFolder)) return;
        if (songActive()) { await WarnAsync("your normal build comes back when the song ends").ConfigureAwait(false); return; }
        bool unsettled = failed || settingsPending();
        if (unsettled && now() - endedAt < SettingsWait) return;

        // Held for the swap, so nobody deploys in the middle.
        if (leases.Acquire(Owner, 1).Outcome == LeaseOutcome.Held) return;
        string? problem = null;
        try
        {
            if (unsettled) await SayAsync("[Cue-cumber] QA: a game setting couldn't be put back. Check the zone music (BGM) mute, background sound and your camera.").ConfigureAwait(false);
            // Clearing it takes a song start and a redraw: the user's to do, not something to spring on them.
            if (songLeftOn() && !saidLeftOn)
            {
                saidLeftOn = true;
                await SayAsync("[Cue-cumber] QA: a test song may still be on your character. To clear it, press Play and then Stop in Cue-cumber.").ConfigureAwait(false);
            }
            var outcome = install.Restore();   // its last write makes Dalamud load the original build
            log.Info("[Pickles] QA harness: the lease ended; original build: " + outcome + ".");
            if (outcome == RestoreOutcome.NoBackup) problem = "there is no copy of your normal build; rebuild it";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or QaException)
        {
            log.Debug("[Pickles] QA harness: couldn't put the original build back (" + LogText.Describe(e) + ").");
            problem = "your normal build couldn't be put back yet";
        }
        finally { leases.Drop(Owner); }
        if (problem != null) await WarnAsync(problem).ConfigureAwait(false);
    }

    private async Task WarnAsync(string why)
    {
        if (warnedAt is { } last && now() - last < WarnEvery) return;
        warnedAt = now();
        await SayAsync("[Cue-cumber] QA session over, but this is still a QA build: changes in Cue-cumber are not saved (" + why + ").").ConfigureAwait(false);
    }

    private async Task SayAsync(string text)
    {
        try { await say(text).ConfigureAwait(false); }
        catch (Exception e) when (e is QaException or OperationCanceledException) { /* the game is busy or unloading */ }
    }
}
