using System.Reflection;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;
using PicklesPlayback.Interop;
using PicklesPlayback.Tests.Support;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>Headphone mode's adapter over Dalamud's game config for the BGM mute flag (/bgm).</summary>
public class GameMusicTests
{
    private readonly FakeLog log = new();
    private bool onThread = true;
    private bool? value = false;
    private readonly List<bool> writes = new();
    private readonly List<Action> queued = new();
    private int reads, threadChecks, runs;
    private Task runResult = Task.CompletedTask;

    private GameMusic Make() => new(
        read: () => { reads++; return value; },
        write: m => writes.Add(m),
        onFrameworkThread: () => { threadChecks++; return onThread; },
        runOnFramework: a => { runs++; queued.Add(a); return runResult; },
        log);

    [Theory] // [EDGE-headphone-bgm-mute-22]
    [InlineData(true)]
    [InlineData(false)]
    public void SetMuted_OnFrameworkThread_WritesInline(bool muted)
    {
        Make().SetMuted(muted);
        Assert.Equal([muted], writes);
        Assert.Equal(0, runs);
    }

    [Fact] // [EDGE-headphone-bgm-mute-22]
    public void SetMuted_False_OffFrameworkThread_QueuesWrite()
    {
        onThread = false;
        var music = Make();
        music.SetMuted(false);
        Assert.Empty(writes);
        Assert.Single(queued)();
        Assert.Equal([false], writes);

        runResult = Task.FromException(new InvalidOperationException("config"));
        music.SetMuted(false);
        Assert.True(SpinWait.SpinUntil(() => log.Lines.Any(l => l.Level == "Warning"), TimeSpan.FromSeconds(5)));
        Assert.Equal("[Pickles] Headphone mode: couldn't bring the game's music back (InvalidOperationException); type /bgm.",
                     log.Lines.Single(l => l.Level == "Warning").Text);
    }

    [Fact] // [EDGE-headphone-bgm-mute-30]
    public void SetMuted_True_OffFrameworkThread_Refuses()
    {
        onThread = false;
        var e = Assert.Throws<InvalidOperationException>(() => Make().SetMuted(true));
        Assert.StartsWith("[Pickles] ", e.Message);
        Assert.Empty(writes);
        Assert.Equal(0, runs);
    }

    [Fact] // [EDGE-headphone-bgm-mute-23]
    public void TryGetMuted_ReadNull_ReturnsFalse()
    {
        value = null;
        Assert.False(Make().TryGetMuted(out _));
    }

    [Fact] // [EDGE-headphone-bgm-mute-23]
    public void TryGetMuted_ReadTrue_ReturnsTrueMuted()
    {
        value = true;
        Assert.True(Make().TryGetMuted(out bool muted));
        Assert.True(muted);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-31]
    public void Construct_CallsNoDelegate()
    {
        Make();
        Assert.Equal(0, reads + threadChecks + runs);
        Assert.Empty(writes);
    }

    [Fact] // [AC-headphone-bgm-mute-9][EDGE-headphone-bgm-mute-31][EDGE-headphone-bgm-mute-30][EDGE-headphone-bgm-mute-23][EDGE-headphone-bgm-mute-22]
    public void For_RealFactory_WithDispatchProxyConfigAndFramework()
    {
        var calls = new List<(string Name, Type[] Types, object?[] Args)>();
        var config = DispatchProxy.Create<IGameConfig, ConfigProxy>();
        var cp = (ConfigProxy)(object)config;
        cp.Calls = calls;
        var framework = DispatchProxy.Create<IFramework, FrameworkProxy>();
        var fp = (FrameworkProxy)(object)framework;
        fp.Calls = calls;

        // (a) building it touches neither
        var music = GameMusic.For(config, framework, log);
        Assert.Empty(calls);

        // (b) reads go through TryGet(SystemConfigOption, out bool) with IsSndBgm
        cp.Value = true;
        Assert.True(music.TryGetMuted(out bool muted));
        Assert.True(muted);
        var read = Assert.Single(calls);
        Assert.Equal("TryGet", read.Name);
        Assert.Equal([typeof(SystemConfigOption), typeof(bool).MakeByRefType()], read.Types);
        Assert.Equal(SystemConfigOption.IsSndBgm, read.Args[0]);
        cp.Found = false;
        Assert.False(music.TryGetMuted(out _));
        cp.Found = true;

        // (c) on the framework thread: Set(SystemConfigOption, bool), never the uint overload
        calls.Clear();
        fp.OnThread = true;
        music.SetMuted(true);
        music.SetMuted(false);
        var sets = calls.Where(c => c.Name == "Set").ToList();
        Assert.Equal(2, sets.Count);
        Assert.All(sets, s => Assert.Equal([typeof(SystemConfigOption), typeof(bool)], s.Types));
        Assert.All(sets, s => Assert.Equal(SystemConfigOption.IsSndBgm, s.Args[0]));
        Assert.Equal([true, false], sets.Select(s => (bool)s.Args[1]!));
        Assert.DoesNotContain(calls, c => c.Name == "RunOnFrameworkThread");

        // (d) off it, a mute is refused and touches nothing but the thread check
        calls.Clear();
        fp.OnThread = false;
        Assert.Throws<InvalidOperationException>(() => music.SetMuted(true));
        Assert.Equal(["get_IsInFrameworkUpdateThread"], calls.Select(c => c.Name));

        // (e) off it, an unmute is queued; running it reaches Set(…, false)
        calls.Clear();
        music.SetMuted(false);
        var run = Assert.Single(calls, c => c.Name == "RunOnFrameworkThread");
        Assert.Equal([typeof(Action)], run.Types);
        Assert.DoesNotContain(calls, c => c.Name == "Set");
        ((Action)run.Args[0]!)();
        var late = Assert.Single(calls, c => c.Name == "Set");
        Assert.Equal([typeof(SystemConfigOption), typeof(bool)], late.Types);
        Assert.Equal(false, late.Args[1]);
    }

    public class ConfigProxy : DispatchProxy
    {
        public List<(string, Type[], object?[])> Calls = null!;
        public bool Value;
        public bool Found = true;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var a = args ?? Array.Empty<object?>();
            Calls.Add((method!.Name, method.GetParameters().Select(p => p.ParameterType).ToArray(), a));
            switch (method.Name)
            {
                case "TryGet":
                    a[1] = Value;
                    return Found;
                case "Set":
                    return null;
                default:
                    throw new NotSupportedException(method.Name);
            }
        }
    }

    public class FrameworkProxy : DispatchProxy
    {
        public List<(string, Type[], object?[])> Calls = null!;
        public bool OnThread;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            var a = args ?? Array.Empty<object?>();
            Calls.Add((method!.Name, method.GetParameters().Select(p => p.ParameterType).ToArray(), a));
            return method.Name switch
            {
                "get_IsInFrameworkUpdateThread" => OnThread,
                "RunOnFrameworkThread" when method.ReturnType == typeof(Task) => Task.CompletedTask,
                _ => throw new NotSupportedException(method.Name),
            };
        }
    }
}
