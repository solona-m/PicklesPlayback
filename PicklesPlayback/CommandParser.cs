using System;
using PicklesPlayback.Playback;

namespace PicklesPlayback;

public enum CommandKind { ToggleWindow, Transport, OpenSettings, Help }

public sealed record CommandAction(CommandKind Kind, PlaybackCommand? Command = null);

public static class CommandParser
{
    public const string Name = "/pickles";

    public const string HelpText =
        "/pickles: open or close the window · /pickles play | next | prev | stop: control the queue · /pickles config: settings";

    public static CommandAction Parse(string? args) => (args ?? "").Trim().ToLowerInvariant() switch
    {
        "" => new CommandAction(CommandKind.ToggleWindow),
        "play" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Play(null)),
        "next" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Next()),
        "prev" or "previous" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Previous()),
        "stop" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Stop()),
        "config" or "settings" => new CommandAction(CommandKind.OpenSettings),
        _ => new CommandAction(CommandKind.Help),
    };
}
