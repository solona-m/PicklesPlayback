using System;
using System.Collections.Generic;

namespace PicklesPlayback.Interop;

/// <summary>
/// Who a spawned effect was played on: the spawner's epoch (bumped by <see cref="IVfxSpawner.ForgetAll"/>), the player's
/// game object address and EntityId. An effect is removed only while all three still match.
/// </summary>
public readonly record struct PlayerStamp(int Epoch, nint Address, ulong EntityId);

/// <summary>
/// Plays .avfx files on the local player as VFXEditor does (the game's ActorVfxCreate) and removes them again. Framework
/// thread only. A game update can make it <see cref="Unavailable"/>; it never throws.
/// </summary>
public interface IVfxSpawner : IDisposable
{
    /// <summary>The game functions weren't found (or failed): nothing can be played.</summary>
    bool Unavailable { get; }

    /// <summary>The epoch new stamps carry.</summary>
    int Epoch { get; }

    /// <summary>How many effects are tracked as still playing.</summary>
    int Tracked { get; }

    /// <summary>Finds the game functions and hooks the remove, once. False when unavailable.</summary>
    bool EnsureReady();

    /// <summary>Plays the game path on the local player. False when it couldn't (nothing tracked).</summary>
    bool Spawn(string gamePath, PlayerStamp stamp);

    /// <summary>
    /// Removes every tracked effect whose stamp equals <paramref name="now"/>; the others are only forgotten (no call).
    /// </summary>
    (int Removed, int Forgotten) RemoveAll(PlayerStamp now);

    /// <summary>Forgets every tracked effect without any call (another zone or character) and bumps the epoch.</summary>
    int ForgetAll();

    /// <summary>
    /// The character was redrawn, or Penumbra reloaded: forgets the effects whose removal by the game itself we might not
    /// have seen. The others are still tracked rightly, because the game's own remove goes through our hook.
    /// </summary>
    int ForgetUnverified();
}

/// <summary>
/// The spawner's bookkeeping: which effects are playing, on whom. Safe from the game's remove detour on any thread: the set
/// is locked, and <see cref="Take"/> empties it before any native call so a re-entrant remove finds nothing to do.
/// </summary>
public sealed class VfxTracker
{
    private readonly object sync = new();
    private readonly Dictionary<nint, PlayerStamp> tracked = new();
    private readonly HashSet<nint> unverified = new();   // of the tracked ones
    private int epoch;

    public int Epoch { get { lock (sync) return epoch; } }

    public int Count { get { lock (sync) return tracked.Count; } }

    /// <param name="verified">The object's own remove function is the hooked one, so <see cref="Removed"/> hears of it.</param>
    public void Add(nint vfx, PlayerStamp stamp, bool verified = true)
    {
        lock (sync)
        {
            tracked[vfx] = stamp;
            if (verified) unverified.Remove(vfx);
            else unverified.Add(vfx);
        }
    }

    /// <summary>The game removed it (the detour, after the original ran).</summary>
    public void Removed(nint vfx)
    {
        lock (sync)
        {
            tracked.Remove(vfx);
            unverified.Remove(vfx);
        }
    }

    /// <summary>Empties the set: the effects still on <paramref name="now"/>, and how many others were forgotten.</summary>
    public (List<nint> Remove, int Forgotten) Take(PlayerStamp now)
    {
        lock (sync)
        {
            var remove = new List<nint>();
            int forgotten = 0;
            foreach (var (vfx, stamp) in tracked)
                if (stamp == now && stamp.Epoch == epoch) remove.Add(vfx);
                else forgotten++;
            tracked.Clear();
            unverified.Clear();
            return (remove, forgotten);
        }
    }

    public int Forget()
    {
        lock (sync)
        {
            int n = tracked.Count;
            tracked.Clear();
            unverified.Clear();
            epoch++;
            return n;
        }
    }

    public int ForgetUnverified()
    {
        lock (sync)
        {
            int n = unverified.Count;
            foreach (var vfx in unverified) tracked.Remove(vfx);
            unverified.Clear();
            return n;
        }
    }
}
