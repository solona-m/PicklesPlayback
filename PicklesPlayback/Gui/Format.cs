using System;

namespace PicklesPlayback.Gui;

internal static class Format
{
    public const string Unknown = "?:??";

    /// <summary>m:ss, or h:mm:ss from an hour; "?:??" when unknown.</summary>
    public static string Time(TimeSpan? t)
    {
        if (t is not { } v) return Unknown;
        if (v < TimeSpan.Zero) v = TimeSpan.Zero;
        return v.TotalHours >= 1 ? $"{(int)v.TotalHours}:{v.Minutes:00}:{v.Seconds:00}" : $"{(int)v.TotalMinutes}:{v.Seconds:00}";
    }

    /// <summary>The queue's whole length; null (library not read yet) shows "?:??".</summary>
    public static string Total(TimeSpan? known, int unknown) =>
        unknown == 0 ? $"Total {Time(known)}" : $"Total {Time(known)} + {unknown} unknown";

    public static string? TotalTooltip(int unknown) =>
        unknown == 0 ? null
        : unknown == 1 ? "1 song has no length in its name, so it isn't counted."
        : $"{unknown} songs have no length in their names, so they aren't counted.";

    /// <summary>"+" when songs still to play have no length: at least that much is left.</summary>
    public static string Left(TimeSpan? known, bool more = false) => known != null && more ? $"{Time(known)}+ left" : $"{Time(known)} left";

    public static string Bpm(int? bpm) => bpm is { } b ? $"{b}" : "";

    private static readonly string[] EnergyText = ["", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10"];

    public static string Energy(int? energy) => energy is >= 1 and <= 10 ? EnergyText[energy.Value] : "";
}
