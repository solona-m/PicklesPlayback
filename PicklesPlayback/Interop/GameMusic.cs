using System;
using System.Threading;
using System.Threading.Tasks;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;
using PicklesPlayback.Logging;
using PicklesPlayback.Preview;

namespace PicklesPlayback.Interop;

/// <summary>
/// Headphone mode's view of the game's BGM mute flag (<see cref="SystemConfigOption.IsSndBgm"/>, what /bgm toggles;
/// true = muted, as working plugins use it). Built from delegates so it can be tested; <see cref="For"/> only captures
/// lambdas, so building it never touches <c>IGameConfig</c> (whose sections block until Dalamud's first framework tick).
/// On the framework thread a write runs inline. Off it, an unmute is queued (a restore is never lost) and a mute is
/// refused, so a late mute can never land after the guard has let go.
/// </summary>
internal sealed class GameMusic(Func<bool?> read, Action<bool> write, Func<bool> onFrameworkThread,
                                Func<Action, Task> runOnFramework, ILogSink log) : IGameMusic
{
    public static GameMusic For(IGameConfig config, IFramework framework, ILogSink log) =>
        new(read: () => config.TryGet(SystemConfigOption.IsSndBgm, out bool muted) ? muted : null,
            write: muted => config.Set(SystemConfigOption.IsSndBgm, muted),
            onFrameworkThread: () => framework.IsInFrameworkUpdateThread,
            runOnFramework: action => framework.RunOnFrameworkThread(action),
            log);

    public bool TryGetMuted(out bool muted)
    {
        bool? value = read();
        muted = value ?? false;
        return value.HasValue;
    }

    public void SetMuted(bool muted)
    {
        if (onFrameworkThread())
        {
            write(muted);
            return;
        }
        if (muted) throw new InvalidOperationException("[Pickles] Headphone mode: muting needs the framework thread.");
        runOnFramework(() => write(false)).ContinueWith(
            t => log.Warning("[Pickles] Headphone mode: couldn't bring the game's music back ("
                             + (t.Exception?.GetBaseException().GetType().Name ?? "?") + "); type /bgm."),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }
}
