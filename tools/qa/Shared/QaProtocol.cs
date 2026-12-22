using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.Qa;

/// <summary>
/// The in-game QA harness's wire format (docs/qa-harness.md): one JSON line each way over a named pipe only this Windows
/// user can open. Compiled into the plugin only with <c>-p:QaHarness=true</c>, and always into the CLI and the tests.
/// </summary>
internal static class QaProtocol
{
    public const int Version = 1;
    public const int MaxRequestBytes = 64 * 1024;
    public const int MaxReplyBytes = 8 * 1024 * 1024;
    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    public const string NoSaveWarning =
        "While a harness build is loaded, nothing changed in Cue-cumber (queue, saved queues, settings) is saved. Tell the user before they edit anything.";

    public static string PipeName(int gamePid) => "cue-qa-" + gamePid;

    /// <summary>The next line, without its newline. Null at the end of the stream; throws <see cref="QaException"/>
    /// (<c>too-large</c>) past <paramref name="max"/> bytes.</summary>
    public static async Task<string?> ReadLineAsync(Stream stream, int max, CancellationToken token)
    {
        var line = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            int n = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (n == 0) return line.Length == 0 ? null : Encoding.UTF8.GetString(line.ToArray());
            int end = Array.IndexOf(buffer, (byte)'\n', 0, n);
            line.Write(buffer, 0, end >= 0 ? end : n);
            if (line.Length > max) throw new QaException(QaError.TooLarge, $"over {max} bytes");
            if (end >= 0) return Encoding.UTF8.GetString(line.ToArray());
        }
    }

    public static async Task WriteLineAsync(Stream stream, JsonObject message, CancellationToken token)
    {
        await stream.WriteAsync(Encoding.UTF8.GetBytes(message.ToJsonString() + "\n"), token).ConfigureAwait(false);
        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    public static JsonObject Ok(JsonNode? data) => new() { ["ok"] = true, ["data"] = data };

    public static JsonObject Fail(string error, string message) => new() { ["ok"] = false, ["error"] = error, ["message"] = message };
}

internal static class QaError
{
    public const string BadRequest = "bad-request", TooLarge = "too-large", UnknownOp = "unknown-op", NoLease = "no-lease",
                        NoSession = "no-session", UserPlaying = "user-playing", PreviewPlaying = "preview-playing",
                        NotReady = "not-ready", Refused = "refused", Timeout = "timeout", Failed = "failed";
}

/// <summary>A refusal with a code from <see cref="QaError"/>: it becomes the reply, never a crash.</summary>
internal sealed class QaException(string error, string message) : Exception(message)
{
    public string Error { get; } = error;
}

internal sealed record QaRequest(string Op, string? Owner, JsonObject Args)
{
    public JsonObject ToJson() => new() { ["v"] = QaProtocol.Version, ["op"] = Op, ["owner"] = Owner, ["args"] = Args.DeepClone() };

    public static QaRequest Parse(string line)
    {
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o) throw new QaException(QaError.BadRequest, "the request must be a JSON object");
            if ((int?)o["v"] != QaProtocol.Version) throw new QaException(QaError.BadRequest, $"this harness speaks protocol version {QaProtocol.Version}");
            if ((string?)o["op"] is not { Length: > 0 } op) throw new QaException(QaError.BadRequest, "no op");
            return new QaRequest(op, (string?)o["owner"], o["args"] as JsonObject ?? new JsonObject());
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new QaException(QaError.BadRequest, "not a valid request: " + e.GetType().Name);
        }
    }

    public string Text(string name) => Get<string>(name) is { Length: > 0 } s ? s : throw new QaException(QaError.BadRequest, $"'{name}' is missing");

    public bool Flag(string name) => Get<bool?>(name) ?? throw new QaException(QaError.BadRequest, $"'{name}' must be true or false");

    /// <summary>The argument, or default when absent; a wrong type is <c>bad-request</c>.</summary>
    public T? Get<T>(string name)
    {
        try { return Args[name] is { } n ? n.GetValue<T>() : default; }
        catch (Exception e) when (e is InvalidOperationException or FormatException) { throw new QaException(QaError.BadRequest, $"'{name}' has the wrong type"); }
    }
}
