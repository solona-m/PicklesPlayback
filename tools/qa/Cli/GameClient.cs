using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json.Nodes;

namespace PicklesPlayback.Qa;

/// <summary>The harness couldn't be reached at all (no harness build loaded, or the game is busy or gone).</summary>
internal sealed class QaUnreachableException(string message) : Exception(message);

/// <summary>Sends one operation to the game. Throws <see cref="QaException"/> for a refusal.</summary>
internal interface IQaClient
{
    Task<JsonNode?> SendAsync(string op, JsonObject? args = null);
}

internal sealed class GameClient(int pid, string? owner) : IQaClient
{
    private static readonly TimeSpan Connect = TimeSpan.FromSeconds(3), Busy = TimeSpan.FromSeconds(20), Reply = TimeSpan.FromSeconds(40);

    public async Task<JsonNode?> SendAsync(string op, JsonObject? args = null)
    {
        string? line;
        using var pipe = new NamedPipeClientStream(".", QaProtocol.PipeName(pid), PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            await ConnectAsync(pipe);
            using var limit = new CancellationTokenSource(Reply);
            await QaProtocol.WriteLineAsync(pipe, new QaRequest(op, owner, args ?? []).ToJson(), limit.Token);
            line = await QaProtocol.ReadLineAsync(pipe, QaProtocol.MaxReplyBytes, limit.Token);
        }
        catch (Exception e) when (e is TimeoutException or IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            throw new QaUnreachableException(Exists() ? $"the harness in the game (process {pid}) is there but didn't answer (busy with another command?): {e.GetType().Name}"
                                                      : $"no harness is loaded in the game (process {pid}): run deploy");
        }
        if (line == null) throw new QaUnreachableException("the harness hung up without an answer");
        var reply = JsonNode.Parse(line)!.AsObject();
        if ((bool?)reply["ok"] == true) return reply["data"]?.DeepClone();
        throw new QaException((string?)reply["error"] ?? QaError.Failed, (string?)reply["message"] ?? "");
    }

    // It serves one command at a time. While its pipe exists it is only busy, and worth waiting for longer.
    private async Task ConnectAsync(NamedPipeClientStream pipe)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            try { await pipe.ConnectAsync(Connect, CancellationToken.None); return; }
            catch (TimeoutException) when (clock.Elapsed < Busy && Exists()) { /* still busy */ }
        }
    }

    private bool Exists()
    {
        try { return Directory.EnumerateFiles(@"\\.\pipe\").Any(p => p.EndsWith("\\" + QaProtocol.PipeName(pid), StringComparison.OrdinalIgnoreCase)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    public static IReadOnlyList<int> GamePids()
    {
        var found = Process.GetProcessesByName("ffxiv_dx11");
        try { return found.Select(p => p.Id).ToList(); }
        finally { foreach (var p in found) p.Dispose(); }
    }

    public static int PickGame(IReadOnlyList<int> running, int? asked) => (running.Count, asked) switch
    {
        (_, { } pid) => running.Contains(pid) ? pid : throw new QaException(QaError.NotReady, $"process {pid} isn't a running game"),
        (0, _) => throw new QaException(QaError.NotReady, "the game isn't running"),
        (1, _) => running[0],
        _ => throw new QaException(QaError.BadRequest, $"several games are running ({string.Join(", ", running)}): pick one with --pid"),
    };
}
