using System.Collections.Concurrent;
using System.Buffers.Text;
using System.Text;

// Stand-ins with Player Sync's and Dalamud's member names, for PlayerSyncTokenRenewer's by-name reflection. The
// Player Sync ones carry its real full names, so the default PlayerSyncNames find them in this assembly.

namespace Microsoft.Extensions.Hosting
{
    // Test-local: only the full name matters (the renewer finds an explicit Services through it).
    internal interface IHost
    {
        IServiceProvider Services { get; }
    }
}

namespace MareSynchronos.WebAPI.SignalR.Utils
{
    internal enum ServerState { Offline, Connecting, Reconnecting, Disconnecting, Disconnected, Connected, Unauthorized, RateLimited }
}

namespace MareSynchronos.WebAPI.SignalR
{
    internal sealed record JwtIdentifier(string ApiUrl, string CharaHash, string UID, string SecretKeyOrOAuth)
    {
        // Player Sync hides the secret; this fake doesn't, so a test can prove Cue never formats it.
        public override string ToString() => $"JwtIdentifier {UID} {SecretKeyOrOAuth}";
    }

    internal sealed class TokenProvider
    {
        private readonly ConcurrentDictionary<JwtIdentifier, string> _tokenCache = new();
        public Func<Task<JwtIdentifier?>> Identifier { get; set; }
        public Func<bool, JwtIdentifier, CancellationToken, Task<string>> Renew { get; set; }
        public List<(bool IsRenewal, JwtIdentifier Id, CancellationToken Ct)> Calls { get; } = new();
        public int IdentifierCalls { get; private set; }

        // Cached: a stale token (1 h left), so a renewal goes ahead. A renewal gives a 6-hour one and caches it, as
        // Player Sync does.
        public TokenProvider(JwtIdentifier? id, Func<DateTimeOffset> now, bool cached = true)
        {
            Identifier = () => Task.FromResult(id);
            Renew = (_, _, _) => Task.FromResult(PicklesPlayback.Tests.Support.FakeJwt.Expiring(now() + TimeSpan.FromHours(6)));
            if (id != null && cached) _tokenCache[id] = PicklesPlayback.Tests.Support.FakeJwt.Expiring(now() + TimeSpan.FromHours(1));
        }

        public void Cache(JwtIdentifier id, string token) => _tokenCache[id] = token;

        private Task<JwtIdentifier?> GetIdentifier()
        {
            IdentifierCalls++;
            return Identifier();
        }

        public async Task<string> GetNewToken(bool isRenewal, JwtIdentifier identifier, CancellationToken ct)
        {
            Calls.Add((isRenewal, identifier, ct));
            var token = await Renew(isRenewal, identifier, ct);
            _tokenCache[identifier] = token;
            return token;
        }
    }
}

namespace MareSynchronos.WebAPI
{
    internal sealed class ApiController(MareSynchronos.WebAPI.SignalR.Utils.ServerState state)
    {
        public MareSynchronos.WebAPI.SignalR.Utils.ServerState ServerState { get; set; } = state;
    }
}

namespace PicklesPlayback.Tests.PlayerSyncVariants
{
    using MareSynchronos.WebAPI.SignalR;

    internal sealed class ApiControllerNoState { }

    internal sealed class TokenProviderNoGetIdentifier
    {
        public Task<string> GetNewToken(bool isRenewal, JwtIdentifier identifier, CancellationToken ct) => Task.FromResult("x");
    }

    internal sealed class TokenProviderIdentifierNotTask
    {
        private JwtIdentifier? GetIdentifier() => null;
    }

    internal sealed class TokenProviderTwoParamRenew(JwtIdentifier id)
    {
        private readonly ConcurrentDictionary<JwtIdentifier, string> _tokenCache =
            new() { [id] = PicklesPlayback.Tests.Support.FakeJwt.Expiring(DateTimeOffset.UnixEpoch) };
        public int Calls;
        private Task<JwtIdentifier?> GetIdentifier() => Task.FromResult<JwtIdentifier?>(id);
        public Task<string> GetNewToken(bool isRenewal, JwtIdentifier identifier) { Calls++; return Task.FromResult("x"); }
    }

    internal sealed class TokenProviderNoCache(JwtIdentifier id)
    {
        public int Calls;
        private Task<JwtIdentifier?> GetIdentifier() => Task.FromResult<JwtIdentifier?>(id);
        public Task<string> GetNewToken(bool isRenewal, JwtIdentifier identifier, CancellationToken ct) { Calls++; return Task.FromResult("x"); }
    }

    internal sealed class LocalPluginNoInstance
    {
        public string InternalName => "MareSempiterne";
        public bool IsLoaded => true;
    }

    internal sealed class PluginNoHost { }

