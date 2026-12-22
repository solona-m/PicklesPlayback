using System;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback;

public enum CommandKind { ToggleWindow, Transport, OpenSettings, OpenEffects, Help }

public sealed record CommandAction(CommandKind Kind, PlaybackCommand? Command = null);

public static class CommandParser
{
    public const string Name = "/pickles";

    /// <summary>Printed in chat, in the current language; the command words themselves stay English.</summary>
    public static string HelpText => Strings.Command.Help;

    public static CommandAction Parse(string? args) => (args ?? "").Trim().ToLowerInvariant() switch
    {
        "" => new CommandAction(CommandKind.ToggleWindow),
        "play" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Play(null) { Source = CommandSource.Chat }),
        "next" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Next { Source = CommandSource.Chat }),
        "prev" or "previous" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Previous { Source = CommandSource.Chat }),
        "stop" => new CommandAction(CommandKind.Transport, new PlaybackCommand.Stop { Source = CommandSource.Chat }),
        "config" or "settings" => new CommandAction(CommandKind.OpenSettings),
        "effects" or "vfx" => new CommandAction(CommandKind.OpenEffects),
        _ => new CommandAction(CommandKind.Help),
    };
}
