namespace PicklesPlayback.Playback;

/// <summary>Where a transport command came from: a window button, or a /pickles chat command.</summary>
public enum CommandSource { None, Window, Chat }

public enum ChangeReason { Play, PlayEntry, Next, Previous, Stop, SongEnded, QueueEnded, Retry, AllFailed, ApplyCue, Seek, Interrupted }

/// <summary>
/// What made Cue-cumber change Penumbra, for the log. Threaded from the command (or the automatic event) through the
/// engine to every Penumbra write and redraw, never guessed at the IPC layer. Retries and "every song failed" carry the
/// cause that started their chain. English diagnostic text, deliberately outside the localization scan.
/// </summary>
internal sealed record ChangeCause(ChangeReason Reason, CommandSource Source = CommandSource.None, ChangeCause? Origin = null)
{
    public static ChangeCause Of(PlaybackCommand command) => command switch
    {
        PlaybackCommand.Play { EntryId: not null } => new(ChangeReason.PlayEntry, command.Source),
        PlaybackCommand.Play => new(ChangeReason.Play, command.Source),
        PlaybackCommand.Next => new(ChangeReason.Next, command.Source),
        PlaybackCommand.Previous => new(ChangeReason.Previous, command.Source),
        PlaybackCommand.Seek => new(ChangeReason.Seek, command.Source),
        _ => new(ChangeReason.Stop, command.Source),
    };

    public static ChangeCause RetryOf(ChangeCause chain) => new(ChangeReason.Retry, Origin: Root(chain));
    public static ChangeCause AllFailedOf(ChangeCause chain) => new(ChangeReason.AllFailed, Origin: Root(chain));

    // A retry of a retry still names the action that started it all.
    private static ChangeCause Root(ChangeCause c) => c.Reason is ChangeReason.Retry or ChangeReason.AllFailed && c.Origin != null ? c.Origin : c;

    public string Describe() => Reason switch
    {
        ChangeReason.Retry => $"retry after a failed song (chain started by: {Origin?.Describe() ?? "?"})",
        ChangeReason.AllFailed => $"every song failed (chain started by: {Origin?.Describe() ?? "?"})",
        ChangeReason.SongEnded => "song ended (autoplay)",
        ChangeReason.QueueEnded => "queue ran out (autoplay)",
        ChangeReason.ApplyCue => "Apply now button",
        ChangeReason.Seek => "progress bar seek",
        ChangeReason.Interrupted => "playback interrupted",
        _ when Source == CommandSource.Chat => Reason switch
        {
            ChangeReason.Next => "/pickles next",
            ChangeReason.Previous => "/pickles prev",
            ChangeReason.Stop => "/pickles stop",
            _ => "/pickles play",
        },
        ChangeReason.PlayEntry => "Play on a queue row",
        ChangeReason.Next => "Next button",
        ChangeReason.Previous => "Previous button",
        ChangeReason.Stop => "Stop button",
        _ => "Play button",
    };
}