    // Holds any value, null included, for the cached-value cases a string cache can't express.
    internal sealed class TokenProviderObjectCache
    {
        private readonly ConcurrentDictionary<JwtIdentifier, object?> _tokenCache = new();
        public Func<JwtIdentifier?> Identifier { get; set; } = () => null;
        public int Calls;
        public void Cache(JwtIdentifier id, object? value) => _tokenCache[id] = value;
        private Task<JwtIdentifier?> GetIdentifier() => Task.FromResult(Identifier());
        public Task<string> GetNewToken(bool isRenewal, JwtIdentifier identifier, CancellationToken ct) { Calls++; return Task.FromResult("x"); }
    }

    internal sealed class TokenProviderPlainTaskIdentifier
    {
        private Task GetIdentifier() => Task.CompletedTask;
    }

    // Dalamud-side shapes the renewer reads by name.
    internal sealed class ManagerNoInstalledPlugins { }
    internal sealed class ManagerInstalledNotEnumerable { public int InstalledPlugins => 1; }
    internal sealed class LocalPluginNoInternalName { public bool IsLoaded => true; }
    internal sealed class LocalPluginNoIsLoaded { public string InternalName => "MareSempiterne"; }
    internal sealed class LocalPluginIsLoadedNotBool
    {
        public string InternalName => "MareSempiterne";
        public string IsLoaded => "yes";
    }
}

namespace PicklesPlayback.Tests.Support
{
    using MareSynchronos.WebAPI;
    using MareSynchronos.WebAPI.SignalR;
    using MareSynchronos.WebAPI.SignalR.Utils;

    internal sealed class FakeServiceProvider : IServiceProvider
    {
        public Dictionary<Type, object> Services { get; } = new();
        public object? GetService(Type serviceType) => Services.GetValueOrDefault(serviceType);
    }

    internal sealed class FakeHost(IServiceProvider services)
    {
        public IServiceProvider Services { get; } = services;
    }

    internal sealed class FakeExplicitHost(IServiceProvider services) : Microsoft.Extensions.Hosting.IHost
    {
        IServiceProvider Microsoft.Extensions.Hosting.IHost.Services => services;
    }

    internal sealed class FakePlayerSyncPlugin(object? host)
    {
#pragma warning disable CS0414, IDE0052   // read by reflection
        private readonly object? _host = host;
#pragma warning restore CS0414, IDE0052
    }

    internal sealed class FakeLocalPlugin(string internalName, bool isLoaded, object? instance)
    {
        public string InternalName { get; } = internalName;
        public bool IsLoaded { get; } = isLoaded;
#pragma warning disable CS0414, IDE0052
        private readonly object? instance = instance;
#pragma warning restore CS0414, IDE0052
    }

    internal sealed class FakePluginManager(params object[] plugins)
    {
        public IEnumerable<object> InstalledPlugins { get; } = plugins;
    }

    /// <summary>JWTs for the age check: header, base64url payload, a dummy signature.</summary>
    internal static class FakeJwt
    {
        public static string Segment(string json) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(json));

        public static string Make(string payloadJson) =>
            Segment("{\"alg\":\"HS256\",\"typ\":\"JWT\"}") + "." + Segment(payloadJson) + ".sig";

        // The uid claim is a marker: no log line may ever show it.
        public static string Expiring(DateTimeOffset exp) =>
            Make($"{{\"exp\":{exp.ToUnixTimeSeconds()},\"uid\":\"SECRET-CLAIM-777\"}}");
    }

    /// <summary>A connected Player Sync with a cached token, as one object graph; tests change the parts they need.</summary>
    internal sealed class PlayerSyncWorld
    {
        public JwtIdentifier Id { get; } = new("wss://sync", "chara-hash", "UID1", "SECRET-KEY-123");
        public TokenProvider Tokens { get; }
        public ApiController Api { get; } = new(ServerState.Connected);
        public FakeServiceProvider Provider { get; } = new();
        public object Host { get; set; }
        public bool SongActive { get; set; }
        public DateTimeOffset Now { get; set; } = new(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        public PlayerSyncWorld()
        {
            Tokens = new TokenProvider(Id, () => Now);
            Provider.Services[typeof(TokenProvider)] = Tokens;
            Provider.Services[typeof(ApiController)] = Api;
            Host = new FakeHost(Provider);
        }

        public FakePluginManager Manager() => new(new FakeLocalPlugin("MareSempiterne", true, new FakePlayerSyncPlugin(Host)));

        public PicklesPlayback.PlayerSync.PlayerSyncTokenRenewer Renewer(object? manager = null, PicklesPlayback.PlayerSync.PlayerSyncNames? names = null)
        {
            var m = manager ?? Manager();
            return new(() => m, () => SongActive, names, () => Now);
        }
    }
}
