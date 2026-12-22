using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Interop;

/// <summary>Raw access to an AVFX sound emitter's fields (the game's memory, or a fake in tests).</summary>
internal interface IEmitterMemory
{
    float GetPlayTime(nint emitter);
    void SetPlayTime(nint emitter, float value);
    nint GetClip(nint emitter);
    /// <summary>The sound is playing or still loading (a finished sound can outlive its emitter's interest in it).</summary>
    bool IsClipActive(nint clip);
    void ClearClip(nint emitter);
    void StopClip(nint clip);
}

/// <summary>One known emitter: its sound's game path, Captured/Held/Resumed, its clip (0: none), and whether that plays or loads.</summary>
internal readonly record struct SongEmitterInfo(string Path, string State, nint Clip, bool Playing);

/// <summary>
/// The local player's <c>bpm*.scd</c> sound emitters the cue-play hook has seen, and the song swap's hold on them
/// (docs/design/song-swap.md). Pure: every game read and write goes through <see cref="IEmitterMemory"/>. Capture is
/// passive; nothing is written unless Cue-cumber holds a swap. <see cref="OnCue"/> and <see cref="OnDestroy"/> run on
/// the game's threads, everything else on the framework thread; one lock guards the entries, and clips are stopped
/// after it is released.
/// </summary>
internal sealed class SongEmitterRegistry(IEmitterMemory memory)
{
    private enum EntryState { Captured, Held, Resumed }

    private sealed class Entry(string path, nint stamp)
    {
        public readonly string Path = path;
        public readonly nint Stamp = stamp;
        public EntryState State;
    }

    private readonly object gate = new();
    private readonly Dictionary<nint, Entry> entries = new();
    private readonly Dictionary<string, int> recorded = new(StringComparer.OrdinalIgnoreCase);
    private bool holding;

    public int Count { get { lock (gate) return entries.Count; } }

    public bool Holding { get { lock (gate) return holding; } }

    /// <summary>Detour: the dance's sound cue for a local bpm emitter. Records a new one (held at once during a hold) and
    /// holds again a held one the game is about to replay.</summary>
    public void OnCue(nint emitter, string path, nint stamp)
    {
        lock (gate)
        {
            if (entries.TryGetValue(emitter, out var known))
            {
                if (known.State == EntryState.Held && memory.GetPlayTime(emitter) >= 0) memory.SetPlayTime(emitter, -1);
                return;
            }
            var e = new Entry(path, stamp);
            entries[emitter] = e;
            recorded[path] = recorded.GetValueOrDefault(path) + 1;
            if (holding)
            {
                memory.SetPlayTime(emitter, -1);
                e.State = EntryState.Held;
            }
        }
    }

    /// <summary>How many new emitters were recorded for these paths since the hooks went in. A known emitter (a swap's own
    /// resume) never counts; Clear and Prune leave the counts alone, so the number only grows (dance-vfx-swap.md).</summary>
    public int Recorded(IReadOnlyCollection<string> gamePaths)
    {
        lock (gate) return gamePaths.Distinct(StringComparer.OrdinalIgnoreCase).Sum(p => recorded.GetValueOrDefault(p));
    }

    /// <summary>Detour: the game destroyed this emitter.</summary>
    public void OnDestroy(nint emitter)
    {
        lock (gate) entries.Remove(emitter);
    }

    /// <summary>The element of <paramref name="gamePaths"/> a live entry plays (a playing or loading clip, or held or
    /// resumed by us), or null.</summary>
    public string? CoveredPath(IReadOnlyCollection<string> gamePaths)
    {
        foreach (var (_, path, owned, clip) in Snapshot())
        {
            if (!owned && !Active(clip)) continue;   // the game's sound is asked about outside the lock
            foreach (var p in gamePaths)
                if (string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return p;
        }
        return null;
    }

    /// <summary>The entries as (emitter, path, held or resumed by us, clip), read under the lock.</summary>
    private List<(nint Address, string Path, bool Owned, nint Clip)> Snapshot()
    {
        lock (gate)
        {
            var list = new List<(nint, string, bool, nint)>(entries.Count);
            foreach (var (address, e) in entries) list.Add((address, e.Path, e.State != EntryState.Captured, memory.GetClip(address)));
            return list;
        }
    }

    /// <summary>Every entry as it is now, for diagnostics. Reads only.</summary>
    public IReadOnlyList<SongEmitterInfo> Describe()
    {
        List<(string Path, string State, nint Clip)> list;
        lock (gate) list = entries.Select(e => (e.Value.Path, e.Value.State.ToString(), memory.GetClip(e.Key))).ToList();
        return list.Select(e => new SongEmitterInfo(e.Path, e.State, e.Clip, Active(e.Clip))).ToList();   // the game is asked outside the lock
    }

    private bool Active(nint clip) => clip != 0 && memory.IsClipActive(clip);

    /// <summary>Holds every live entry: its clip stopped and cleared, PlayTime -1. Already-held entries are left alone.
    /// True when any entry is held afterwards.</summary>
    public bool Hold()
    {
        // Which captured sounds are playing is asked outside the lock (native calls); the hold re-checks the clip.
        var playing = new HashSet<nint>();
        foreach (var (address, _, owned, clip) in Snapshot())
            if (!owned && Active(clip)) playing.Add(address);
        var clips = new List<nint>();
        bool any;
        lock (gate)
        {
            holding = true;
            any = false;
            foreach (var (address, e) in entries)
            {
                if (e.State == EntryState.Held) { any = true; continue; }
                nint clip = memory.GetClip(address);
                if (e.State == EntryState.Captured && (clip == 0 || !playing.Contains(address))) continue;
                if (clip != 0)
                {
                    memory.ClearClip(address);
                    clips.Add(clip);
                }
                memory.SetPlayTime(address, -1);
                e.State = EntryState.Held;
                any = true;
            }
            if (!any) holding = false;
        }
        foreach (var c in clips) memory.StopClip(c);
        return any;
    }

    /// <summary>Lets the held entries play again from the start (PlayTime 0) and ends the hold. False when none was held.</summary>
    public bool Resume()
    {
        lock (gate)
        {
            holding = false;
            bool any = false;
            foreach (var (address, e) in entries)
            {
                if (e.State != EntryState.Held) continue;
                if (memory.GetClip(address) == 0) memory.SetPlayTime(address, 0);   // never restart one already playing
                e.State = EntryState.Resumed;
                any = true;
            }
            return any;
        }
    }

    /// <summary>A resumed entry has a clip again.</summary>
    public bool Started
    {
        get
        {
            lock (gate)
            {
                foreach (var (address, e) in entries)
                    if (e.State == EntryState.Resumed && memory.GetClip(address) != 0) return true;
                return false;
            }
        }
    }

    /// <summary>Ends the hold without any write (a redraw replaced the emitters).</summary>
    public void Forget()
    {
        lock (gate)
        {
            holding = false;
            foreach (var e in entries.Values) e.State = EntryState.Captured;
        }
    }

    /// <summary>Drops entries captured for another player address (no writes).</summary>
    public void Prune(nint playerAddress)
    {
        lock (gate)
        {
            var gone = new List<nint>();
            foreach (var (address, e) in entries)
                if (e.Stamp != playerAddress) gone.Add(address);
            foreach (var a in gone) entries.Remove(a);
            if (entries.Count == 0) holding = false;
        }
    }

    /// <summary>Drops every entry (no writes): a territory change or logout.</summary>
    public void Clear()
    {
        lock (gate)
        {
            entries.Clear();
            holding = false;
        }
    }


}
