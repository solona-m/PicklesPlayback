using System;
using System.Collections.Generic;
using System.Numerics;

namespace PicklesPlayback.Library;

/// <summary>
/// Camelot wheel notation, ported from the editor's Utils/Camelot.cs. Minor keys are the A ring, major the B ring:
/// Am -> 8A, C -> 8B.
/// </summary>
internal static class Camelot
{
    // Pitch class (C=0..B=11) -> number on the major ring; the minor ring is the same table a minor third up.
    private static readonly int[] MajorNumbers = { 8, 3, 10, 5, 12, 7, 2, 9, 4, 11, 6, 1 };

    private static readonly string[] NoteNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

    private static readonly Dictionary<string, int> PitchClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["C"] = 0, ["C#"] = 1, ["Db"] = 1, ["D"] = 2, ["D#"] = 3, ["Eb"] = 3, ["E"] = 4, ["F"] = 5,
        ["F#"] = 6, ["Gb"] = 6, ["G"] = 7, ["G#"] = 8, ["Ab"] = 8, ["A"] = 9, ["A#"] = 10, ["Bb"] = 10, ["B"] = 11,
    };

    internal static bool TryParse(string? key, out int number, out bool minor)
    {
        number = 0;
        minor = false;
        if (string.IsNullOrWhiteSpace(key)) return false;

        // "F#m"/"F#" and the older "F# Minor"/"F# Major" spellings both occur in names.
        string root = key.Trim();
        if (root.EndsWith(" Minor", StringComparison.OrdinalIgnoreCase)) { minor = true; root = root[..^6].TrimEnd(); }
        else if (root.EndsWith(" Major", StringComparison.OrdinalIgnoreCase)) root = root[..^6].TrimEnd();
        else if (root.EndsWith('m')) { minor = true; root = root[..^1]; }

        if (!PitchClasses.TryGetValue(root, out int pitchClass)) { minor = false; return false; }
        number = minor ? MajorNumbers[(pitchClass + 3) % 12] : MajorNumbers[pitchClass];
        return true;
    }

    /// <summary>"F#m" -> "11A". Null when the key is missing or unrecognised.</summary>
    internal static string? Code(string? key) => TryParse(key, out int n, out bool minor) ? CodeOf(n, minor) : null;

    internal static string CodeOf(int number, bool minor) => $"{number}{(minor ? 'A' : 'B')}";

    /// <summary>"8A" -> 8, minor. Accepts 1A..12B only.</summary>
    internal static bool TryParseCode(string? code, out int number, out bool minor)
    {
        number = 0;
        minor = false;
        if (string.IsNullOrWhiteSpace(code)) return false;
        string c = code.Trim();
        if (c.Length < 2) return false;
        char ring = char.ToUpperInvariant(c[^1]);
        if (ring != 'A' && ring != 'B') return false;
        if (!int.TryParse(c[..^1], System.Globalization.NumberStyles.None, null, out number) || number < 1 || number > 12)
        {
            number = 0;
            return false;
        }
        minor = ring == 'A';
        return true;
    }

    /// <summary>All 24 codes: 1A, 1B, 2A, 2B, ... 12B.</summary>
    internal static readonly IReadOnlyList<string> AllCodes = BuildAllCodes();

    private static List<string> BuildAllCodes()
    {
        var all = new List<string>(24);
        for (int n = 1; n <= 12; n++) { all.Add(CodeOf(n, true)); all.Add(CodeOf(n, false)); }
        return all;
    }

    /// <summary>The code, its neighbours on the same ring, then its relative major/minor. Empty for a bad code.</summary>
    internal static IReadOnlyList<string> Compatible(string code)
    {
        if (!TryParseCode(code, out int n, out bool minor)) return Array.Empty<string>();
        int down = n == 1 ? 12 : n - 1, up = n == 12 ? 1 : n + 1;
        return new[] { CodeOf(n, minor), CodeOf(down, minor), CodeOf(up, minor), CodeOf(n, !minor) };
    }

    /// <summary>"8A" -> "Am", "8B" -> "C". Null for a bad code.</summary>
    internal static string? KeyName(string code)
    {
        if (!TryParseCode(code, out int n, out bool minor)) return null;
        for (int p = 0; p < 12; p++)
        {
            int number = minor ? MajorNumbers[(p + 3) % 12] : MajorNumbers[p];
            if (number == n) return NoteNames[p] + (minor ? "m" : "");
        }
        return null;
    }

    /// <summary>Zig-zag position on the wheel (1A, 1B, 2B, 2A, 3A, ...); unknown codes sort last.</summary>
    internal static int SortIndex(string? code)
    {
        if (!TryParseCode(code, out int number, out bool minor)) return int.MaxValue;
        bool minorFirst = number % 2 == 1;
        return (number - 1) * 2 + (minor == minorFirst ? 0 : 1);
    }

    /// <summary>Hue steps 30 degrees per number with 12 at cyan; the minor ring is paler. Light enough for dark text.</summary>
    internal static Vector4 WheelColor(int number, bool minor)
    {
        if (number < 1 || number > 12) return new Vector4(0.5f, 0.5f, 0.5f, 1f);
        double hue = (180.0 - number * 30.0 + 360.0) % 360.0;
        return minor ? FromHsl(hue, 0.55, 0.78) : FromHsl(hue, 0.85, 0.70);
    }

    internal static Vector4 WheelColor(string? code) =>
        TryParseCode(code, out int n, out bool minor) ? WheelColor(n, minor) : new Vector4(0.5f, 0.5f, 0.5f, 1f);

    internal static double Hue(int number) => (180.0 - number * 30.0 + 360.0) % 360.0;

    internal static Vector4 FromHsl(double h, double s, double l)
    {
        double c = (1 - Math.Abs(2 * l - 1)) * s;
        double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
        double m = l - c / 2;
        (double r, double g, double b) = (h / 60.0) switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return new Vector4((float)(r + m), (float)(g + m), (float)(b + m), 1f);
    }
}
