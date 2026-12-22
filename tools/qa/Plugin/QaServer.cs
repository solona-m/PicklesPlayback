using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Qa;

/// <summary>The harness's pipe: one client, one request, one reply, on the thread pool. Nothing here throws into the game or waits on it.</summary>
internal sealed class QaServer : IDisposable
{
    private readonly string pipe;
    private readonly Func<QaRequest, CancellationToken, Task<JsonNode?>> handle;
    private readonly ILogSink log;
    private readonly TimeSpan ioTimeout;
    private readonly CancellationTokenSource stop = new();   // never disposed: a late handler may still read its token

    public QaServer(string pipe, Func<QaRequest, CancellationToken, Task<JsonNode?>> handle, ILogSink log, TimeSpan? ioTimeout = null)
    {
        this.pipe = pipe;
        this.handle = handle;
        this.log = log;
        this.ioTimeout = ioTimeout ?? QaProtocol.ReadTimeout;
        Loop = Task.Run(RunAsync);
    }

    internal Task Loop { get; }

    /// <summary>Asks the loop to end and returns at once.</summary>
    public void Dispose() => stop.Cancel();

    private async Task RunAsync()
    {
        bool warned = false;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var server = new NamedPipeServerStream(pipe, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                                                             PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                await ServeAsync(server).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
            catch (Exception e)
            {
                // The last plugin load may still hold the pipe's name for a moment: keep trying, say so once.
                if (!warned) log.Debug("[Pickles] QA harness: pipe error, retrying (" + e.GetType().Name + ").");
                warned = true;
                try { await Task.Delay(100, stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
            }
        }
    }

    private async Task ServeAsync(Stream client)
    {
        JsonObject reply;
        try
        {
            string? line;
            using (var limit = Limit()) line = await QaProtocol.ReadLineAsync(client, QaProtocol.MaxRequestBytes, limit.Token).ConfigureAwait(false);
            if (line == null) return;
            reply = QaProtocol.Ok(await handle(QaRequest.Parse(line), stop.Token).ConfigureAwait(false));
        }
        catch (QaException e) { reply = QaProtocol.Fail(e.Error, e.Message); }
        catch (OperationCanceledException) { return; }   // unloading, or a client that sent nothing
        catch (Exception e) when (e is not IOException) { reply = QaProtocol.Fail(QaError.Failed, LogText.Describe(e)); }

        using var write = Limit();
        try
        {
            // The client may still be sending (a request that was too long): take the rest, or neither side gets past its write.
            // Then wait for it to hang up: closing first could drop the reply.
            var drained = DrainAsync(client, write.Token);
            await QaProtocol.WriteLineAsync(client, reply, write.Token).ConfigureAwait(false);
            await drained.ConfigureAwait(false);
        }
        catch (OperationCanceledException) { /* a client that doesn't read or hang up */ }
    }

    private static async Task DrainAsync(Stream client, CancellationToken token)
    {
        var rest = new byte[4096];
        while (await client.ReadAsync(rest, token).ConfigureAwait(false) > 0) { }
    }

    private CancellationTokenSource Limit()
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(ioTimeout);
        return limit;
    }
}
