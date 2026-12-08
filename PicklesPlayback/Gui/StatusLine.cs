using PicklesPlayback.Penumbra;
using PicklesPlayback.Localization;

namespace PicklesPlayback.Gui;

internal enum Tone { Ok, Info, Warn, Danger }

internal static class StatusLine
{
    public static (string Text, Tone Tone) For(PenumbraStatus status, CollectionState collection) => status switch
    {
        PenumbraStatus.Missing => (Messages.PenumbraMissing, Tone.Danger),
        PenumbraStatus.Incompatible => (Messages.PenumbraIncompatible, Tone.Danger),
        PenumbraStatus.ModsDisabled => (Messages.PenumbraModsDisabled, Tone.Warn),
        _ => collection switch
        {
            CollectionState.Ok => (Messages.Ready, Tone.Ok),
            CollectionState.NoCharacter => (Messages.NoCharacter, Tone.Warn),
            CollectionState.NoCollection => (Messages.NoCollection, Tone.Warn),
            _ => (Strings.NowPlaying.CheckingPenumbra, Tone.Info),
        },
    };
}
