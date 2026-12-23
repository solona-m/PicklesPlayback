namespace PicklesPlayback.Emotes;

/// <summary>Runs emotes by game id. Never throws; false when the game says no or the call failed.</summary>
internal interface IEmotePlayer
{
    /// <summary>False once a game call has failed this session: no more game calls are made.</summary>
    bool Available { get; }
    bool IsUnlocked(ushort id);
    bool CanPlay(ushort id);
    bool Play(ushort id);
    /// <summary>True while the character is in this emote's loop. Read only.</summary>
    bool IsDoing(ushort id);
    /// <summary>Ends the character's emote loop, only while it is still this emote. True when it was stopped.</summary>
    bool StopIfDoing(ushort id);
    /// <summary>True when the character is walking, in another emote, or in a mode other than standing or this emote's loop. Read only.</summary>
    bool HasMovedOn(ushort id);
    /// <summary>Plays this emote's loop animation again on the local character only (no intro, nothing sent to the server),
    /// only while the character is drawn and still in this emote's loop. True when it was restarted.</summary>
    bool RestartLoop(ushort emoteId, ushort loopTimelineId);
    /// <summary>Why the last <see cref="RestartLoop"/> didn't restart it, for the log; null when it did or isn't known.</summary>
    string? RestartRefusal => null;
}

internal sealed class NullEmotePlayer : IEmotePlayer
{
    public bool Available => true;
    public bool IsUnlocked(ushort id) => false;
    public bool CanPlay(ushort id) => false;
    public bool Play(ushort id) => false;
    public bool IsDoing(ushort id) => false;
    public bool StopIfDoing(ushort id) => false;
    public bool HasMovedOn(ushort id) => false;
    public bool RestartLoop(ushort emoteId, ushort loopTimelineId) => false;
}
