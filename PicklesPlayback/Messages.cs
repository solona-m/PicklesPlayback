namespace PicklesPlayback;

/// <summary>English UI text in one place, ready to translate later.</summary>
internal static class Messages
{
    public const string PlayingCantBeRemoved = "The playing song can't be removed. Use Next or Stop.";
    public const string NoBpmOrKey = "This song has no BPM or key in its name.";
    public const string PenumbraMissing = "Penumbra isn't running. Cue-cumber needs it to switch songs.";
    public const string PenumbraIncompatible = "This Penumbra version isn't supported (needs API 5).";
    public const string PenumbraModsDisabled = "Penumbra mods are turned off.";
    public const string NoCharacter = "Your character isn't loaded.";
    public const string NoCollection = "Your character has no Penumbra collection.";
    public const string Ready = "Ready.";

    public const string EntryStale = "This song is no longer in the mod.";
    public const string DuplicateName = "Duplicate name in playlist, only the first can play (rename in the editor).";
    public const string NotLoaded = "Not loaded in Penumbra, reload the mod.";
    public const string NoOffOption = "This playlist has no Off option, so the song can't be silenced from here.";
    public const string NothingPlayable = "Nothing in the queue can be played.";
    public const string AllFailed = "No song in the queue could be selected in Penumbra.";
    public const string PenumbraStopped = "Penumbra stopped. Press Play to restart the song.";
    public const string ZoneChange = "Zone change or logout. Press Play to restart the song.";
    public const string PenumbraNotAvailable = "Penumbra isn't available.";
    public const string WaitingForCharacter = "Waiting for your character to redraw.";

    public static string GroupHasNoOff(string group) => $"Playlist '{group}' has no Off option and may override this song.";
}
