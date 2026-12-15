using System.Net;
using MareSynchronos.WebAPI;
using MareSynchronos.WebAPI.SignalR;
using MareSynchronos.WebAPI.SignalR.Utils;
using Dalamud.Plugin;
using Mono.Cecil;
using PicklesPlayback.PlayerSync;
using PicklesPlayback.Tests.PlayerSyncVariants;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

public class PlayerSyncTokenRenewerTests
{
    private static Task<RenewalResult> Renew(PlayerSyncWorld w, object? manager = null, PlayerSyncNames? names = null,
                                             CancellationToken ct = default)
        => w.Renewer(manager, names).RenewAsync(ct == default ? new CancellationTokenSource().Token : ct);

    [Fact] // [AC-psync-token-refresh-1]
    public async Task Renew_ConnectedWithCachedToken_CallsGetNewTokenOnceWithRenewalTrue()
    {
        var w = new PlayerSyncWorld();
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.Renewed, r.Outcome);
        var call = Assert.Single(w.Tokens.Calls);
        Assert.True(call.IsRenewal);
        Assert.Same(w.Id, call.Id);
        Assert.NotEqual(CancellationToken.None, call.Ct);
    }

    [Fact] // [AC-psync-token-refresh-3][EDGE-psync-token-refresh-2]
    public async Task Renew_NotInstalled_NotLoaded_NullInstance_Skips()
    {
        var w = new PlayerSyncWorld();
        var plugin = new FakePlayerSyncPlugin(w.Host);
        Assert.Equal(RenewalOutcome.NotInstalled, (await Renew(w, new FakePluginManager(new FakeLocalPlugin("Other", true, plugin)))).Outcome);
        Assert.Equal(RenewalOutcome.NotLoaded, (await Renew(w, new FakePluginManager(new FakeLocalPlugin("MareSempiterne", false, plugin)))).Outcome);
        Assert.Equal(RenewalOutcome.NotLoaded, (await Renew(w, new FakePluginManager(new FakeLocalPlugin("MareSempiterne", true, null)))).Outcome);
        Assert.Empty(w.Tokens.Calls);
        Assert.Equal(0, w.Tokens.IdentifierCalls);
    }

    [Fact] // [EDGE-psync-token-refresh-1]
    public async Task Renew_PicksTheLoadedEntryAmongDuplicates()
    {
        var unloaded = new PlayerSyncWorld();
        var loaded = new PlayerSyncWorld();
        var manager = new FakePluginManager(new FakeLocalPlugin("MareSempiterne", false, new FakePlayerSyncPlugin(unloaded.Host)),
                                            new FakeLocalPlugin("MareSempiterne", true, new FakePlayerSyncPlugin(loaded.Host)));
        Assert.Equal(RenewalOutcome.Renewed, (await Renew(loaded, manager)).Outcome);
        Assert.Single(loaded.Tokens.Calls);
        Assert.Empty(unloaded.Tokens.Calls);
    }

    [Fact] // [EDGE-psync-token-refresh-3]
    public async Task Renew_HostNull_SkipsAsStillStarting()
    {
        var w = new PlayerSyncWorld();
        var r = await Renew(w, new FakePluginManager(new FakeLocalPlugin("MareSempiterne", true, new FakePlayerSyncPlugin(null))));
        Assert.Equal(RenewalOutcome.NotLoaded, r.Outcome);
        Assert.Contains("starting", r.Detail);
    }

    [Fact] // [EDGE-psync-token-refresh-4]
    public async Task Renew_ExplicitIHostServices_Resolves()
    {
        var w = new PlayerSyncWorld();
        w.Host = new FakeExplicitHost(w.Provider);
        Assert.Equal(RenewalOutcome.Renewed, (await Renew(w)).Outcome);
    }

    [Theory] // [AC-psync-token-refresh-3][EDGE-psync-token-refresh-5]
    [InlineData("Offline")]
    [InlineData("Connecting")]
    [InlineData("Reconnecting")]
    [InlineData("Disconnected")]
    [InlineData("Unauthorized")]
    [InlineData("RateLimited")]
    public async Task Renew_NotConnected_SkipsWithStateName(string stateName)
    {
        var state = Enum.Parse<ServerState>(stateName);
        var w = new PlayerSyncWorld();
        w.Api.ServerState = state;
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.NotConnected, r.Outcome);
        Assert.Contains(state.ToString(), r.Detail);
        Assert.Equal(0, w.Tokens.IdentifierCalls);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-refresh-3][EDGE-psync-token-refresh-6]
    public async Task Renew_NullIdentifier_Skips()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Identifier = () => Task.FromResult<JwtIdentifier?>(null);
        Assert.Equal(RenewalOutcome.NoIdentifier, (await Renew(w)).Outcome);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-refresh-3][EDGE-psync-token-refresh-7][EDGE-psync-token-age-6]
    public async Task Renew_NoCachedToken_SkipsWithoutCalling()
    {
        var w = new PlayerSyncWorld();
        var other = w.Id with { UID = "UID2" };
        w.Tokens.Identifier = () => Task.FromResult<JwtIdentifier?>(other);
        Assert.Equal(RenewalOutcome.NoCachedToken, (await Renew(w)).Outcome);
        Assert.Empty(w.Tokens.Calls);
    }

    // ------------------------------------------------------------------ the token's age (psync-token-age)

    private static TimeSpan Hm(int h, int m, int sec = 0) => new(h, m, sec);

    public static TheoryData<TimeSpan> StaleLeft() => new() { Hm(2, 15) - TimeSpan.FromSeconds(1), Hm(2, 0), Hm(1, 0), TimeSpan.Zero, -Hm(0, 30) };

    [Theory] // [AC-psync-token-age-1][EDGE-psync-token-age-1][EDGE-psync-token-age-2]
    [MemberData(nameof(StaleLeft))]
    public async Task Renew_TokenUnderMinTimeLeft_Renews(TimeSpan left)
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Cache(w.Id, FakeJwt.Expiring(w.Now + left));
        Assert.Equal(RenewalOutcome.Renewed, (await Renew(w)).Outcome);
        Assert.True(Assert.Single(w.Tokens.Calls).IsRenewal);
    }

    [Theory] // [AC-psync-token-age-2][EDGE-psync-token-age-1][EDGE-psync-token-age-3]
    [InlineData(2, 15, 0, "token has 2 h 15 min left")]
    [InlineData(4, 12, 59, "token has 4 h 12 min left")]
    [InlineData(30, 0, 0, "token has 30 h 0 min left")]
    public async Task Renew_TokenAtLeastMinTimeLeft_TokenFresh(int h, int m, int sec, string detail)
    {
        Assert.Equal(new TimeSpan(2, 15, 0), PlayerSyncTokenRenewer.MinTimeLeft);
        var w = new PlayerSyncWorld();
        w.Tokens.Cache(w.Id, FakeJwt.Expiring(w.Now + new TimeSpan(h, m, sec)));
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.TokenFresh, r.Outcome);
        Assert.Equal(PlayerSyncTokenRenewer.ExpiryStep, r.Step);
        Assert.Equal(detail, r.Detail);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-2][EDGE-psync-token-age-4]
    public async Task Renew_PlayerSyncRenewedItself_TokenFresh()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Cache(w.Id, FakeJwt.Expiring(w.Now + Hm(5, 58)));
        Assert.Equal(RenewalOutcome.TokenFresh, (await Renew(w)).Outcome);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-3][EDGE-psync-token-age-5]
    public async Task Renew_AfterRenewal_CacheUpdated_NextRunFresh()
    {
        var w = new PlayerSyncWorld();
        Assert.Equal(RenewalOutcome.Renewed, (await Renew(w)).Outcome);
        var again = await Renew(w);   // a new renewer: as after a Cue-cumber reload
        Assert.Equal(RenewalOutcome.TokenFresh, again.Outcome);
        Assert.Equal("token has 6 h 0 min left", again.Detail);
        Assert.Single(w.Tokens.Calls);
    }

    private static (PlayerSyncWorld World, TokenProviderObjectCache Tokens, PlayerSyncNames Names) ObjectCacheWorld()
    {
        var w = new PlayerSyncWorld();
        var tokens = new TokenProviderObjectCache { Identifier = () => w.Id };
        w.Provider.Services[typeof(TokenProviderObjectCache)] = tokens;
        return (w, tokens, new PlayerSyncNames(TokenProviderType: typeof(TokenProviderObjectCache).FullName!));
    }

    [Fact] // [EDGE-psync-token-age-6]
    public async Task Renew_CachedNull_NoCachedToken()
    {
        var (w, tokens, names) = ObjectCacheWorld();
        tokens.Cache(w.Id, null);
        Assert.Equal(RenewalOutcome.NoCachedToken, (await Renew(w, names: names)).Outcome);
        Assert.Equal(0, tokens.Calls);
    }

    public static TheoryData<string> Unreadable() => new()
    {
        "not-a-jwt", "a.b", FakeJwt.Make("{\"sub\":\"x\"}"), FakeJwt.Make("{\"exp\":\"1700000000\"}"),
    };

    [Theory] // [AC-psync-token-age-4][EDGE-psync-token-age-8]
    [MemberData(nameof(Unreadable))]
    public async Task Renew_UnreadableToken_MemberMissingTokenExpiry(string cached)
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Cache(w.Id, cached);
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal(PlayerSyncTokenRenewer.ExpiryStep, r.Step);
        Assert.Equal("token expiry not found", r.Detail);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-4][EDGE-psync-token-age-7]
    public async Task Renew_CachedNotString_MemberMissingTokenExpiry()
    {
        var (w, tokens, names) = ObjectCacheWorld();
        tokens.Cache(w.Id, 42);
        var r = await Renew(w, names: names);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal(PlayerSyncTokenRenewer.ExpiryStep, r.Step);
        Assert.Equal(0, tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-6][EDGE-psync-token-age-12]
    public async Task Renew_StaleToken_SongStartedDuringRun_NoGetNewToken()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Identifier = () => { w.SongActive = true; return Task.FromResult<JwtIdentifier?>(w.Id); };
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.SongActive, r.Outcome);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-age-6][EDGE-psync-token-age-13]
    public async Task Renew_NotConnectedOrNoIdentifier_TokenNotRead()
    {
        var (w, tokens, names) = ObjectCacheWorld();
        tokens.Cache(w.Id, 42);   // would be MemberMissing at "token expiry" if it were read
        w.Api.ServerState = ServerState.Offline;
        Assert.Equal(RenewalOutcome.NotConnected, (await Renew(w, names: names)).Outcome);

        w.Api.ServerState = ServerState.Connected;
        tokens.Identifier = () => null;
        Assert.Equal(RenewalOutcome.NoIdentifier, (await Renew(w, names: names)).Outcome);
    }

    [Fact] // [AC-psync-token-refresh-9][EDGE-psync-token-refresh-22]
    public async Task Renew_SongStartedDuringRun_NoGetNewToken()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Identifier = () => { w.SongActive = true; return Task.FromResult<JwtIdentifier?>(w.Id); };
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.SongActive, r.Outcome);
        Assert.Contains("a song started", r.Detail);
        Assert.Empty(w.Tokens.Calls);
    }

    public static TheoryData<Exception> Faults() => new()
    {
        new HttpRequestException("SECRET-MSG", null, HttpStatusCode.Unauthorized),
        new MareAuthFailureException("SECRET-MSG"),
        new InvalidOperationException("SECRET-MSG"),
    };

    [Theory] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-8]
    [MemberData(nameof(Faults))]
    public async Task Renew_GetNewTokenFaults_ReturnsFailed(Exception fault)
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Renew = (_, _, _) => Task.FromException<string>(fault);
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.Failed, r.Outcome);
        Assert.Equal("GetNewToken", r.Step);
        Assert.Contains(fault.GetType().Name, r.Detail);
        Assert.DoesNotContain("SECRET-MSG", r.Detail);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-9]
    public async Task Renew_SynchronousThrow_UnwrapsTargetInvocation()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Identifier = () => throw new KeyNotFoundException("SECRET-MSG");
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.Failed, r.Outcome);
        Assert.Equal("GetIdentifier: KeyNotFoundException", r.Detail);
    }

    [Theory] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-13]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Renew_TypeRenamed_MemberMissing(bool tokenProvider)
    {
        var w = new PlayerSyncWorld();
        var names = tokenProvider ? new PlayerSyncNames(TokenProviderType: "MareSynchronos.Gone.TokenProvider")
                                  : new PlayerSyncNames(ApiControllerType: "MareSynchronos.Gone.ApiController");
        var r = await Renew(w, names: names);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Contains("MareSynchronos.Gone", r.Detail);
        Assert.Empty(w.Tokens.Calls);
    }

    [Theory] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-14]
    [InlineData("instance")]
    [InlineData("_host")]
    [InlineData("ServerState")]
    [InlineData("GetIdentifier")]
    [InlineData("GetIdentifierNotTask")]
    [InlineData("GetNewToken")]
    [InlineData("_tokenCache")]
    public async Task Renew_MemberRenamed_MemberMissing(string member)
    {
        var w = new PlayerSyncWorld();
        object? manager = null;
        PlayerSyncNames? names = null;
        Func<int> laterCalls = () => w.Tokens.Calls.Count + w.Tokens.IdentifierCalls;
        string expectStep = member;
        switch (member)
        {
            case "instance":
                manager = new FakePluginManager(new LocalPluginNoInstance());
                expectStep = "LocalPlugin.instance";
                break;
            case "_host":
                manager = new FakePluginManager(new FakeLocalPlugin("MareSempiterne", true, new PluginNoHost()));
                break;
            case "ServerState":
                w.Provider.Services[typeof(ApiControllerNoState)] = new ApiControllerNoState();
                names = new PlayerSyncNames(ApiControllerType: typeof(ApiControllerNoState).FullName!);
                break;
            case "GetIdentifier":
                w.Provider.Services[typeof(TokenProviderNoGetIdentifier)] = new TokenProviderNoGetIdentifier();
                names = new PlayerSyncNames(TokenProviderType: typeof(TokenProviderNoGetIdentifier).FullName!);
                break;
            case "GetIdentifierNotTask":
                w.Provider.Services[typeof(TokenProviderIdentifierNotTask)] = new TokenProviderIdentifierNotTask();
                names = new PlayerSyncNames(TokenProviderType: typeof(TokenProviderIdentifierNotTask).FullName!);
                expectStep = "GetIdentifier";
                break;
            case "GetNewToken":
                var two = new TokenProviderTwoParamRenew(w.Id);
                w.Provider.Services[typeof(TokenProviderTwoParamRenew)] = two;
                names = new PlayerSyncNames(TokenProviderType: typeof(TokenProviderTwoParamRenew).FullName!);
                laterCalls = () => two.Calls;
                break;
            case "_tokenCache":
                var noCache = new TokenProviderNoCache(w.Id);
                w.Provider.Services[typeof(TokenProviderNoCache)] = noCache;
                names = new PlayerSyncNames(TokenProviderType: typeof(TokenProviderNoCache).FullName!);
                laterCalls = () => noCache.Calls;
                break;
        }
        var r = await Renew(w, manager, names);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal(expectStep, r.Step);
        Assert.Contains(expectStep, r.Detail);
        Assert.Equal(0, laterCalls());
    }

    [Theory] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-14]
    [InlineData("ApiController")]
    [InlineData("TokenProvider")]
    public async Task Renew_ServiceNotRegistered_MemberMissing(string service)
    {
        var w = new PlayerSyncWorld();
        w.Provider.Services.Remove(service == "ApiController" ? typeof(ApiController) : typeof(TokenProvider));
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal(service, r.Step);
        Assert.Equal(0, w.Tokens.IdentifierCalls);
        Assert.Empty(w.Tokens.Calls);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-14]
    public async Task Renew_HostWithoutServices_MemberMissing()
    {
        var w = new PlayerSyncWorld { Host = new object() };
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal("IHost.Services", r.Step);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-14]
    public async Task Renew_GetIdentifierReturnsPlainTask_MemberMissing()
    {
        var w = new PlayerSyncWorld();
        w.Provider.Services[typeof(TokenProviderPlainTaskIdentifier)] = new TokenProviderPlainTaskIdentifier();
        var r = await Renew(w, names: new PlayerSyncNames(TokenProviderType: typeof(TokenProviderPlainTaskIdentifier).FullName!));
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal("GetIdentifier", r.Step);
    }

    [Theory] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-16]
    [InlineData("noInstalled", DalamudPluginManager.InstalledPluginsProperty)]
    [InlineData("notEnumerable", DalamudPluginManager.InstalledPluginsProperty)]
    [InlineData("noInternalName", DalamudPluginManager.InternalNameProperty)]
    [InlineData("noIsLoaded", DalamudPluginManager.IsLoadedProperty)]
    [InlineData("isLoadedNotBool", DalamudPluginManager.IsLoadedProperty)]
    public async Task Renew_DalamudShapeMoved_MemberMissing(string shape, string step)
    {
        var w = new PlayerSyncWorld();
        object manager = shape switch
        {
            "noInstalled" => new ManagerNoInstalledPlugins(),
            "notEnumerable" => new ManagerInstalledNotEnumerable(),
            "noInternalName" => new FakePluginManager(new LocalPluginNoInternalName()),
            "noIsLoaded" => new FakePluginManager(new LocalPluginNoIsLoaded()),
            _ => new FakePluginManager(new LocalPluginIsLoadedNotBool()),
        };
        var r = await Renew(w, manager);
        Assert.Equal(RenewalOutcome.MemberMissing, r.Outcome);
        Assert.Equal(step, r.Step);
        Assert.Equal(0, w.Tokens.IdentifierCalls);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-8]
    public async Task Renew_CancelledByPlayerSyncItself_IsFailedNotCancelled()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Renew = (_, _, _) => Task.FromException<string>(new TaskCanceledException("SECRET-MSG"));
        var r = await Renew(w);
        Assert.Equal(RenewalOutcome.Failed, r.Outcome);
        Assert.Equal("GetNewToken: TaskCanceledException", r.Detail);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-9]
    public async Task Renew_SingleInnerAggregate_Unwrapped()
    {
        var w = new PlayerSyncWorld();
        w.Tokens.Renew = (_, _, _) => throw new AggregateException(new KeyNotFoundException("SECRET-MSG"));
        var r = await Renew(w);
        Assert.Equal("GetNewToken: KeyNotFoundException", r.Detail);
    }

    [Fact] // [AC-psync-token-refresh-4][EDGE-psync-token-refresh-15]
    public async Task Renew_PluginManagerProvider_MissingMemberThrowsOrNull()
    {
        Func<bool> idle = () => false;
        var missing = await new PlayerSyncTokenRenewer(() => throw new MissingMemberException(DalamudPluginManager.PluginManagerType), idle)
            .RenewAsync(CancellationToken.None);
        Assert.Equal(RenewalOutcome.MemberMissing, missing.Outcome);
        Assert.Contains(DalamudPluginManager.PluginManagerType, missing.Detail);

        var failed = await new PlayerSyncTokenRenewer(() => throw new InvalidOperationException("SECRET-MSG"), idle).RenewAsync(CancellationToken.None);
        Assert.Equal(RenewalOutcome.Failed, failed.Outcome);
        Assert.DoesNotContain("SECRET-MSG", failed.Detail);

        var none = await new PlayerSyncTokenRenewer(() => null, idle).RenewAsync(CancellationToken.None);
        Assert.Equal(RenewalOutcome.MemberMissing, none.Outcome);
    }

    [Fact] // [AC-psync-token-refresh-7][EDGE-psync-token-refresh-25]
    public void DescribeFailure_TypeAndStatusOnly()
    {
        Assert.Equal("GetNewToken: HttpRequestException (HTTP 401)",
            PlayerSyncTokenRenewer.DescribeFailure("GetNewToken", new HttpRequestException("SECRET-MSG", null, HttpStatusCode.Unauthorized)));
        Assert.Equal("GetNewToken: HttpRequestException",
            PlayerSyncTokenRenewer.DescribeFailure("GetNewToken", new HttpRequestException("SECRET-MSG")));
        Assert.DoesNotContain("SECRET-MSG", PlayerSyncTokenRenewer.DescribeFailure("x", new InvalidOperationException("SECRET-MSG")));
    }

    [Fact] // [EDGE-psync-token-refresh-16]
    public void DalamudInternals_ResolveByName_Cecil()
    {
        using var module = ModuleDefinition.ReadModule(typeof(IDalamudPluginInterface).Assembly.Location);
        TypeDefinition Type(string name) => module.Types.FirstOrDefault(t => t.FullName == name.Replace('+', '/'))
                                            ?? throw new Xunit.Sdk.XunitException("Dalamud has no " + name);

        var service = Type(DalamudPluginManager.ServiceType);
        Assert.Contains(service.Methods, m => m.Name == DalamudPluginManager.GetMethod && m.IsStatic && m.IsPublic && !m.HasParameters);

        var manager = Type(DalamudPluginManager.PluginManagerType);
        Assert.Contains(manager.Properties, p => p.Name == DalamudPluginManager.InstalledPluginsProperty && p.GetMethod is { IsPublic: true });

        var local = Type(DalamudPluginManager.LocalPluginType);
        Assert.Contains(local.Properties, p => p.Name == DalamudPluginManager.InternalNameProperty && p.PropertyType.FullName == "System.String");
        Assert.Contains(local.Properties, p => p.Name == DalamudPluginManager.IsLoadedProperty && p.PropertyType.FullName == "System.Boolean");
        Assert.Contains(local.Fields, f => f.Name == DalamudPluginManager.InstanceField && !f.IsStatic && !f.IsPublic);
    }

    [Fact] // [AC-psync-token-refresh-8][EDGE-psync-token-refresh-11]
    public async Task Renew_CancelledToken_ReturnsCancelled()
    {
        var w = new PlayerSyncWorld();
        var pre = new CancellationTokenSource();
        pre.Cancel();
        Assert.Equal(RenewalOutcome.Cancelled, (await w.Renewer().RenewAsync(pre.Token)).Outcome);

        var hang = new TaskCompletionSource<JwtIdentifier?>();
        w.Tokens.Identifier = () => hang.Task;
        var cts = new CancellationTokenSource();
        var running = w.Renewer().RenewAsync(cts.Token);
        cts.Cancel();
        var r = await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(RenewalOutcome.Cancelled, r.Outcome);
        Assert.Empty(w.Tokens.Calls);
    }
}

internal sealed class MareAuthFailureException(string reason) : Exception(reason);
