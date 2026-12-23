using System;
using System.Threading.Tasks;
using PicklesPlayback.Honorific;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;

namespace PicklesPlayback.TitleVfx;

/// <summary>Why the scroller isn't showing, for Settings.</summary>
public enum TitleVfxProblem { None, PenumbraMissing, NoFont, FolderUnusable, PathTooLong, WriteRefused, NotApplied, Conflict }

/// <summary>One framework update, as the scroller needs it.</summary>
/// <param name="SongSwitched">A switch to a song wrote Penumbra this frame; its redraw is on a later frame (the engine's TakeSongSwitch).</param>
/// <param name="SongStarted">This frame's song-start redraw happened (the engine's TakeSongStart).</param>
/// <param name="Events">The Penumbra events the controller took this frame.</param>
/// <param name="Next">The song up next while one plays: its title is drawn ahead.</param>
internal readonly record struct TitleVfxFrame(bool Enabled, PlaybackState State, bool Stopping, Song? Current, bool SongSwitched,
                                              bool SongStarted, bool PlayerPresent, bool LoggedIn, PenumbraStatus Status,
                                              PenumbraEvents Events, Song? Next = null);

/// <summary>
/// Scrolls the playing song's title above the DJ's head (docs/design/title-scroller.md). Each song gets a new temporary
/// Penumbra mod with a new effect and a new texture path: the DJ pack's dance loops call <c>vfx/pickles20.avfx</c>,
/// which the pack leaves unmapped, and the mod maps it to that song's copy of the effect. A texture replaced under the
/// same path shows white to synced players, so nothing is ever reused. The mod is set on the frame of the switch, so
/// the song's own redraw picks it up; a title still being drawn holds that redraw a moment (<see cref="Waiting"/>). Old files go after that redraw. Framework thread only.
/// </summary>
internal sealed class TitleScroller(IPenumbraService penumbra, ITitleVfxFiles files, ITitleTextureFactory textures, ILogSink log,
                                    Func<string>? newId = null)
{
    private readonly Func<string> newId = newId ?? TitleVfxTuning.NewId;
    private string? currentId;          // the song mod Penumbra holds (or may still hold)
    private string? currentText;
    private bool trimAfterRedraw;       // delete every file but the current one after the next song-start redraw
    private bool removeAfterSilence;    // removed for Stop: the files go once the silence redraw is done
    private bool recovered;             // this session's leftover check has run
    private bool lastEnabled;
    private bool started;
    private bool applyPending;          // turned on mid-song: apply once Penumbra and the character are there
    private bool offPending;            // unticked while Penumbra or the character was away: handled once reachable
    private bool drawing;               // the song's title is being drawn
    private bool fontWaitLogged;        // "the font is still loading" logged once per wait
    private bool removeRefused;         // Penumbra refused a removal: not retried every frame, only at the next trigger
    private (Song Song, string? Text)? formatted;
    private (Song Song, string? Text)? formattedNext;
    private PenumbraStatus lastStatus = PenumbraStatus.Available;

    public TitleVfxProblem Problem { get; private set; }

    /// <summary>The song's title is being drawn: its redraw waits for it, up to <see cref="PlaybackEngine.TitleWait"/>.</summary>
    public bool Waiting => drawing;

    /// <summary>Drops the drawings not started; the task to wait for at unload, or null.</summary>
    public Task? CancelDrawing() => textures.CancelAll();

    private bool penumbraChanged;

    /// <summary>True once after the scroller changed Penumbra (its mod set, or removed): that change needs a redraw, so
    /// the song swap redraws the next switch (docs/design/song-swap.md).</summary>
    public bool TakePenumbraChanged()
    {
        bool changed = penumbraChanged;
        penumbraChanged = false;
        return changed;
    }

    public void Update(in TitleVfxFrame f)
    {
        bool wasDrawing = drawing;
        drawing = false;   // set again below only while this frame's song still waits: turned off, or no Penumbra, never holds a redraw
        offPending = !f.Enabled && (offPending || lastEnabled);   // unticked: handled once Penumbra and the character are back
        bool wentMissing = f.Status == PenumbraStatus.Missing && lastStatus != PenumbraStatus.Missing;
        lastStatus = f.Status;
        if (f.Status == PenumbraStatus.Missing && !wentMissing && (f.Events & (PenumbraEvents.Disposed | PenumbraEvents.Initialized)) == 0)
        {
            SetProblem(f.Enabled ? TitleVfxProblem.PenumbraMissing : TitleVfxProblem.None);
            lastEnabled = f.Enabled;
            ReleaseIfOffWhileMissing();
            return;   // still gone: nothing to do each frame
        }
        if (wentMissing || (f.Events & (PenumbraEvents.Disposed | PenumbraEvents.Initialized)) != 0)
        {
            // Penumbra is gone, or started again: its temporary mods went with it.
            if (currentId != null) Log("Penumbra went away; its temporary mods went with it.");
            Forget();
            files.DeleteAll();
            if (f.Status == PenumbraStatus.Missing)
            {
                SetProblem(f.Enabled ? TitleVfxProblem.PenumbraMissing : TitleVfxProblem.None);
                lastEnabled = f.Enabled;
                ReleaseIfOffWhileMissing();
                return;
            }
        }
        if (Problem == TitleVfxProblem.PenumbraMissing) SetProblem(TitleVfxProblem.None);

        bool turnedOn = f.Enabled && (!lastEnabled || !started);
        bool turnedOff = !f.Enabled && lastEnabled;
        lastEnabled = f.Enabled;
        started = true;
        applyPending = f.Enabled && (applyPending || turnedOn);
        if (turnedOn) textures.Preload();
        if (turnedOn || turnedOff || f.SongSwitched || f.SongStarted || f.Events != PenumbraEvents.None) removeRefused = false;

        if (!f.LoggedIn)
        {
            if (currentId != null) Remove("logout", deleteNow: true);
            return;
        }
        if (f.Status != PenumbraStatus.Available || !f.PlayerPresent) return;   // what's tracked waits until Penumbra is back

        if (!recovered) Recover();

        if (offPending)
        {
            if (currentId != null) Remove("the setting turned off", deleteNow: true);
            offPending = currentId != null;   // a refused removal is tried again at the next change
            textures.Release();
            SetProblem(TitleVfxProblem.None);
            return;
        }
        if (!f.Enabled) return;

        bool songActive = (f.State is PlaybackState.Switching or PlaybackState.Playing) && !f.Stopping && f.Current != null;
        // Turned on mid-song: no redraw is forced, the next one shows it. While the font loads, the song waits for it.
        if (f.SongStarted && wasDrawing)
        {
            applyPending = false;
            Log("the title wasn't ready in time; this song plays without it.");
        }
        applyPending = songActive && (f.SongSwitched || applyPending) && !Apply(f.Current!);
        if (songActive && !applyPending && f.Next != null && TextOf(f.Next, ref formattedNext) is { } ahead) textures.Prepare(ahead);

        if (f.SongStarted)
        {
            if (trimAfterRedraw)
            {
                trimAfterRedraw = false;
                files.KeepOnly(currentId);
            }
            if (currentId != null) CheckApplied();
        }

        if (f.Stopping && currentId != null)
        {
            Remove("stop", deleteNow: false);   // lands in the silence redraw
            removeAfterSilence = true;
        }
        else if (f.State == PlaybackState.Idle && !f.Stopping)
        {
            if (currentId != null) Remove("the queue is idle", deleteNow: true);
            else if (removeAfterSilence)
            {
                removeAfterSilence = false;
                files.KeepOnly(null);
            }
        }
    }

    /// <summary>Unticked while Penumbra is gone: its mods went with it, so only the fonts are left to let go.</summary>
    private void ReleaseIfOffWhileMissing()
    {
        if (!offPending || currentId != null) return;
        offPending = false;
        textures.Release();
    }

    // ------------------------------------------------------------------ apply

    /// <summary>Sets the song's mod. False only while the font is still loading or the title is being drawn: try again on a later frame.</summary>
    private bool Apply(Song song)
    {
        string text = TextOf(song, ref formatted) ?? "";
        if (currentId != null && text == currentText) return true;   // the same text: the mod in place already shows it

        TitleTexture tex;
        try
        {
            tex = textures.Build(text);
        }
        catch (Exception e)
        {
            // Never every frame: the song goes without a title, and the earlier one isn't left naming it.
            log.Warning("[Pickles] Title scroller: the title couldn't be drawn: " + LogText.Describe(e));
            if (currentId != null) Remove("the title couldn't be drawn", deleteNow: false);
            return true;
        }
        if (tex.Status == TitleTextureStatus.NotReady)
        {
            if (!fontWaitLogged) log.Debug("[Pickles] Title scroller: the font is still loading; the song waits for it.");
            fontWaitLogged = true;
            return false;
        }
        fontWaitLogged = false;
        if (tex.Status == TitleTextureStatus.Drawing)
        {
            drawing = true;
            if (currentId != null) Remove("the new title is being drawn", deleteNow: false);   // never the last song's title over this one
            return false;
        }
        switch (tex.Status)
        {
            case TitleTextureStatus.NoFont:
                SetProblem(TitleVfxProblem.NoFont);
                return true;
            case TitleTextureStatus.Empty:
                if (currentId != null) Remove("an empty title", deleteNow: false);
                return true;
        }

        var collection = penumbra.PlayerCollection();
        if (!collection.Ok)
        {
            if (currentId != null) Remove("the new title couldn't be set", deleteNow: false);   // not the last song's title over this one
            return true;
        }
        string? root = penumbra.ModDirectory();
        string id = newId();
        var written = files.Write(root, id, TitleVfxAsset.ForId(id), tex.Atex!);
        if (!written.Ok)
        {
            if (currentId != null) Remove("the new title couldn't be written", deleteNow: false);   // not the last song's title over this one
            SetProblem(written.Failure switch
            {
                TitleWriteFailure.FolderUnusable => TitleVfxProblem.FolderUnusable,
                TitleWriteFailure.PathTooLong => TitleVfxProblem.PathTooLong,
                _ => TitleVfxProblem.WriteRefused,
            });
            return true;
        }

        var set = penumbra.SetTitleVfx(collection.Id, PenumbraIpc.TitleModTagPrefix + id, written.Map);
        if (set.Outcome is SeekRedirectOutcome.Set or SeekRedirectOutcome.AddFailedAfterRemove) penumbraChanged = true;
        switch (set.Outcome)
        {
            case SeekRedirectOutcome.Set:
                currentId = id;
                currentText = text;
                trimAfterRedraw = true;
                removeAfterSilence = false;
                if (Problem is TitleVfxProblem.FolderUnusable or TitleVfxProblem.PathTooLong or TitleVfxProblem.WriteRefused or TitleVfxProblem.NoFont)
                    SetProblem(TitleVfxProblem.None);
                Log($"set for \"{text}\".");
                break;
            case SeekRedirectOutcome.RemoveFailed:
                files.Discard(id);   // the earlier mod stays, and with it its files
                Log("not changed: Penumbra refused to remove the earlier one.");
                break;
            default:
                files.Discard(id);
                if (set.Outcome == SeekRedirectOutcome.AddFailedAfterRemove)
                {
                    currentId = null;
                    currentText = null;
                    trimAfterRedraw = true;   // the earlier files go after the redraw
                }
                SetProblem(TitleVfxProblem.WriteRefused);
                Log("not set: Penumbra refused the temporary mod.");
                break;
        }
        return true;
    }

    private static string? TextOf(Song song, ref (Song Song, string? Text)? cached)
    {
        if (cached is not { } f || !ReferenceEquals(f.Song, song)) cached = f = (song, SongTitleText.Full(song.Parsed));
        return f.Text;
    }

    // ------------------------------------------------------------------ remove

    private void Remove(string why, bool deleteNow)
    {
        if (removeRefused) return;
        var r = penumbra.RemoveTitleVfx();
        if (!r.Ok)
        {
            removeRefused = true;
            Log($"not removed ({why}): Penumbra refused; it is tried again at the next change, and at unload.");
            return;
        }
        Log($"removed ({why}).");
        penumbraChanged = true;
        currentId = null;
        currentText = null;
        trimAfterRedraw = !deleteNow;   // otherwise its files go after the next song-start redraw (or the silence one)
        if (deleteNow) files.KeepOnly(null);
    }

    private void Forget()
    {
        currentId = null;
        currentText = null;
        trimAfterRedraw = false;
        removeAfterSilence = false;
        removeRefused = false;
        recovered = false;   // a restarted Penumbra can't hold an old mapping, but the check is cheap
    }

    // ------------------------------------------------------------------ checks

    /// <summary>
    /// Once a session, whatever the setting: a crash can leave a title mod in Penumbra (it lives until Penumbra restarts)
    /// that maps the slot to a file the sweep below deletes. Its tag is read back from the file name and removed first.
    /// </summary>
    private void Recover()
    {
        recovered = true;
        string? root = penumbra.ModDirectory();
        try
        {
            string? resolved = penumbra.ResolvePlayerPath(TitleVfxTuning.Trigger);
            if (files.OwnEffectId(root, resolved) is { } leftover && leftover != currentId)
                RemoveLeftover(leftover, "an earlier session's");
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Title scroller: the leftover check failed: " + LogText.Describe(e));
        }
        if (!string.IsNullOrEmpty(root)) files.SweepLeftovers(root);   // after the leftover mod is gone, never before
    }

    private void RemoveLeftover(string id, string whose)
    {
        var collection = penumbra.PlayerCollection();
        if (!collection.Ok) return;
        bool ok = penumbra.RemoveTitleVfxTag(collection.Id, PenumbraIpc.TitleModTagPrefix + id);
        if (ok) penumbraChanged = true;
        Log($"removed {whose} leftover mod: {(ok ? "OK" : "failed")}.");
    }

    /// <summary>After the song-start redraw: does the slot resolve to this song's effect?</summary>
    private void CheckApplied()
    {
        try
        {
            string? root = penumbra.ModDirectory();
            string? resolved = penumbra.ResolvePlayerPath(TitleVfxTuning.Trigger);
            string? own = files.OwnEffectId(root, resolved);
            if (own == currentId)
            {
                if (Problem is TitleVfxProblem.NotApplied or TitleVfxProblem.Conflict) SetProblem(TitleVfxProblem.None);
            }
            else if (own != null) RemoveLeftover(own, "a");   // the next redraw shows this song's
            else if (string.IsNullOrEmpty(resolved) || string.Equals(resolved, TitleVfxTuning.Trigger, StringComparison.OrdinalIgnoreCase))
                SetProblem(TitleVfxProblem.NotApplied);
            else SetProblem(TitleVfxProblem.Conflict);
        }
        catch (Exception e)
        {
            log.Debug("[Pickles] Title scroller: the check failed: " + LogText.Describe(e));
        }
    }

    private void SetProblem(TitleVfxProblem p)
    {
        if (p == Problem) return;
        Problem = p;
        if (p != TitleVfxProblem.None) Log($"problem: {p}.");
    }

    private void Log(string what) => log.Info("[Pickles] Title scroller: " + what);

    /// <summary>Unload, after Penumbra's cleanup removed the mods: the files go, and the font.</summary>
    public void Dispose()
    {
        files.DeleteAll();
        textures.Dispose();
    }
}
