using System;
using System.Collections.Generic;

namespace PicklesPlayback.Playback;

public enum SwapStep { AwaitingFile, Settling, Waiting, Started, Failed }

public enum SwapFailure { None, EmitterGone, WrongFile, NotStarted, Unavailable }

/// <summary>
/// The song swap's steps, over an <see cref="ISongEmitter"/> (docs/design/song-swap.md): wait until Penumbra resolves
/// the new file (the old song still playing), hold the dance's sound, settle a few ticks, check the file again, let the
/// sound replay, and confirm it started. Any miss is a <see cref="SwapStep.Failed"/>, after which the engine redraws.
/// A swap a command cancelled after its hold can be watched to its start or a redraw (<see cref="Watch"/>).
/// </summary>
internal sealed class SongSwapper(ISongEmitter emitter, IClock clock, Func<bool> allowed)
{
    /// <summary>The setting is on and the title scroller off: only then is a swap considered (or a "not tried" line logged).</summary>
    public bool Allowed => allowed();

    public const int SettleTicks = 3;
    public static readonly TimeSpan FileTimeout = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(2);

    private Func<bool> fileReady = () => false;
    private SwapStep step;
    private TimeSpan beganAt, resumedAt;
    private int ticks;

    /// <summary>A swap is running (from <see cref="Begin"/> to its start or failure, unless cancelled).</summary>
    public bool Active { get; private set; }

    /// <summary>Something was held and hasn't been confirmed started, forgotten or released yet.</summary>
    public bool Unsettled { get; private set; }

    /// <summary>The emitters are held now (from the hold to the resume).</summary>
    public bool Held { get; private set; }

    /// <summary>A cancelled swap's resume is being watched to its start or its deadline.</summary>
    public bool Watching { get; private set; }

    public SwapFailure LastFailure { get; private set; }

    public SongEmitterStatus Status => emitter.Status;

    /// <summary>Eligible on the emitter's side: the setting allows it, the hooks are ready, and a live local emitter
    /// plays one of <paramref name="paths"/> (returned in <paramref name="path"/>).</summary>
    public bool CanSwap(IReadOnlyCollection<string> paths, out string path)
    {
        path = "";
        if (!Allowed || emitter.Status != SongEmitterStatus.Ready) return false;
        if (emitter.CoveredPath(paths) is not { } p) return false;
        path = p;
        return true;
    }

    /// <summary>New local emitters recorded for these paths (the dance emote run's song-restart watch).</summary>
    public int Recorded(IReadOnlyCollection<string> paths) => emitter.Recorded(paths);

    /// <summary>A live local emitter (playing, loading, or held by us) plays one of these paths.</summary>
    public bool Covers(IReadOnlyCollection<string> paths) => emitter.CoveredPath(paths) != null;

    /// <summary>Starts a swap: the file wait, holding on the first tick <paramref name="ready"/> passes (maybe now).</summary>
    public void Begin(Func<bool> ready)
    {
        Watching = false;
        fileReady = ready;
        Active = true;
        LastFailure = SwapFailure.None;
        beganAt = clock.Now;
        step = SwapStep.AwaitingFile;
        if (Check()) HoldNow();
    }

    public SwapStep Tick()
    {
        if (!Active && !Watching) return step;
        if (emitter.Status != SongEmitterStatus.Ready)
        {
            if (Held) emitter.Resume();
            return Fail(SwapFailure.Unavailable);
        }
        switch (step)
        {
            case SwapStep.AwaitingFile:
                if (Check()) HoldNow();
                else if (clock.Now - beganAt >= FileTimeout) return Fail(SwapFailure.WrongFile);
                return step;
            case SwapStep.Settling:
                if (!Held) return Fail(SwapFailure.EmitterGone);   // the hold found nothing
                if (++ticks < SettleTicks) return step;
                if (!Check())
                {
                    emitter.Resume();
                    Held = false;
                    return Fail(SwapFailure.WrongFile);
                }
                Held = false;
                if (!emitter.Resume()) return Fail(SwapFailure.EmitterGone);
                resumedAt = clock.Now;
                return step = SwapStep.Waiting;
            case SwapStep.Waiting:
                if (emitter.Started)
                {
                    emitter.Forget();   // started: the emitters are the game's again (no write)
                    Settle();
                    return step = SwapStep.Started;
                }
                if (clock.Now - resumedAt >= StartTimeout) return Fail(SwapFailure.NotStarted);
                return step;
            default:
                return step;
        }
    }

    /// <summary>A command took over: the swap stops, with no game write. A hold stays <see cref="Unsettled"/>.</summary>
    public void Cancel()
    {
        Active = false;
        Watching = false;
    }

    /// <summary>Watches a cancelled swap: replays a hold now, or keeps the deadline of one already resumed.</summary>
    public void Watch()
    {
        if (!Unsettled) return;
        if (Held)
        {
            Held = false;
            bool resumed = emitter.Resume();
            resumedAt = resumed ? clock.Now : clock.Now - StartTimeout;   // gone: fail at the next tick, not 2 s of silence
        }
        step = SwapStep.Waiting;
        Watching = true;
    }

    /// <summary>A confirmed redraw replaced the emitters: end the hold without replaying.</summary>
    public void Forget()
    {
        if (!Busy) return;
        emitter.Forget();
        Settle();
    }

    /// <summary>Replays a hold (true when something was held) and ends the swap.</summary>
    public bool Release()
    {
        if (!Busy) return false;
        bool rearmed = Held && emitter.Resume();
        if (!Held) emitter.Forget();
        Settle();
        return rearmed;
    }

    private bool Busy => Active || Unsettled || Watching || Held;

    private bool Check()
    {
        try { return fileReady(); }
        catch { return false; }
    }

    private void HoldNow()
    {
        Held = emitter.Hold();
        Unsettled = true;
        ticks = 0;
        step = SwapStep.Settling;
    }

    private SwapStep Fail(SwapFailure why)
    {
        LastFailure = why;
        bool keepHold = Held;   // Unavailable already replayed it; any other failure leaves the hold to the redraw rule
        Active = false;
        Watching = false;
        Unsettled = keepHold && why != SwapFailure.Unavailable;
        if (why == SwapFailure.Unavailable) Held = false;
        if (!Held) emitter.Forget();   // nothing held: whatever was resumed is the game's again (no write)
        return step = SwapStep.Failed;
    }

    private void Settle()
    {
        Active = false;
        Watching = false;
        Unsettled = false;
        Held = false;
    }
}
