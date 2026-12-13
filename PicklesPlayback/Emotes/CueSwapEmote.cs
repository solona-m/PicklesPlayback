using PicklesPlayback.Playback;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The emote Change dances and VFX without redrawing me plays in its chosen-emote mode (docs/design/dance-vfx-swap.md):
/// its unlock state, asked on a refresh or after a change, and the Settings picker's view. 0 means none chosen.
/// </summary>
internal sealed class CueSwapEmote(IEmotePlayer player, EmoteCatalog catalog, EmoteGuard guard)
{
    private bool? unlocked;
    private ushort unlockFor;
    private bool unlockStale = true;

    public void MarkUnlockStale()
    {
        unlockStale = true;
        unlocked = null;
    }

    public void Refresh(bool due, bool playerPresent, Configuration config)
    {
        if (!(due || unlockStale) || !playerPresent || !Enabled(config) || guard.Off) return;
        if (Effective(config.CueSwapEmoteId) is not { } e) return;
        if (!guard.Try(() => player.IsUnlocked(e.Id), out bool u)) return;
        (unlocked, unlockFor, unlockStale) = (u, e.Id, false);
    }

    public PlayEmoteView View(Configuration config)
    {
        int id = config.CueSwapEmoteId;
        var effective = Effective(id);
        bool? shownUnlock = guard.Off || effective == null || unlockFor != effective.Id ? null : unlocked;
        return new PlayEmoteView(Enabled(config), id, effective, catalog.LoopInfoKnown ? catalog.LoopingChoices : catalog.Choices,
                                 catalog.Loaded, false, shownUnlock, guard.Off, WrongList: id != 0 && catalog.IsExpression(id));
    }

    /// <summary>False when the chosen emote is known not to loop; null when that isn't known (no id, or no loop info).</summary>
    public bool? Loops(Configuration config) =>
        catalog.LoopInfoKnown && Effective(config.CueSwapEmoteId) is { } e ? catalog.Loops(e.Id) : null;

    private static bool Enabled(Configuration c) => c.ExperimentalCueSwap && c.CueSwapMode == DanceRerunMode.ChosenEmote;

    private EmoteChoice? Effective(int id) => id != 0 && !catalog.IsExpression(id) ? catalog.Find(id) : null;
}
