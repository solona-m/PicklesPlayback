namespace PicklesPlayback.Emotes;

/// <summary>Runs emotes by game id. Never throws; false when the game says no or the call failed.</summary>
internal interface IEmotePlayer
{
    /// <summary>False once a game call has failed this session: no more game calls are made.</summary>
    bool Available { get; }
    bool IsUnlocked(ushort id);
    bool CanPlay(ushort id);
    bool Play(ushort id);
}

internal sealed class NullEmotePlayer : IEmotePlayer
{
    public bool Available => true;
    public bool IsUnlocked(ushort id) => false;
    public bool CanPlay(ushort id) => false;
    public bool Play(ushort id) => false;
}
