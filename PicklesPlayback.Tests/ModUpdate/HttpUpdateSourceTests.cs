using System.Net;
using System.Net.Sockets;
using PicklesPlayback.ModUpdate;
using Xunit;

namespace PicklesPlayback.Tests.ModUpdate;

/// <summary>The real downloader against a loopback server (http allowed for tests only).</summary>
[Trait("Speed", "Slow")]
public sealed class HttpUpdateSourceTests : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly string root;
    private readonly Dictionary<string, Action<HttpListenerResponse>> routes = new();
    private readonly List<string> seen = new();

    public HttpUpdateSourceTests()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        root = $"http://localhost:{port}/u/key/";
        listener.Prefixes.Add($"http://localhost:{port}/");
        listener.Start();
        _ = Task.Run(Serve);
    }

    private async Task Serve()
    {
        while (listener.IsListening)
        {
            HttpListenerContext ctx;
            try { ctx = await listener.GetContextAsync(); }
            catch (Exception) { return; }
            var path = ctx.Request.Url!.AbsolutePath;
            lock (seen) seen.Add(path);
            if (routes.TryGetValue(path, out var handle)) handle(ctx.Response);
            else ctx.Response.StatusCode = 404;
            try { ctx.Response.Close(); } catch (Exception) { }
        }
    }

    private static Action<HttpListenerResponse> Body(string text) => r =>
    {
        var b = System.Text.Encoding.UTF8.GetBytes(text);
        r.OutputStream.Write(b);
    };

    public void Dispose()
    {
        listener.Stop();
        listener.Close();
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public async Task RelativeRefsResolvedUnderChannelFolder()
    {
        routes["/u/key/releases/1.json"] = Body("{}");
        using var s = new HttpUpdateSource(root + "channel.json", allowHttpForTests: true);
        Assert.Equal("{}", System.Text.Encoding.UTF8.GetString(await s.Get("releases/1.json", 100, CancellationToken.None)));
        await Assert.ThrowsAsync<UpdateException>(() => s.Get("../../other.json", 100, CancellationToken.None));
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public async Task CrossHostRedirectRefused()
    {
        routes["/u/key/channel.json"] = r => { r.StatusCode = 302; r.RedirectLocation = "http://127.0.0.1:1/channel.json"; };
        using var s = new HttpUpdateSource(root + "channel.json", allowHttpForTests: true);
        var e = await Assert.ThrowsAsync<UpdateException>(() => s.Get("channel.json", 100, CancellationToken.None));
        Assert.Equal(UpdateProblem.Network, e.Problem);
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public async Task SizeCapEnforced()
    {
        routes["/u/key/objects/ab/x"] = Body(new string('x', 5000));
        using var s = new HttpUpdateSource(root + "channel.json", allowHttpForTests: true);
        await Assert.ThrowsAsync<UpdateException>(() => s.Get("objects/ab/x", 100, CancellationToken.None));
    }

    [Fact] // [AC-dj-mod-autoupdate-3] [EDGE-dj-mod-autoupdate-17]
    public async Task StalledBodyTimesOut()
    {
        routes["/u/key/objects/ab/x"] = r =>
        {
            r.ContentLength64 = 1000;
            r.OutputStream.Write(new byte[10]);
            r.OutputStream.Flush();
            Thread.Sleep(3000);
        };
        using var s = new HttpUpdateSource(root + "channel.json", allowHttpForTests: true, idleTimeout: TimeSpan.FromMilliseconds(400));
        var e = await Assert.ThrowsAsync<UpdateException>(() => s.Get("objects/ab/x", 2000, CancellationToken.None));
        Assert.Equal(UpdateProblem.Timeout, e.Problem);
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public async Task CancelledRequestMapsToTimeout()
    {
        routes["/u/key/channel.json"] = _ => Thread.Sleep(3000);
        using var s = new HttpUpdateSource(root + "channel.json", allowHttpForTests: true);
        using var cts = new CancellationTokenSource(300);
        var e = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => s.Get("channel.json", 100, cts.Token));
        Assert.Equal(UpdateProblem.Timeout, UpdateProblems.From(e));
    }

    [Fact] // [AC-dj-mod-autoupdate-3]
    public void PlainHttpRefusedOutsideTests() =>
        Assert.Equal(UpdateProblem.NotAChannel, Assert.Throws<UpdateException>(() => new HttpUpdateSource(root + "channel.json")).Problem);
}
