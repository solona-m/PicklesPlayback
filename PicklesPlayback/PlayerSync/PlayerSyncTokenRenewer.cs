using System;
using System.Collections;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace PicklesPlayback.PlayerSync;

internal enum RenewalOutcome
{
    Renewed, SongActive, AlreadyRunning, TokenFresh, TurnedOff, SettingsNotLoaded, NotInstalled, NotLoaded, NotConnected, NoIdentifier, NoCachedToken,
    MemberMissing, Failed, TimedOut, Cancelled,
}

/// <param name="Step">Where it stopped: what a repeated failure is counted by.</param>
/// <param name="Detail">For the log. Never a token, an identifier or an exception message.</param>
internal sealed record RenewalResult(RenewalOutcome Outcome, string Step, string Detail);

/// <summary>Player Sync's names, as its source and the installed 1.15.6.4 have them; tests point them elsewhere.</summary>
internal sealed record PlayerSyncNames(
    string InternalName = "MareSempiterne",
    string TokenProviderType = "MareSynchronos.WebAPI.SignalR.TokenProvider",
    string ApiControllerType = "MareSynchronos.WebAPI.ApiController");

/// <summary>
/// Makes Player Sync renew its auth token now (docs/design/player-sync-token-refresh.md), by reflection: Dalamud's plugin
/// manager → the "MareSempiterne" plugin → its host's TokenProvider → <c>GetNewToken(isRenewal: true, …)</c>, only when
/// the token Player Sync holds has less than <see cref="MinTimeLeft"/> left (read from its own <c>exp</c>, so renewals
/// Player Sync made itself count). Player Sync's own 30 s health check then sees the new token and reconnects. Everything is by name: Player Sync loads in its
/// own AssemblyLoadContext, so its types can't be cast to. Never throws; a moved member is MemberMissing. Run it off the
/// framework thread: Player Sync's GetIdentifier waits for a framework tick.
/// </summary>
internal sealed class PlayerSyncTokenRenewer(Func<object?> pluginManager, Func<bool> songActive, PlayerSyncNames? names = null,
                                             Func<DateTimeOffset>? utcNow = null)
{
    public const string ExpiryStep = "token expiry";

    /// <summary>
    /// Renew below this: a 2-hour set, plus 5 min because Player Sync renews 5 min before expiry, plus ~10 min for the
    /// PC clock and the gap between opening the window and pressing Play. About 3 h 45 min into a 6-hour token.
    /// </summary>
    public static readonly TimeSpan MinTimeLeft = new(2, 15, 0);

    private readonly Func<DateTimeOffset> utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
    private const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private readonly PlayerSyncNames names = names ?? new PlayerSyncNames();

    public async Task<RenewalResult> RenewAsync(CancellationToken ct)
    {
        string step = "plugin manager";
        try
        {
            if (ct.IsCancellationRequested) return Cancelled(step);

            object? manager;
            try { manager = pluginManager(); }
            catch (MissingMemberException e) { return Missing("Dalamud", e.Message); }   // Cue's own constant, from DalamudPluginManager
            if (manager == null) return Missing(step);

            step = DalamudPluginManager.InstalledPluginsProperty;
            if (Property(manager, DalamudPluginManager.InstalledPluginsProperty) is not (true, IEnumerable installed)) return Missing(step);
            object? local = null;
            bool foundByName = false;
            foreach (var plugin in installed)
            {
                if (plugin == null) continue;
                step = DalamudPluginManager.InternalNameProperty;
                if (Property(plugin, DalamudPluginManager.InternalNameProperty) is not (true, var name)) return Missing(step);
                if (!string.Equals(name as string, this.names.InternalName, StringComparison.Ordinal)) continue;
                foundByName = true;
                step = DalamudPluginManager.IsLoadedProperty;
                if (Property(plugin, DalamudPluginManager.IsLoadedProperty) is not (true, bool loaded)) return Missing(step);
                if (loaded) { local = plugin; break; }
            }
            if (!foundByName) return new(RenewalOutcome.NotInstalled, step, "not installed");
            if (local == null) return new(RenewalOutcome.NotLoaded, step, "not loaded");

            step = "LocalPlugin." + DalamudPluginManager.InstanceField;
            if (Field(local, DalamudPluginManager.InstanceField) is not (true, var instance)) return Missing(step);
            if (instance == null) return new(RenewalOutcome.NotLoaded, step, "not loaded");

            step = "_host";
            if (Field(instance, "_host") is not (true, var host)) return Missing(step);
            if (host == null) return new(RenewalOutcome.NotLoaded, step, "still starting");

            step = "IHost.Services";
            if (Services(host) is not { } services) return Missing(step);

            var assembly = instance.GetType().Assembly;
            step = this.names.ApiControllerType;
            if (assembly.GetType(this.names.ApiControllerType) is not { } apiType) return Missing(step);
            step = this.names.TokenProviderType;
            if (assembly.GetType(this.names.TokenProviderType) is not { } tokenType) return Missing(step);

            step = "ApiController";
            if (services.GetService(apiType) is not { } api) return Missing(step);
            step = "ServerState";
            if (Property(api, "ServerState") is not (true, var state)) return Missing(step);
            string stateName = state?.ToString() ?? "unknown";
            if (stateName != "Connected") return new(RenewalOutcome.NotConnected, step, $"not connected ({stateName})");

            step = "TokenProvider";
            if (services.GetService(tokenType) is not { } tokens) return Missing(step);

            step = "GetIdentifier";
            var getIdentifier = tokenType.GetMethod("GetIdentifier", AnyInstance, Type.EmptyTypes);
            // Task<T> only: a plain Task's runtime Result would be a VoidTaskResult, read as an identifier.
            if (getIdentifier is not { ReturnType: { IsGenericType: true } returns } || returns.GetGenericTypeDefinition() != typeof(Task<>))
                return Missing(step);
            if (getIdentifier.Invoke(tokens, null) is not Task identifierTask) return Missing(step);
            await identifierTask.WaitAsync(ct).ConfigureAwait(false);
            var id = returns.GetProperty("Result")?.GetValue(identifierTask);
            if (id == null) return new(RenewalOutcome.NoIdentifier, step, "no identifier");

            step = "_tokenCache";
            if (Field(tokens, "_tokenCache") is not (true, var cacheValue) || cacheValue is not IDictionary cache) return Missing(step);
            if (cache[id] is not { } cached) return new(RenewalOutcome.NoCachedToken, step, "no cached token");   // null when absent

            // The token itself is never put into a Detail: only the time left it gives.
            step = ExpiryStep;
            if (cached is not string jwt || !JwtExpiry.TryRead(jwt, out var expiry)) return Missing(step);
            var left = expiry - this.utcNow();
            if (left >= MinTimeLeft) return new(RenewalOutcome.TokenFresh, step, DescribeTimeLeft(left));

            // A song may have started while GetIdentifier waited for a framework tick: renewing now would reconnect mid-song.
            step = "song check";
            if (songActive()) return new(RenewalOutcome.SongActive, step, "a song started");

            step = "GetNewToken";
            var getNewToken = tokenType.GetMethods(BindingFlags.Public | BindingFlags.Instance).FirstOrDefault(m =>
                m.Name == "GetNewToken" && typeof(Task).IsAssignableFrom(m.ReturnType) && m.GetParameters() is { Length: 3 } p
                && p[0].ParameterType == typeof(bool) && p[1].ParameterType.IsAssignableFrom(id.GetType())
                && p[2].ParameterType == typeof(CancellationToken));
            if (getNewToken == null) return Missing(step);
            if (getNewToken.Invoke(tokens, [true, id, ct]) is not Task renewal) return Missing(step);
            await renewal.WaitAsync(ct).ConfigureAwait(false);   // the new token itself is never read
            return new(RenewalOutcome.Renewed, step, "renewed");
        }
        catch (Exception e)
        {
            var inner = Unwrap(e);
            if (inner is OperationCanceledException && ct.IsCancellationRequested) return Cancelled(step);
            return new(RenewalOutcome.Failed, step, DescribeFailure(step, inner));
        }
    }

    /// <summary>"token has 4 h 12 min left", rounded down.</summary>
    internal static string DescribeTimeLeft(TimeSpan left) => $"token has {(int)left.TotalHours} h {left.Minutes} min left";

    /// <summary>"&lt;step&gt;: &lt;Type&gt;[ (HTTP nnn)]": never the message, which can carry a server's reply.</summary>
    internal static string DescribeFailure(string step, Exception e) =>
        $"{step}: {e.GetType().Name}" + (e is HttpRequestException { StatusCode: { } code } ? $" (HTTP {(int)code})" : "");

    private static RenewalResult Missing(string step, string? what = null) =>
        new(RenewalOutcome.MemberMissing, step, (what ?? step) + " not found");

    private static RenewalResult Cancelled(string step) => new(RenewalOutcome.Cancelled, step, "cancelled");

    private static Exception Unwrap(Exception e)
    {
        while (true)
        {
            if (e is TargetInvocationException { InnerException: { } t }) e = t;
            else if (e is AggregateException { InnerExceptions.Count: 1 } a) e = a.InnerExceptions[0];
            else return e;
        }
    }

    private static (bool Found, object? Value) Property(object o, string name)
    {
        var p = o.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return p == null || p.GetIndexParameters().Length > 0 ? (false, null) : (true, p.GetValue(o));
    }

    private static (bool Found, object? Value) Field(object o, string name)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, AnyInstance | BindingFlags.DeclaredOnly) is { } f) return (true, f.GetValue(o));
        return (false, null);
    }

    // IHost.Services: public on the host, or else only through the interface (an explicit implementation).
    private static IServiceProvider? Services(object host)
    {
        if (Property(host, "Services") is (true, IServiceProvider direct)) return direct;
        var iface = host.GetType().GetInterfaces().FirstOrDefault(i => i.FullName == "Microsoft.Extensions.Hosting.IHost");
        return iface?.GetProperty("Services")?.GetValue(host) as IServiceProvider;
    }
}
