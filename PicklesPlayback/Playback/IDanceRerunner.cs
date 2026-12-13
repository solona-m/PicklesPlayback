namespace PicklesPlayback.Playback;

/// <summary>How a dance or VFX change is shown without a redraw (docs/design/dance-vfx-swap.md).</summary>
public enum DanceRerunMode
{
    /// <summary>The running emote's loop animation again, on this client only: no start part, nothing sent to the server.</summary>
    RestartLoop,
    /// <summary>The emote the DJ picked, played through the game (sent to the server, like typing it).</summary>
    ChosenEmote,
}

/// <param name="EmoteId">ChosenEmote: the emote to play (0 = none chosen). Ignored for RestartLoop.</param>
internal readonly record struct DanceRerun(DanceRerunMode Mode, ushort EmoteId);

/// <summary>Runs the dance emote Cue-cumber has running again, so the game loads a changed dance or VFX.</summary>
internal interface IDanceRerunner
{
    /// <summary>Null when a run can happen now; else a fixed English reason (log only). Game reads only, each through the
    /// emote guard.</summary>
    string? CannotRunAgain(DanceRerun request);

    /// <summary>One attempt now. True when the game took it. Never throws.</summary>
    bool RunAgain(DanceRerun request);

    /// <summary>The emote Cue-cumber has running is still running. False when not, or emotes are off.</summary>
    bool StillRunning();
}
