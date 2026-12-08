using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;

namespace PicklesPlayback.Localization;

/// <summary>
/// Loads one language's string table and rebuilds the holders. Anything wrong with a table (missing, malformed, a null
/// entry, an empty message, a template that can't be formatted) ends in English, never in blanks or "#Key".
/// </summary>
internal static class PicklesLanguage
{
    /// <summary>English plus the seven translations (Proteus's set). Anything else Dalamud reports gets English.</summary>
    public static readonly string[] Shipped = ["en", "ja", "de", "fr", "zh", "ko", "es", "ru"];

    private static readonly Assembly Self = typeof(PicklesLanguage).Assembly;

    /// <summary>The language in effect, as a two-letter code.</summary>
    public static string Current { get; private set; } = "en";

    public static void Use(string? langCode) => Use(langCode, ReadEmbedded);

    private static bool started;

    internal static void Use(string? langCode, Func<string, string?> readResource)
    {
        // Strings' holders are static initializers: the first touch must happen under English, or a broken translated
        // template would fail the type initializer for good and the English fallback below could never run.
        if (!started)
        {
            started = true;
            English();
        }
        var lang = string.IsNullOrWhiteSpace(langCode) ? "en" : langCode.Trim().ToLowerInvariant();
        if (lang == "en" || Array.IndexOf(Shipped, lang) < 0)
        {
            English();
            return;
        }
        try
        {
            var json = readResource(lang);
            if (json == null || !Valid(json))
            {
                English();
                return;
            }
            CheapLoc.Loc.Setup(json, Self);
            Current = lang;
            Strings.Reload();
        }
        catch (Exception)
        {
            English();
        }
    }

    // The English templates are compile-time and tested, so this rebuild can't throw.
    private static void English()
    {
        CheapLoc.Loc.SetupWithFallbacks(Self);
        Current = "en";
        Strings.Reload();
    }

    // More arguments than any template takes; string.Format ignores the extras.
    private static readonly object[] FormatProbe = ["a", "b", "c", "d", "e", "f"];

    private sealed class Entry
    {
        [JsonProperty("message")] public string? Message { get; set; }
    }

    // CheapLoc shows "#Key" for an empty message and throws on a null table, so both count as a broken file.
    private static bool Valid(string json)
    {
        try
        {
            var map = JsonConvert.DeserializeObject<Dictionary<string, Entry?>>(json);
            if (map == null || map.Count == 0 || !map.Values.All(e => e != null && !string.IsNullOrWhiteSpace(e.Message))) return false;
            // Many templates are formatted only while drawing, so a malformed one must be caught here, not every frame.
            foreach (var (key, entry) in map)
                if (key.EndsWith(".Fmt", StringComparison.Ordinal)) _ = string.Format(entry!.Message!, FormatProbe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string? ReadEmbedded(string lang)
    {
        using var stream = Self.GetManifestResourceStream($"PicklesPlayback.Localization.{lang}.json");
        if (stream == null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
