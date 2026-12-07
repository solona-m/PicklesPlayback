using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Emotes;

/// <summary>
/// The only place that calls the game for emotes, by id (never through chat). Framework thread only.
/// A failed call (e.g. a signature that didn't resolve after a patch) turns emotes off for the session.
/// </summary>
internal sealed unsafe class GameEmotePlayer(IClientState clientState, IObjectTable objects, ICondition condition, ILogSink log) : IEmotePlayer
{
    private bool unavailable;

    public bool Available => !unavailable;

    public bool IsUnlocked(ushort id)
    {
        if (unavailable) return false;
        try
        {
            var ui = UIState.Instance();
            return ui != null && ui->IsEmoteUnlocked(id);
        }
        catch (Exception e) { return Fail(e); }
    }

    public bool CanPlay(ushort id)
    {
        if (unavailable || !clientState.IsLoggedIn || clientState.IsGPosing || Blocked()) return false;
        try
        {
            var em = FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteManager.Instance();
            return em != null && em->CanExecuteEmote(id);
        }
        catch (Exception e) { return Fail(e); }
    }

    public bool Play(ushort id)
    {
        if (unavailable) return false;
        try
        {
            var em = FFXIVClientStructs.FFXIV.Client.Game.Control.EmoteManager.Instance();
            return em != null && em->ExecuteEmote(id, null);
        }
        catch (Exception e) { return Fail(e); }
    }

    public bool StopIfDoing(ushort id)
    {
        if (unavailable || !clientState.IsLoggedIn || objects.LocalPlayer is not { } me) return false;
        try
        {
            var chara = (Character*)me.Address;
            if (chara == null || chara->Mode != CharacterModes.EmoteLoop || chara->EmoteController.EmoteId != id) return false;
            chara->SetMode(CharacterModes.Normal, 0);
            return true;
        }
        catch (Exception e) { return Fail(e); }
    }

    // [AC-playback-plugin-23] states where an emote can't or shouldn't run
    private bool Blocked() =>
        condition[ConditionFlag.Mounted] || condition[ConditionFlag.InCombat] || condition[ConditionFlag.BetweenAreas]
        || condition[ConditionFlag.BetweenAreas51] || condition[ConditionFlag.OccupiedInCutSceneEvent]
        || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78]
        || condition[ConditionFlag.Casting] || condition[ConditionFlag.Unconscious] || condition[ConditionFlag.Jumping]
        || condition[ConditionFlag.RidingPillion] || condition[ConditionFlag.Mounting] || condition[ConditionFlag.InFlight]
        || condition[ConditionFlag.Performing] || condition[ConditionFlag.LoggingOut] || condition[ConditionFlag.Transformed];

    private bool Fail(Exception e)
    {
        unavailable = true;
        log.Warning("[Pickles] Emotes are off until the plugin reloads: " + e.GetType().Name);
        return false;
    }
}
