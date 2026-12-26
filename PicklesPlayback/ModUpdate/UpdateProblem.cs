using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate;

/// <summary>Why an update step failed. Logs and the UI show only these codes, never exception text (it can hold the link).</summary>
public enum UpdateProblem
{
    None,
    Network,
    Timeout,
    NotFound,
    NotAChannel,
    BadManifest,
    ShaMismatch,
    DiskFull,
    Locked,
    Unsupported,
    WrongMod,
    UnsafePath,
    MetaRewritten,
    NotLoaded,
    Failed,
}

/// <summary>An update step failed for a known reason.</summary>
public sealed class UpdateException(UpdateProblem problem, string? detail = null) : Exception(problem.ToString())
{
    public UpdateProblem Problem { get; } = problem;

    /// <summary>Safe to log: never a URL or a path from the link.</summary>
    public string? Detail { get; } = detail;
}

public static class UpdateProblems
{
    public static UpdateProblem From(Exception e) => e switch
    {
        UpdateException u => u.Problem,
        TaskCanceledException or TimeoutException => UpdateProblem.Timeout,
        HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone or HttpStatusCode.Forbidden } => UpdateProblem.NotFound,
        HttpRequestException or WebException or UriFormatException => UpdateProblem.Network,
        IOException io when IsDiskFull(io) => UpdateProblem.DiskFull,
        IOException or UnauthorizedAccessException => UpdateProblem.Locked,
        _ => UpdateProblem.Failed,
    };

    /// <summary>"HTTP 429" when the site answered with an error. The number alone: it tells a busy site from a dropped connection, and holds no link.</summary>
    public static string? Http(Exception e) => e is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : null;

    private static bool IsDiskFull(IOException e) => (e.HResult & 0xFFFF) is 0x70 or 0x27;   // ERROR_DISK_FULL, ERROR_HANDLE_DISK_FULL
}
