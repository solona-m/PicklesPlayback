using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Library;

/// <summary>
/// The music a dance brings itself, from its file's timeline (docs/design/dances-and-vfx.md, "A dance's own music"): a sound
/// entry that runs as long as the dance does. A sound of a set length may be an effect (a clap, a voice) and is never music. Pure.
/// </summary>
internal static class DanceMusic
{
    private const string Sound = "C063";
    private const int LoopAt = 4, WholeDance = -1;
    private const int MaxPath = 255, MaxPaths = 8, MaxSounds = 1024;   // real dances have a few dozen sounds and effects

    /// <summary>The game paths of a timeline's music, in file order; none when it already plays the DJ song (bpm*).
    /// Throws <see cref="WingFormatException"/> for a timeline this app can't read.</summary>
    public static IReadOnlyList<string> Of(byte[] timeline)
    {
        var t = new TmbTimeline(timeline);
        var music = new List<string>();
        var sounds = t.Entries.Where(e => e.Fields.Count > 0 && (e.Magic == Sound || TmbTimeline.IsEffect(e.Magic))).Take(MaxSounds + 1).ToList();
        if (sounds.Count > MaxSounds) return Array.Empty<string>();
        foreach (var e in sounds)
        {
            if (t.Data(e, e.Fields[0]).Length > MaxPath) continue;   // no real path, and not worth decoding
            string path = t.EffectPath(e);   // the entry's first field, for a sound too
            if (path[(path.LastIndexOf('/') + 1)..].StartsWith("bpm", StringComparison.OrdinalIgnoreCase)) return Array.Empty<string>();
            if (e.Magic != Sound || t.Int(e, LoopAt) != WholeDance || !ValidPath(path)) continue;
            path = path.ToLowerInvariant();
            if (music.Count < MaxPaths && !music.Contains(path)) music.Add(path);
        }
        return music;
    }

    /// <summary>A path a stranger's file names, before it goes to Penumbra, which refuses a whole map for one bad path. The
    /// game's own music (music/) is never a dance's.</summary>
    public static bool ValidPath(string path) =>
        path.Length is > 4 and <= MaxPath && path.EndsWith(".scd", StringComparison.OrdinalIgnoreCase) && path.Contains('/')
        && path.All(c => c is > ' ' and < '\x7f' and not ('\\' or ':' or '|' or '?' or '*' or '"' or '<' or '>') || c == ' ')
        && path.Split('/').All(s => s.Trim() is not ("" or "." or ".."))
        && !path.StartsWith("music/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The option's own files that are a dance emote's loop: the ones that hold its music. An intro's is left alone,
    /// or the song would start twice.</summary>
    public static IEnumerable<KeyValuePair<string, string>> LoopFiles(CueOption option, Func<string, bool> isDanceLoop) =>
        (option.DanceFiles ?? new Dictionary<string, string>()).Where(f => isDanceLoop(f.Key));

    /// <summary>Of a file's music paths, the one it plays: the first the mod brings a sound for, else the first. One only, or
    /// the song would play twice at once.</summary>
    public static string? Pick(IReadOnlyList<string> music, CueMod mod) => music.FirstOrDefault(mod.Sounds.Contains) ?? music.FirstOrDefault();
}
