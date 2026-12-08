using System;
using PicklesPlayback.Playback;
using PicklesPlayback.Localization;

namespace PicklesPlayback;

public enum CommandKind { ToggleWindow, Transport, OpenSettings, Help }

public sealed record CommandAction(CommandKind Kind, PlaybackCommand? Command = null);

public static class CommandParser
{
    public const string Name = "/pickles";

    /// <summary>Printed in chat, in the current language; the command words themselves stay English.</summary>
    public static string HelpText => Strings.Command.Help;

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
