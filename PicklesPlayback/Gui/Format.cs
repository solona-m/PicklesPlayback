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

    public static string Remaining(TimeSpan known, int unknown) =>
        unknown == 0 ? $"{Time(known)} left" : $"{Time(known)} left + {unknown} song{(unknown == 1 ? "" : "s")} of unknown length";

    public static string Bpm(int? bpm) => bpm is { } b ? $"{b}" : "";

    private static readonly string[] EnergyText = ["", "1", "2", "3", "4", "5", "6", "7", "8", "9", "10"];

    public static string Energy(int? energy) => energy is >= 1 and <= 10 ? EnergyText[energy.Value] : "";
}
