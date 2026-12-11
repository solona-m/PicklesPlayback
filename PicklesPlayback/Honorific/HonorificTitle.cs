using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Honorific;

/// <summary>One framework update, as the title needs it.</summary>
/// <param name="SongStarted">This frame's song-start redraw happened (the engine's TakeSongStart).</param>
/// <param name="Redrawn">Any redraw this frame: a song start, Apply now or a jump.</param>
internal readonly record struct TitleFrame(bool Enabled, bool Above, PlaybackState State, bool Stopping, Song? Current,
                                           bool SongStarted, bool Redrawn, bool PlayerPresent, bool LoggedIn);

/// <summary>
/// Keeps the local player's Honorific title on the song the queue is playing (docs/design/honorific-title.md). The title
/// follows the queue's playing state, not what Penumbra has selected: set at each song-start redraw, kept through
/// switches and interruptions, gone when the queue is idle or stopping, or the DJ logs out. Calls Honorific only on a
/// change or a trigger (its Ready, the character coming back, a redraw, the setting turning on), never per frame, and
/// only while the character is present. Clears only a title it set. Framework thread only.
/// </summary>
internal sealed class HonorificTitle(IHonorificService svc, ILogSink log)
{
    private Song? shown;
    private (string Title, bool Above)? attempted;
    private bool pendingResend;
    private bool clearAfterRelogin;
    private bool lastPresent;
    private bool lastLoggedIn;
    private (Song Song, string? Text)? formatted;   // the shown song's title text, so it isn't rebuilt every frame
    private bool lastEnabled;
    private bool started;

    public bool Available => svc.Status == HonorificStatus.Available;

    public void Update(in TitleFrame f)
    {
        var events = svc.TakeEvents();
        bool refreshed = false;
        if (events.HasFlag(HonorificEvents.Disposing)) Gone();
        if (events.HasFlag(HonorificEvents.Ready))
        {
            svc.Refresh();
            refreshed = true;
            pendingResend = true;
        }
        if (!started || (f.Enabled && !lastEnabled))
        {
            if (!refreshed) svc.Refresh();
            pendingResend = true;
        }

        if (!f.LoggedIn)
        {
            // Honorific drops every IPC title at logout; a re-login (maybe on another character) sets none until a song starts.
            clearAfterRelogin |= attempted != null;
            shown = null;
            attempted = null;
            pendingResend = false;
        }
        else if (f.SongStarted) shown = f.Current;
        else if (f.State == PlaybackState.Idle || f.Stopping) shown = null;

        pendingResend |= f.Redrawn || (f.LoggedIn && f.PlayerPresent && !lastPresent);
        lastPresent = f.PlayerPresent;
        lastLoggedIn = f.LoggedIn;
        lastEnabled = f.Enabled;
        started = true;

        string? want = f.Enabled && shown != null ? TextOf(shown) : null;
        if (svc.Status != HonorificStatus.Available || !f.PlayerPresent) return;   // pending work waits

        if (want != null)
        {
            bool changed = attempted != (want, f.Above);
            if (!changed && !pendingResend && !clearAfterRelogin) return;
            attempted = (want, f.Above);
            pendingResend = false;
            clearAfterRelogin = false;
            if (!svc.SetLocalTitle(want, f.Above)) return;   // logged by the service; not retried until a trigger
            string line = $"[Pickles] Honorific title set: \"{want}\" ({(f.Above ? "above" : "below")} the name).";
            if (changed) log.Info(line);
            else log.Debug(line);
        }
        else if (attempted != null)
        {
            attempted = null;   // a throwing Honorific has no titles left either
            if (svc.ClearLocalTitle()) log.Info("[Pickles] Honorific title cleared.");
        }
        else if (clearAfterRelogin)
        {
            clearAfterRelogin = false;
            if (svc.ClearLocalTitle()) log.Debug("[Pickles] Honorific title cleared after logging back in.");
        }
    }

    private string? TextOf(Song song)
    {
        if (formatted is not { } f || !ReferenceEquals(f.Song, song)) formatted = f = (song, SongTitleText.Format(song.Parsed));
        return f.Text;
    }

    /// <summary>
    /// Unload: a best-effort clear of the title Cue-cumber set, unless Honorific is already unloading. With the character
    /// absent Honorific can't find it, so a clear would do nothing: the title stays until logout or Honorific reloads.
    /// </summary>
    public void Unload()
    {
        if (svc.TakeEvents().HasFlag(HonorificEvents.Disposing)) Gone();
        if (attempted == null || svc.Status != HonorificStatus.Available) return;
        attempted = null;
        if (!lastPresent || !lastLoggedIn)
        {
            log.Debug("[Pickles] Honorific title not cleared at unload: no character (it stays until logout or Honorific reloads).");
            return;
        }
        if (svc.ClearLocalTitle()) log.Info("[Pickles] Honorific title cleared.");
    }

    // Honorific is unloading: it drops its titles, so there is nothing of ours left to clear.
    private void Gone()
    {
        svc.MarkGone();
        attempted = null;
        clearAfterRelogin = false;
    }
}
