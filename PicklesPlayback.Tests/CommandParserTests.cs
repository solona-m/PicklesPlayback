using PicklesPlayback.Playback;
using Xunit;

namespace PicklesPlayback.Tests;

public class CommandParserTests
{
    [Theory] // [EDGE-playback-plugin-37]
    [InlineData("", CommandKind.ToggleWindow)]
    [InlineData("   ", CommandKind.ToggleWindow)]
    [InlineData(null, CommandKind.ToggleWindow)]
    [InlineData("PLAY", CommandKind.Transport)]
    [InlineData(" next ", CommandKind.Transport)]
    [InlineData("prev", CommandKind.Transport)]
    [InlineData("stop", CommandKind.Transport)]
    [InlineData("config", CommandKind.OpenSettings)]
    [InlineData("seek 30", CommandKind.Help)]
    [InlineData("banana", CommandKind.Help)]
    public void Variants(string? args, CommandKind kind) => Assert.Equal(kind, CommandParser.Parse(args).Kind);

    [Theory] // [AC-effect-browser-1]
    [InlineData("effects")]
    [InlineData("VFX")]
    [InlineData(" vfx ")]
    public void Effects_And_Vfx_OpenEffects(string args) => Assert.Equal(CommandKind.OpenEffects, CommandParser.Parse(args).Kind);

    [Fact] // [AC-playback-plugin-5]
    public void Transport_MapsToSameCommandsAsButtons()
    {
        Assert.Equal(new PlaybackCommand.Play(null) { Source = CommandSource.Chat }, CommandParser.Parse("play").Command);
        Assert.IsType<PlaybackCommand.Next>(CommandParser.Parse("next").Command);
        Assert.IsType<PlaybackCommand.Previous>(CommandParser.Parse("prev").Command);
        Assert.IsType<PlaybackCommand.Stop>(CommandParser.Parse("stop").Command);
    }

    [Fact] // [AC-penumbra-change-log-1]
    public void CommandParser_TransportCommandsAreChatSourced()
    {
        foreach (var word in new[] { "play", "next", "prev", "previous", "stop" })
            Assert.Equal(CommandSource.Chat, CommandParser.Parse(word).Command!.Source);
        Assert.Null(CommandParser.Parse("").Command);
        Assert.Null(CommandParser.Parse("help").Command);
    }
}
