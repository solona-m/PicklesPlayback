using System;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Sound;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Interop;

/// <summary>The song start check's view of the game (docs/design/song-start-log.md): plain fields and settings, read on the framework
/// thread. Building it touches nothing. Players are only counted.</summary>
/// <param name="headphone">Headphone mode is playing a song.</param>
internal sealed unsafe class GameSongStartProbe(IGameConfig config, IClientState client, IObjectTable objects, ICondition condition, IGameGui gui, Func<bool> headphone)
    : ISongStartProbe
{
    public SongStartScene Scene()
    {
        var manager = CameraManager.Instance();
        var camera = manager != null && manager->ActiveCameraIndex == 0 ? manager->Camera : null;   // only the ordinary world camera
        bool? first = camera == null ? null : camera->ZoomMode == CameraZoomMode.FirstPerson;
        bool? inView = null;
        if (objects.LocalPlayer is { } me && first != null)
        {
            var c = (Character*)me.Address;
            // Zoomed in, only the head may be in the picture: any part of the body counts. In first person it isn't drawn at all.
            bool any = false;
            for (float part = 0; part <= 1; part += 0.25f)
                any |= gui.WorldToScreen(me.Position + new Vector3(0, Math.Max(c->Height, 1f) * part, 0), out _, out bool visible) && visible;
            inView = any && first == false;
        }
        int players = objects.Count(o => o.ObjectKind == ObjectKind.Pc);
        return new SongStartScene(inView, camera == null ? null : camera->Distance, first, Math.Max(0, players - 1));
    }

    public SongStartSample Read()
    {
        SongStartDance? dance = null;
        if (client.IsLoggedIn && objects.LocalPlayer is { } me)
        {
            var c = (Character*)me.Address;
            var body = c->DrawObject;
            dance = new SongStartDance(c->Mode.ToString(), c->Mode == CharacterModes.EmoteLoop, c->EmoteController.EmoteId,
                                       c->Timeline.TimelineSequencer.TimelineIds[0], (nint)body, body != null && body->IsVisible,
                                       c->Timeline.TimelineSequencer.SchedulerTimelines[0].Value != null);   // only whether there is one
        }
        var sound = SoundManager.Instance();
        var audio = new SongStartAudio(Either(Flag(SystemConfigOption.IsSndBgm), Flag(SystemConfigOption.IsSndMaster)), Number(SystemConfigOption.SoundBgm),
                                       Number(SystemConfigOption.SoundMaster), Number(SystemConfigOption.SoundPlayer), sound == null ? null : !sound->WindowInactive,
                                       Both(Flag(SystemConfigOption.IsSoundAlways), Flag(SystemConfigOption.IsSoundBgmAlways)), headphone());
        bool staged = client.IsGPosing || condition[ConditionFlag.OccupiedInCutSceneEvent] || condition[ConditionFlag.WatchingCutscene] || condition[ConditionFlag.WatchingCutscene78];
        return new SongStartSample(dance, audio, staged, SoundPool.Read());
    }

    private bool? Flag(SystemConfigOption option) => config.TryGet(option, out bool on) ? on : null;
    private uint? Number(SystemConfigOption option) => config.TryGet(option, out uint v) ? v : null;
    private static bool? Either(bool? a, bool? b) => a == true || b == true ? true : a == null || b == null ? null : false;
    private static bool? Both(bool? a, bool? b) => a == false || b == false ? false : a == null || b == null ? null : true;
}
