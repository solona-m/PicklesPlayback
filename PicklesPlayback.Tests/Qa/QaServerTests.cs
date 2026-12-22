using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using PicklesPlayback.Qa;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests.Qa;

public class QaServerTests
{
    private readonly string name = "cue-qa-test-" + Guid.NewGuid().ToString("N");

    private QaServer Serve(Func<QaRequest, CancellationToken, Task<JsonNode?>> handle, double timeout = 5) => new(name, handle, new FakeLog(), TimeSpan.FromSeconds(timeout));

    private async Task<JsonNode?> Send(string line)
    {
        using var c = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await c.ConnectAsync(5000);
        try { await c.WriteAsync(Encoding.UTF8.GetBytes(line + "\n")); }
        catch (IOException) { /* answered before it was all sent */ }
        using var limit = new CancellationTokenSource(5000);
        return await QaProtocol.ReadLineAsync(c, QaProtocol.MaxReplyBytes, limit.Token) is { } reply ? JsonNode.Parse(reply) : null;
    }

    private static string Ask(string op) => new QaRequest(op, "me", []).ToJson().ToJsonString();

    private static Task<JsonNode?> Echo(QaRequest r, CancellationToken _) => r.Op switch
    {
        "throw" => throw new InvalidOperationException(@"broke at C:\Users\Someone\x.txt"),
        "refuse" => throw new QaException(QaError.NoLease, "not yours"),
        _ => Task.FromResult<JsonNode?>(new JsonObject { ["op"] = r.Op, ["owner"] = r.Owner }),
    };

    [Fact] // [AC-qa-harness-5][EDGE-qa-harness-1][EDGE-qa-harness-2]
    public async Task BadRequests_GetErrors_AndTheNextIsServed()
    {
        using var s = Serve(Echo);
        foreach (var (line, error) in new[]
                 {
                     ("not json", "bad-request"), ("[1]", "bad-request"), ("{\"v\":9,\"op\":\"x\"}", "bad-request"), ("{\"v\":\"x\"}", "bad-request"), ("{\"v\":1}", "bad-request"),
                     (new string('x', QaProtocol.MaxRequestBytes + 5000), "too-large"), (Ask("refuse"), "no-lease"), (Ask("throw"), "failed"),
                 })
        {
            var reply = await Send(line);
            Assert.Equal((false, error), ((bool)reply!["ok"]!, (string)reply["error"]!));
            Assert.DoesNotContain("Users", (string)reply["message"]!);
        }
        var ok = await Send(Ask("state"));
        Assert.Equal(("state", "me"), ((string)ok!["data"]!["op"]!, (string)ok["data"]!["owner"]!));
    }

    [Fact] // [EDGE-qa-harness-1]
    public async Task SilentClient_IsDropped_AndTheNextIsServed()
    {
        using var s = Serve(Echo, 0.3);
        using var quiet = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await quiet.ConnectAsync(5000);
        Assert.NotNull(await Send(Ask("state")));
    }

    [Fact] // [EDGE-qa-harness-2]
    public async Task Dispose_WithWorkThatNeverComesBack_ReturnsAtOnce_AndTheNameIsFreeAgain()
    {
        var reached = new TaskCompletionSource();
        var s = Serve(async (_, token) => { reached.SetResult(); await Task.Delay(Timeout.Infinite, token); return null; });
        var pending = Send(Ask("state"));
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        s.Dispose();
        Assert.True(clock.ElapsedMilliseconds < 500);
        await s.Loop.WaitAsync(TimeSpan.FromSeconds(5));
        try { Assert.Null(await pending); } catch (IOException) { /* or the pipe broke: no answer either way */ }

        using var next = Serve(Echo);   // the reloaded plugin takes the same name
        Assert.NotNull(await Send(Ask("state")));
    }
}
