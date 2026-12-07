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
}

internal sealed class NullEmotePlayer : IEmotePlayer
{
    public bool Available => true;
    public bool IsUnlocked(ushort id) => false;
    public bool CanPlay(ushort id) => false;
    public bool Play(ushort id) => false;
    public bool IsDoing(ushort id) => false;
    public bool StopIfDoing(ushort id) => false;
}
