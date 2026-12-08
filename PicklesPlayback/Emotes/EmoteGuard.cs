using System;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The session-wide "emotes are off" state shared by the On Play, On Stop and Expression emotes: one game call that throws turns
/// emotes off for all three, with a single warning. Never throws.
/// </summary>
internal sealed class EmoteGuard(IEmotePlayer player, ILogSink log)
{
    /// <summary>On after a game call failed: no more calls this session.</summary>
    public bool Disabled { get; private set; }

    public bool Off => Disabled || !player.Available;

    /// <summary>Runs the call; false when emotes are already off (no call made) or it threw (emotes off from now).</summary>
    public bool Try(Func<bool> call, out bool result)
    {
        result = false;
        if (Off) return false;
        try
        {
            result = call();
            return true;
        }
        catch (Exception e)
        {
            result = false;
            if (!Disabled) log.Warning("[Pickles] Emotes are off until the plugin reloads: " + e.GetType().Name);
            Disabled = true;
            return false;
        }
    }
}
