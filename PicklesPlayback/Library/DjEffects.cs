using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Library;

/// <summary>
/// The effect calls every DJ Pickles dance makes: its stages, booths and lights are files on these paths, so a dance without the
/// calls shows none (docs/design/dances-and-vfx.md, "The DJ mod's effects on other dances"). Pure.
/// </summary>
internal static class DjEffects
{
    /// <summary>The wings, which V6.588 calls from the Step Dance's shared timeline instead.</summary>
    public const string Wings = "vfx/pickles18.avfx";

    /// <summary>The desk of a venue's booth: every venue theme has a file here while its booth is on, and nothing else uses it, in every
    /// version with venues. So it tells whether there is a booth to stand at, without the DJ mod's group names.</summary>
    public const string Booth = "vfx/pickles22.avfx";

    /// <summary>The Step Dance's shared timeline: a mod that replaces it calls the wings there.</summary>
    public const string StepDanceTimeline = "chara/action/emote/dance_male_loop.tmb";

    /// <summary>A Step Dance's loop, the one emote that plays <see cref="StepDanceTimeline"/>.</summary>
    public static bool IsStepDance(string path) => path.EndsWith("/bt_common/emote/dance_male_loop.pap", StringComparison.OrdinalIgnoreCase);

    // The V5 VFX menu. Its Spotlights also hold the song's sound, so it must start with a dance's own sound or they echo.
    private const string V5Vfx = "vfx/alinapickle2.avfx";
    private const string Sound = "C063", Slot = "vfx/pickles";
    private const int LoopAt = 4, TimeAt = 2, WholeDance = -1;
    private const short UsualTime = 1;

    // Grouped as in those dances. Not their vfx/bpmloop-others.avfx: that one plays the song.
    private static readonly string[][] Tracks =
    [
        ["vfx/alinapickle1.avfx", V5Vfx, "vfx/alinasexy.avfx", "vfx/alinasexy2.avfx", Pickles(2)],
        [Pickles(3), Pickles(4)],
        Enumerable.Range(5, 12).Select(Pickles).ToArray(),
        Enumerable.Range(17, 14).Select(Pickles).ToArray(),
    ];

    /// <summary>Every path called, the wings' included.</summary>
    public static IReadOnlyList<string> Slots { get; } = Tracks.SelectMany(t => t).ToArray();

    private static string Pickles(int n) => $"{Slot}{n}.avfx";

    /// <summary>It makes such calls itself: a DJ Pickles dance, whichever version. Throws <see cref="WingFormatException"/> for one
    /// that can't be read.</summary>
    public static bool HasSlots(TmbTimeline t)
    {
        t.RequireReasonable();
        return Effects(t).Any(p => p.StartsWith(Slot, StringComparison.Ordinal) && p.EndsWith(".avfx", StringComparison.Ordinal)
                                   && int.TryParse(p[Slot.Length..^5], System.Globalization.NumberStyles.None, null, out _));
    }

    /// <summary>The timeline with the calls it lacks; null when it has the slots already. Throws <see cref="WingFormatException"/>
    /// for one this app can't rewrite.</summary>
    public static byte[]? AddTo(byte[] timeline, bool wings)
    {
        var t = new TmbTimeline(timeline);
        if (HasSlots(t)) return null;
        var has = Effects(t).ToHashSet(StringComparer.Ordinal);
        var music = t.Entries.FirstOrDefault(e => e.Magic == Sound && e.Fields.Count > 0 && t.Int(e, LoopAt) == WholeDance);
        short withMusic = music == null ? UsualTime : BitConverter.ToInt16(t.Bytes, music.Body + TimeAt);
        return TmbAppend.Add(t, Tracks.Select(track => (IReadOnlyList<TmbCall>)track
            .Where(p => !has.Contains(p) && (wings || p != Wings))
            .Select(p => p == Pickles(3) ? new TmbCall(p, UsualTime, 1, -1, -1, 255)
                                         : new TmbCall(p, p == V5Vfx ? withMusic : UsualTime, 1, -1, 2, -1)).ToList()).ToList());
    }

    private static IEnumerable<string> Effects(TmbTimeline t) =>
        t.Entries.Where(e => TmbTimeline.IsEffect(e.Magic)).Select(e => t.EffectPath(e).Replace('\\', '/').ToLowerInvariant());
}
