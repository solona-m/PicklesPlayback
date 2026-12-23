using System;
using System.Numerics;
using System.Text.Json.Nodes;
using Dalamud.Game.Config;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Sound;
using PicklesPlayback.Interop;

namespace PicklesPlayback.Qa;

/// <summary>
/// The harness's game reads (harness builds only, framework thread only). Sounds are read as plain fields, plus the two
/// calls Cue-cumber already makes: anything else follows pointers the sound thread may free. The only writes are the
/// game sound settings and the camera's first/third person view, both client side.
/// </summary>
internal sealed unsafe class QaGameProbe(GameSongEmitter emitters, IGameConfig config, IObjectTable objects, IClientState client, IGameGui gui) : IQaGameValues
{
    private static readonly SystemConfigOption[] Mutes =
    [
        SystemConfigOption.IsSndMaster, SystemConfigOption.IsSndBgm, SystemConfigOption.IsSndSe, SystemConfigOption.IsSndVoice,
        SystemConfigOption.IsSndEnv, SystemConfigOption.IsSndSystem, SystemConfigOption.IsSndPerform, SystemConfigOption.IsSoundAlways,
        SystemConfigOption.IsSoundBgmAlways, SystemConfigOption.IsSoundSeAlways, SystemConfigOption.IsSoundPerformAlways,
    ];

    private static readonly SystemConfigOption[] Volumes =
    [
        SystemConfigOption.SoundMaster, SystemConfigOption.SoundBgm, SystemConfigOption.SoundSe, SystemConfigOption.SoundVoice, SystemConfigOption.SoundEnv,
        SystemConfigOption.SoundSystem, SystemConfigOption.SoundPerform, SystemConfigOption.SoundPlayer, SystemConfigOption.SoundParty,
        SystemConfigOption.SoundOther, SystemConfigOption.SoundMicpos,
    ];

    public JsonObject Sound() => new()
    {
        ["hooks"] = emitters.Status.ToString(),
        ["emitters"] = Section(Emitters),
        ["pool"] = Section(Pool),
        ["manager"] = Section(Manager),
        ["config"] = Section(Config),
        ["character"] = Section(Character),
        ["camera"] = Section(CameraView),
    };

    // One part the game can't give right now is null with a reason; the rest still answers.
    private static JsonNode? Section(Func<JsonNode?> read)
    {
        try { return read(); }
        catch (Exception e) { return new JsonObject { ["unavailable"] = e.GetType().Name }; }
    }

    private JsonNode Emitters()
    {
        var list = new JsonArray();
        foreach (var e in emitters.Describe())
        {
            var o = new JsonObject { ["path"] = e.Path, ["state"] = e.State, ["clip"] = e.Clip != 0, ["playing"] = e.Playing };
            if (e.Clip != 0)
            {
                var s = (SoundData*)e.Clip;
                o["active"] = s->IsActive;
                o["loading"] = s->IsLoadingSoundResource;
                o["volume"] = s->Volume;
                o["speed"] = s->Speed;
                o["positional"] = s->IsPositional;
                o["position"] = new JsonArray(s->PosX, s->PosY, s->PosZ);
                o["category"] = s->VolumeCategory.ToString();
                o["localPlayer"] = s->IsLocalPlayer;
            }
            list.Add(o);
        }
        return list;
    }

    /// <summary>The player's own sounds as the song start check reads them, without hooks; and, for comparison, the game's own answer.</summary>
    private static JsonNode? Pool()
    {
        if (SoundPool.Read() is not { } sounds) return null;
        var list = new JsonArray();
        foreach (var s in sounds)
        {
            var o = new JsonObject { ["slot"] = s.Slot, ["file"] = s.File, ["loading"] = s.Loading, ["soundId"] = s.SoundId, ["driver"] = s.DriverIndex };
            fixed (SoundData* live = &SoundManager.Instance()->SoundDataPool->Entries[s.Slot])
                if (live->IsActive && (nint)live->SoundResourceHandle == s.Resource) o["playing"] = live->IsPlaying();
            list.Add(o);
        }
        return list;
    }

    private static JsonNode? Manager()
    {
        var m = SoundManager.Instance();
        if (m == null) return null;
        var volumes = new JsonArray();
        var muted = new JsonArray();
        foreach (float v in m->Volume) volumes.Add(v);
        foreach (bool b in m->BusMuted) muted.Add(b);
        return new JsonObject
        {
            ["disabled"] = m->Disabled, ["masterVolume"] = m->MasterVolume, ["activeVolume"] = m->ActiveVolume, ["windowInactive"] = m->WindowInactive,
            ["playWhenInactive"] = m->PlaySoundsWhenWindowInactive, ["busVolume"] = volumes, ["busMuted"] = muted,
        };
    }

