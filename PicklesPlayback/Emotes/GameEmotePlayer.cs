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
/// A re-run after a dance change or a silent song start only restarts the emote's loop animation on this client (<see cref="RestartLoop"/>): no intro, nothing
/// broadcast. Only managed exceptions are caught, so the native call is reached only past the gates before it.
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

    public bool IsDoing(ushort id)
    {
        if (unavailable || !clientState.IsLoggedIn || objects.LocalPlayer is not { } me) return false;
        try { return Looping((Character*)me.Address, id); }
        catch (Exception e) { return Fail(e); }
    }

    public bool StopIfDoing(ushort id)
    {
        if (unavailable || !clientState.IsLoggedIn || objects.LocalPlayer is not { } me) return false;
        try
        {
            var chara = (Character*)me.Address;
            if (!Looping(chara, id)) return false;
            chara->SetMode(CharacterModes.Normal, 0);
            return true;
        }
        catch (Exception e) { return Fail(e); }
    }

    public bool HasMovedOn(ushort id)
    {
        if (unavailable || !clientState.IsLoggedIn || objects.LocalPlayer is not { } me) return false;
        try
        {
            var chara = (Character*)me.Address;
            if (chara->Mode != CharacterModes.Normal && !Looping(chara, id)) return true;
            if (chara->EmoteController.EmoteId is var doing && doing != 0 && doing != id) return true;
            var map = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap.Instance();
            return map != null && map->IsPlayerMoving;
        }
        catch (Exception e) { return Fail(e); }
    }

    public string? RestartRefusal { get; private set; }

    public bool RestartLoop(ushort emoteId, ushort loopTimelineId)
    {
        RestartRefusal = unavailable ? "emotes are off" : !clientState.IsLoggedIn ? "not logged in" : clientState.IsGPosing ? "group pose" : Blocked() ? "the character is busy" : "no character";
        if (unavailable || !clientState.IsLoggedIn || clientState.IsGPosing || Blocked() || objects.LocalPlayer is not { } me) return false;
        try
        {
            var chara = (Character*)me.Address;
            RestartRefusal = chara->DrawObject == null ? "the character isn't drawn" : chara->Mode != CharacterModes.EmoteLoop ? "not in an emote loop" : "in another emote";
            if (chara->DrawObject == null || !Looping(chara, emoteId)) return false;
            RestartRefusal = null;
            chara->Timeline.TimelineSequencer.PlayTimeline(loopTimelineId, null);
            return true;
        }
        catch (Exception e) { return Fail(e); }
    }

    // Only our own emote counts: the loop must still be this emote id.
    private static bool Looping(Character* chara, ushort id) =>
        chara != null && chara->Mode == CharacterModes.EmoteLoop && chara->EmoteController.EmoteId == id;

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
