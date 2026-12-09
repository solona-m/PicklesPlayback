using System;
using System.Text.RegularExpressions;

namespace PicklesPlayback.Logging;

/// <summary>Text safe to show or log: absolute paths are cut to their last segment (mod roots can sit under C:\Users\name).</summary>
/// <remarks>A drive letter right after another letter is not a drive: "https://" stays a URL.</remarks>
internal static class LogText
{
    private static readonly Regex AbsolutePath = new(@"(?:(?<![A-Za-z])[A-Za-z]:[\\/]|\\\\)[^""'<>|\r\n]*", RegexOptions.CultureInvariant);

    public static string Describe(Exception e) => $"{e.GetType().Name}: {StripPaths(e.Message)}";

    public static string StripPaths(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        return AbsolutePath.Replace(text, m =>
        {
            string p = m.Value.TrimEnd(' ', '.', ',', ';', ':');
            string tail = m.Value[p.Length..];
            int cut = Math.Max(p.LastIndexOf('\\'), p.LastIndexOf('/'));
            string leaf = cut >= 0 && cut < p.Length - 1 ? p[(cut + 1)..] : "";
            return (leaf.Length > 0 ? "…\\" + leaf : "…") + tail;
        });
    }
}