    private JsonNode Config()
    {
        var o = new JsonObject();
        foreach (var option in Mutes) o[option.ToString()] = config.TryGet(option, out bool on) ? on : null;
        foreach (var option in Volumes) o[option.ToString()] = config.TryGet(option, out uint v) ? v : null;
        return o;
    }

    private JsonNode? Character()
    {
        if (!client.IsLoggedIn || objects.LocalPlayer is not { } me) return null;
        var c = (Character*)me.Address;
        var draw = c->DrawObject;
        // Zoomed in, only the head may be in the picture: any part of the body counts.
        bool projected = false, inView = false;
        for (float part = 0; part <= 1; part += 0.25f)
        {
            projected |= gui.WorldToScreen(me.Position + new Vector3(0, Math.Max(c->Height, 1f) * part, 0), out _, out bool visible);
            inView |= visible;
        }
        bool? firstPerson = Zoom() is { } z ? z[0] == 0 : null;
        return new JsonObject
        {
            ["mode"] = c->Mode.ToString(), ["emote"] = c->EmoteController.EmoteId, ["emoteLoop"] = c->Mode == CharacterModes.EmoteLoop,
            ["drawObject"] = draw != null, ["drawVisible"] = draw != null && draw->IsVisible, ["renderFlags"] = c->RenderFlags.ToString(),
            ["projected"] = projected, ["inView"] = inView, ["height"] = c->Height, ["firstPerson"] = firstPerson,
            // In first person your own body isn't drawn, wherever its position lands on the screen.
            ["onScreen"] = firstPerson == null ? null : firstPerson == false && draw != null && draw->IsVisible && projected && inView,
            ["position"] = new JsonArray(me.Position.X, me.Position.Y, me.Position.Z),
        };
    }

    private static JsonNode? CameraView()
    {
        var c = NormalCamera();
        if (c == null) return null;
        return new JsonObject { ["view"] = c->ZoomMode.ToString(), ["control"] = c->ControlMode.ToString(), ["distance"] = c->Distance, ["dirH"] = c->DirH, ["dirV"] = c->DirV };
    }

    // Only the ordinary world camera: never a lobby, spectator or aiming one.
    private static Camera* NormalCamera()
    {
        var m = CameraManager.Instance();
        return m != null && m->ActiveCameraIndex == 0 ? m->Camera : null;
    }

    private static float[]? Zoom()
    {
        var c = NormalCamera();
        return c == null ? null : [(float)c->ZoomMode, c->Distance];
    }

    // ------------------------------------------------------------------ IQaGameValues

    public float[]? Read(string item) => item switch
    {
        QaGameState.Camera => CameraFree() ? Zoom() : null,
        QaGameState.BgmMuted => Bool(SystemConfigOption.IsSndBgm),
        QaGameState.BackgroundSound => Bool(SystemConfigOption.IsSoundAlways),
        QaGameState.BackgroundMusic => Bool(SystemConfigOption.IsSoundBgmAlways),
        QaGameState.BackgroundEffects => Bool(SystemConfigOption.IsSoundSeAlways),
        _ => null,
    };

    public void Write(string item, float[] value)
    {
        switch (item)
        {
            case QaGameState.BgmMuted: config.Set(SystemConfigOption.IsSndBgm, value[0] != 0); break;
            case QaGameState.BackgroundSound: config.Set(SystemConfigOption.IsSoundAlways, value[0] != 0); break;
            case QaGameState.BackgroundMusic: config.Set(SystemConfigOption.IsSoundBgmAlways, value[0] != 0); break;
            case QaGameState.BackgroundEffects: config.Set(SystemConfigOption.IsSoundSeAlways, value[0] != 0); break;
            case QaGameState.Camera:
                if (!CameraFree()) throw new QaException(QaError.NotReady, "the camera isn't the player's right now");
                var c = NormalCamera();
                c->ZoomMode = value[0] == 0 ? CameraZoomMode.FirstPerson : CameraZoomMode.ThirdPerson;
                if (value.Length > 1 && value[1] >= c->MinDistance && value[1] <= c->MaxDistance) c->Distance = value[1];
                break;
        }
    }

    // Read and Write agree on this: a value that can be read is one that can be put back.
    private bool CameraFree()
    {
        var c = NormalCamera();
        return c != null && !c->IsEventCameraAutoControl && client.IsLoggedIn && !client.IsGPosing && objects.LocalPlayer != null;
    }

    private float[]? Bool(SystemConfigOption option) => config.TryGet(option, out bool on) ? [on ? 1 : 0] : null;
}
