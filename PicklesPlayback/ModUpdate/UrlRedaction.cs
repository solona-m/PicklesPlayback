using System;

namespace PicklesPlayback.ModUpdate;

/// <summary>The update link holds Pickles' secret path: logs get the host only, the UI a masked form.</summary>
public static class UrlRedaction
{
    public static string Host(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Host}" : "(invalid link)";

    public static string Masked(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Host}/…" : "";
}
