using System;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.ModUpdate;

/// <summary>
/// Releases over https. Paths resolve against the channel's folder; a redirect may only stay on the same host. Responses
/// are capped at the size the caller expects. Failures surface as exceptions the caller maps with <see cref="UpdateProblems.From"/>.
/// </summary>
public sealed class HttpUpdateSource : IUpdateSource, IDisposable
{
    private readonly Uri root;
    private readonly HttpClient http;
    private readonly TimeSpan idle;

    /// <param name="idleTimeout">How long a download may go without receiving a byte (default 30 s).</param>
    public HttpUpdateSource(string channelUrl, HttpMessageHandler? handler = null, bool allowHttpForTests = false, TimeSpan? idleTimeout = null)
    {
        idle = idleTimeout ?? TimeSpan.FromSeconds(30);
        if (!Uri.TryCreate(channelUrl, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && !(allowHttpForTests && u.Scheme == Uri.UriSchemeHttp)))
            throw new UpdateException(UpdateProblem.NotAChannel);
        root = new Uri(u, ".");
        http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(30) })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Cue-cumber-mod-update/1");
    }

    public async Task<byte[]> Get(string relative, long maxBytes, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        await Fetch(relative, ms, maxBytes, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    public async Task Download(string relative, string file, long maxBytes, CancellationToken ct)
    {
        await using var fs = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true);
        await Fetch(relative, fs, maxBytes, ct).ConfigureAwait(false);
    }

    private async Task Fetch(string relative, Stream into, long maxBytes, CancellationToken ct)
    {
        var uri = new Uri(root, relative);
        if (!uri.AbsoluteUri.StartsWith(root.AbsoluteUri, StringComparison.Ordinal)) throw new UpdateException(UpdateProblem.UnsafePath);
        for (int hop = 0; ; hop++)
        {
            using var res = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)res.StatusCode is >= 300 and < 400 && res.Headers.Location is { } loc && hop < 3)
            {
                var next = new Uri(uri, loc);
                if (!string.Equals(next.Host, root.Host, StringComparison.OrdinalIgnoreCase) || next.Scheme != root.Scheme)
                    throw new UpdateException(UpdateProblem.Network, "redirect to another host refused");
                uri = next;
                continue;
            }
            res.EnsureSuccessStatusCode();
            if (res.Content.Headers.ContentLength is long len && len > maxBytes) throw new UpdateException(UpdateProblem.ShaMismatch, "larger than declared");
            // HttpClient.Timeout stops at the headers: a body that stalls is cut off here
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(ct);
            try
            {
                stall.CancelAfter(idle);
                await using var body = await res.Content.ReadAsStreamAsync(stall.Token).ConfigureAwait(false);
                var buffer = new byte[1 << 16];
                long total = 0;
                int n;
                while ((n = await body.ReadAsync(buffer, stall.Token).ConfigureAwait(false)) > 0)
                {
                    stall.CancelAfter(idle);
                    total += n;
                    if (total > maxBytes) throw new UpdateException(UpdateProblem.ShaMismatch, "larger than declared");
                    await into.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new UpdateException(UpdateProblem.Timeout, "download stalled");
            }
            return;
        }
    }

    public void Dispose() => http.Dispose();
}
