using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;

namespace PicklesPlayback;

[Serializable]
public sealed class QueueItemData
{
    public string ModDirectory { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string OptionName { get; set; } = "";

    /// <summary>The dances and VFX this song changes (only the groups it changes); null or absent when none.</summary>
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore, ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<CueItemData>? Cue { get; set; }

    public bool ShouldSerializeCue() => Cue is { Count: > 0 };

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrEmpty(ModDirectory) && !string.IsNullOrEmpty(GroupName) && !string.IsNullOrEmpty(OptionName);

    /// <summary>This item's cue couldn't be read and was dropped (the song itself is kept).</summary>
    [JsonIgnore]
    internal bool CueDropped { get; private set; }

    public SongKey ToKey() => new(ModDirectory, GroupName, OptionName);

    public static QueueItemData From(SongKey k) => new() { ModDirectory = k.ModDirectory, GroupName = k.GroupName, OptionName = k.OptionName };

    private static readonly System.Text.RegularExpressions.Regex CuePath = new(@"\.Cue($|[\[.])", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    // Only an error at or under this item's Cue: the cue is dropped, the song stays. Newtonsoft reuses one error context
    // on the way up, so the path (not the member, which is the innermost one) says where it happened.
    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        if (error.Path == null || !CuePath.IsMatch(error.Path)) return;
        error.Handled = true;
        Cue = null;
        CueDropped = true;
    }
}

/// <summary>One change a song makes: a group of a dance &amp; VFX mod set to these options (Multi: 0..n, none = Off).</summary>
[Serializable]
public sealed class CueItemData
{
    [JsonIgnore]
    public string ModDirectory { get; set; } = "";

    [JsonIgnore]
    public string GroupName { get; set; } = "";

    [JsonIgnore]
    public List<string> Options { get; set; } = [];

    // Read as tokens: Newtonsoft can't recover from an object or a list where text was expected, so a hand-edited
    // {} would otherwise fail the whole settings file. Anything but text (or a list of text) leaves the change broken.
    [JsonProperty(nameof(ModDirectory))]
    private JToken? ModDirectoryJson { get => ModDirectory; set => ModDirectory = CueJson.Text(value, ref broken); }

    [JsonProperty(nameof(GroupName))]
    private JToken? GroupNameJson { get => GroupName; set => GroupName = CueJson.Text(value, ref broken); }

    [JsonProperty(nameof(Options))]
    private JToken? OptionsJson { get => new JArray(Options ?? []); set => Options = CueJson.TextList(value, ref broken); }

    private bool broken;

    [JsonIgnore]
    internal bool Broken => broken;

    /// <summary>No option count cap here: Clamp keeps over-cap lists as read (edits are capped).</summary>
    [JsonIgnore]
    public bool IsValid => !Broken && !string.IsNullOrEmpty(ModDirectory) && !string.IsNullOrEmpty(GroupName)
                           && Options != null && Options.All(o => !string.IsNullOrEmpty(o));

    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        error.Handled = true;
        broken = true;
    }
}

internal static class CueJson
{
    public static string Text(JToken? t, ref bool broken)
    {
        if (t is { Type: JTokenType.String }) return t.Value<string>() ?? "";
        broken = true;
        return "";
    }

    public static List<string> TextList(JToken? t, ref bool broken)
    {
        if (t is not JArray a) { broken = true; return []; }
        var list = new List<string>(a.Count);
        foreach (var item in a) list.Add(Text(item, ref broken));
        return list;
    }
}

/// <summary>A ticked dance &amp; VFX mod and the DJ's role overrides for its groups.</summary>
[Serializable]
public sealed class CueModData
{
    [JsonIgnore]
    public string ModDirectory { get; set; } = "";

    [JsonProperty(nameof(ModDirectory))]
    private JToken? ModDirectoryJson { get => ModDirectory; set => ModDirectory = CueJson.Text(value, ref broken); }

    private bool broken;

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<CueRoleData> Roles { get; set; } = [];

    /// <summary>
    /// Added because a queued song uses one of its dances from the Dances &amp; VFX panel, not ticked in Settings: only its
    /// dance groups are used, and it is dropped when nothing uses it (docs/design/installed-dances.md). Only a JSON true
    /// counts, so a hand edit can never make a ticked mod go away.
    /// </summary>
    [JsonIgnore]
    public bool AutoTicked { get; set; }

    [JsonProperty(nameof(AutoTicked))]
    private JToken? AutoTickedJson { get => AutoTicked ? new JValue(true) : null; set => AutoTicked = value is { Type: JTokenType.Boolean } && value.Value<bool>(); }

    public bool ShouldSerializeAutoTickedJson() => AutoTicked;

    [JsonIgnore]
    internal bool Broken => broken;

    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        error.Handled = true;
        broken = true;
    }
}

/// <summary>A dance the DJ set on a song from the Dances &amp; VFX panel (most recently used first).</summary>
[Serializable]
public sealed class RecentDanceData
{
    [JsonIgnore]
    public string ModDirectory { get; set; } = "";

    [JsonIgnore]
    public string GroupName { get; set; } = "";

    [JsonIgnore]
    public string OptionName { get; set; } = "";

    [JsonProperty(nameof(ModDirectory))]
    private JToken? ModDirectoryJson { get => ModDirectory; set => ModDirectory = CueJson.Text(value, ref broken); }

    [JsonProperty(nameof(GroupName))]
    private JToken? GroupNameJson { get => GroupName; set => GroupName = CueJson.Text(value, ref broken); }

    [JsonProperty(nameof(OptionName))]
    private JToken? OptionNameJson { get => OptionName; set => OptionName = CueJson.Text(value, ref broken); }

    private bool broken;

    [JsonIgnore]
    internal bool IsValid => !broken && !string.IsNullOrEmpty(ModDirectory) && !string.IsNullOrEmpty(GroupName) && !string.IsNullOrEmpty(OptionName);

    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        error.Handled = true;
        broken = true;
    }
}

[Serializable]
public sealed class CueRoleData
{
    [JsonIgnore]
    public string GroupName { get; set; } = "";

    [JsonProperty(nameof(GroupName))]
    private JToken? GroupNameJson { get => GroupName; set => GroupName = CueJson.Text(value, ref broken); }

    private bool broken;

    [JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
    public CueRole Role { get; set; }

    [JsonIgnore]
    internal bool Broken => broken;

    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        error.Handled = true;
        broken = true;
    }
}

/// <summary>The DJ's own energy for a song, keyed by its parsed base so it survives the editor renaming the option.</summary>
[Serializable]
public sealed class EnergyOverrideData
{
    public string ModDirectory { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string BaseName { get; set; } = "";

    [JsonIgnore]
    public int Energy { get; set; }

    // Read as a token so 7.5, true or {} can't derail the reader; anything but a 1..10 integer reads as 0 (invalid).
    [JsonProperty(nameof(Energy))]
    private JToken? EnergyJson
    {
        get => Energy;
        set => Energy = value is { Type: JTokenType.Integer } t && t.Value<long>() is >= 1 and <= 10 and var v ? (int)v : 0;
    }

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrEmpty(ModDirectory) && !string.IsNullOrEmpty(GroupName) && !string.IsNullOrEmpty(BaseName)
                           && Energy is >= 1 and <= 10;

    // A hand-edited bad value (7.5, null, "seven") leaves the entry invalid, so Clamp drops it, rather than failing the whole config.
    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error) => error.Handled = true;
}

[Serializable]
public sealed class SavedQueue
{
    public string Name { get; set; } = "";

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<QueueItemData> Items { get; set; } = [];

    public DateTime SavedUtc { get; set; }
}

/// <summary>
/// Plugin settings, saved by Dalamud. Lists replace on load (never append to a default), and <see cref="Clamp"/>
/// repairs anything a hand edit or an old build left behind without dropping stored queues.
/// </summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public const int CurrentVersion = 1;
    public const float DefaultDelaySeconds = 2.0f;
    public const float MaxDelaySeconds = 10.0f;
    public const int MaxSongMods = 8;
    public const int MaxSavedQueues = 200;
    public const int MaxSavedEntries = 20000;
    public const int MaxEnergyOverrides = 20000;
    public const int MaxCueMods = 16;             // ticked in Settings (panel-added mods have their own cap)
    public const int MaxAutoCueMods = 32;         // added from the Dances & VFX panel; each costs a settings read per switch
    public const int MaxRecentDances = 50;
    public const int MaxCueChanges = 64;
    public const int MaxCueOptions = 64;          // Penumbra's option mask is 64 bits; checked on edits only
    public const int MaxCueRoleOverrides = 4000;
    public const int MaxSavedCueChanges = 50000;  // across the current queue and every saved queue; DJ actions only

    public int Version { get; set; } = CurrentVersion;

    public float SwitchDelaySeconds { get; set; } = DefaultDelaySeconds;

    /// <summary>Do an emote when Play starts a song from stop.</summary>
    public bool PlayEmoteEnabled { get; set; } = true;

    /// <summary>Right-clicking a queued song, or adding songs to the end, runs Filter compatible.</summary>
    public bool AutoFilterCompatible { get; set; } = true;

    public const int DefaultCompatibleEnergyRange = 3;
    public const int MaxCompatibleEnergyRange = 9;

    /// <summary>Filter compatible's energy reach on either side of the song; 0 = the same energy only.</summary>
    public int CompatibleEnergyRange { get; set; } = DefaultCompatibleEnergyRange;

    public const int DefaultPreviewVolume = 50;

    /// <summary>Headphone mode's volume, 0..100 % (docs/design/headphone-mode.md).</summary>
    public int PreviewVolume { get; set; } = DefaultPreviewVolume;

    /// <summary>Emote sheet row id; 0 = the default (/stepdance).</summary>
    public int PlayEmoteId { get; set; }

    /// <summary>Do an emote when Stop is pressed during the On Play emote, so people synced to the DJ see the dance end.</summary>
    public bool StopEmoteEnabled { get; set; } = true;

    /// <summary>Emote sheet row id for the Stop emote; 0 = the default (/bow).</summary>
    public int StopEmoteId { get; set; }

    /// <summary>Do an expression after each song start's redraw (the redraw clears the face).</summary>
    public bool ExpressionEmoteEnabled { get; set; } = true;

    /// <summary>Emote sheet row id for the expression (Expressions category); 0 = the default (/smile).</summary>
    public int ExpressionEmoteId { get; set; }

    /// <summary>False until the DJ has confirmed or changed the song mod selection (first-run auto-pick runs only then).</summary>
    public bool SongModsChosen { get; set; }

    /// <summary>True once the DJ finished or skipped the feature tour, so it never starts on its own again.</summary>
    public bool TourSeen { get; set; }

    /// <summary>True once the DJ closed the Dances &amp; VFX notice or opened Settings, so it never shows again.</summary>
    [JsonIgnore]
    public bool CueNoticeSeen { get; set; }

    // Read as a token: Newtonsoft can't recover a bool from an object or a list, so a hand-edited {} would otherwise
    // fail the whole settings file. Only a JSON true counts; anything else reads as not seen.
    [JsonProperty(nameof(CueNoticeSeen))]
    private JToken? CueNoticeSeenJson { get => CueNoticeSeen; set => CueNoticeSeen = value?.Type == JTokenType.Boolean && value.Value<bool>(); }

    /// <summary>Show the playing song as the DJ's Honorific title (docs/design/honorific-title.md). Off by default: others see it.</summary>
    [JsonIgnore]
    public bool HonorificTitleEnabled { get; set; }

    // Read as a token, as CueNoticeSeen: only a JSON true counts, and a hand-edited bad value never fails the file.
    [JsonProperty(nameof(HonorificTitleEnabled))]
    private JToken? HonorificTitleEnabledJson { get => HonorificTitleEnabled; set => HonorificTitleEnabled = value?.Type == JTokenType.Boolean && value.Value<bool>(); }

    /// <summary>That title above the name (Honorific's prefix) instead of below it.</summary>
    [JsonIgnore]
    public bool HonorificTitleAbove { get; set; }

    [JsonProperty(nameof(HonorificTitleAbove))]
    private JToken? HonorificTitleAboveJson { get => HonorificTitleAbove; set => HonorificTitleAbove = value?.Type == JTokenType.Boolean && value.Value<bool>(); }

    /// <summary>Scroll the playing song's title above the DJ's head as a VFX (docs/design/title-scroller.md). Off by default: others see it.</summary>
    [JsonIgnore]
    public bool TitleVfxEnabled { get; set; }

    [JsonProperty(nameof(TitleVfxEnabled))]
    private JToken? TitleVfxEnabledJson { get => TitleVfxEnabled; set => TitleVfxEnabled = value?.Type == JTokenType.Boolean && value.Value<bool>(); }


    /// <summary>Experimental: switch songs without a redraw when only the song changes (docs/design/song-swap.md). Off by
    /// default: it hooks game functions.</summary>
    [JsonIgnore]
    public bool ExperimentalSongSwap { get; set; }

    [JsonProperty(nameof(ExperimentalSongSwap))]
    private JToken? ExperimentalSongSwapJson { get => ExperimentalSongSwap; set => ExperimentalSongSwap = value?.Type == JTokenType.Boolean && value.Value<bool>(); }

    /// <summary>Experimental: show a dance/VFX-only cue change by running the dance emote again instead of a redraw
    /// (docs/design/dance-vfx-swap.md). Takes effect only with <see cref="ExperimentalSongSwap"/>.</summary>
    [JsonIgnore]
    public bool ExperimentalCueSwap { get; set; }

    [JsonProperty(nameof(ExperimentalCueSwap))]
    private JToken? ExperimentalCueSwapJson { get => ExperimentalCueSwap; set => ExperimentalCueSwap = value?.Type == JTokenType.Boolean && value.Value<bool>(); }

    /// <summary>How <see cref="ExperimentalCueSwap"/> runs the dance again: its loop quietly, or a chosen emote.</summary>
    [JsonIgnore]
    public DanceRerunMode CueSwapMode { get; set; } = DanceRerunMode.RestartLoop;

    [JsonProperty(nameof(CueSwapMode))]
    private JToken? CueSwapModeJson
    {
        get => CueSwapMode.ToString();
        set => CueSwapMode = value?.Type == JTokenType.String && Enum.TryParse(value.Value<string>(), true, out DanceRerunMode m)
                             && Enum.IsDefined(m) && !int.TryParse(value.Value<string>(), out _) && !value.Value<string>()!.Contains(',')
                             ? m : DanceRerunMode.RestartLoop;   // one name only: "A, B" would parse as A|B
    }

    /// <summary>How the energy moves through an Auto mix.</summary>
    [JsonIgnore]
    public MixShape AutoMixShape { get; set; } = MixShape.Mountain;

    [JsonProperty(nameof(AutoMixShape))]
    private JToken? AutoMixShapeJson
    {
        get => AutoMixShape.ToString();
        set => AutoMixShape = value?.Type == JTokenType.String && Enum.TryParse(value.Value<string>(), true, out MixShape m)
                              && Enum.IsDefined(m) && !int.TryParse(value.Value<string>(), out _) && !value.Value<string>()!.Contains(',')
                              ? m : MixShape.Mountain;   // one name only, as above
    }

    /// <summary>The emote the chosen-emote mode plays (0 = none chosen).</summary>
    [JsonIgnore]
    public int CueSwapEmoteId { get; set; }

    [JsonProperty(nameof(CueSwapEmoteId))]
    private JToken? CueSwapEmoteIdJson
    {
        get => CueSwapEmoteId;
        set => CueSwapEmoteId = value?.Type == JTokenType.Integer && value.Value<long>() is var n && n is >= 1 and <= ushort.MaxValue ? (int)n : 0;
    }

    /// <summary>
    /// Make Player Sync renew its token when the main window opens (docs/design/player-sync-token-refresh.md). On by
    /// default: unlike the toggles above, only a JSON <c>false</c> turns it off, and a missing or bad value keeps it on.
    /// </summary>
    [JsonIgnore]
    public bool RenewPlayerSyncToken { get; set; } = true;

    [JsonProperty(nameof(RenewPlayerSyncToken))]
    private JToken? RenewPlayerSyncTokenJson
    {
        get => RenewPlayerSyncToken;
        set => RenewPlayerSyncToken = value?.Type != JTokenType.Boolean || value.Value<bool>();
    }

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> SongModDirectories { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<QueueItemData> CurrentQueue { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<SavedQueue> SavedQueues { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<EnergyOverrideData> EnergyOverrides { get; set; } = [];

    /// <summary>The dance &amp; VFX mods the DJ ticked, in order, with their role overrides.</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<CueModData> CueMods { get; set; } = [];

    /// <summary>Dances the DJ set on songs from the panel, most recent first (the panel lists these first).</summary>
    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<RecentDanceData> RecentDances { get; set; } = [];

    /// <summary>A song that changes the dance runs the On Play emote again after its redraw.</summary>
    public bool CueRerunEmote { get; set; } = true;

    /// <summary>DJ mod updates apply on their own when no song plays (docs/design/mod-update.md); off: Settings shows Update now.</summary>
    public bool ModUpdateAuto { get; set; } = true;


    /// <summary>The DJ mod folder to update when several installed copies qualify.</summary>
    public string? ModUpdateFolder { get; set; }

    /// <summary>The last update notice the player closed (release seq).</summary>
    public int ModUpdateNoticeSeenSeq { get; set; }

    /// <summary>The dances with old wings the player was last told about in chat, as a hash.</summary>
    public string OldWingsTold { get; set; } = "";

    // A malformed override list or dance &amp; VFX mod list is dropped on its own; any other bad setting still fails the
    // load as before. Bad cues are handled per item (QueueItemData), so one can't drop a whole queue.
    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        if (error.Path?.StartsWith(nameof(RecentDances), StringComparison.Ordinal) == true)
        {
            error.Handled = true;   // harmless to lose: dropped silently, no copy and no warning
            RecentDances = [];
            return;
        }
        if (error.Path?.StartsWith(nameof(EnergyOverrides), StringComparison.Ordinal) == true)
        {
            error.Handled = true;
            EnergyOverridesDropped = true;
        }
        else if (error.Path?.StartsWith(nameof(CueMods), StringComparison.Ordinal) == true
                 || error.Path is nameof(CueRerunEmote))   // a bad toggle keeps its default
        {
            error.Handled = true;
            CueModsDropped = true;
        }
    }

    /// <summary>The override list couldn't be read and was dropped; Load keeps a copy of the file.</summary>
    [JsonIgnore]
    internal bool EnergyOverridesDropped { get; private set; }

    /// <summary>Dance &amp; VFX settings (the mod list, or a malformed toggle) couldn't be read and were dropped or reset.</summary>
    [JsonIgnore]
    internal bool CueModsDropped { get; private set; }

    /// <summary>Some dance &amp; VFX data couldn't be read and was left out; Load keeps a copy of the file.</summary>
    [JsonIgnore]
    internal bool CueDataDropped =>
        CueModsDropped
        || (CueMods ?? []).Any(m => m == null || m.Broken || (m.Roles ?? []).Any(r => r == null || r.Broken))
        || AllItems().Any(i => i.CueDropped || (i.Cue ?? []).Any(c => c == null || c.Broken));

    private IEnumerable<QueueItemData> AllItems() =>
        (CurrentQueue ?? []).Concat((SavedQueues ?? []).Where(q => q != null).SelectMany(q => q.Items ?? [])).Where(i => i != null);

    /// <summary>Cue changes across the current queue and every saved queue (the total cap counts these).</summary>
    public int CueChangeCount => AllItems().Sum(i => i.Cue?.Count ?? 0);

    public static int ClampEnergyRange(int range) => Math.Clamp(range, 0, MaxCompatibleEnergyRange);

    public static int ClampPreviewVolume(int percent) => Math.Clamp(percent, 0, 100);

    /// <summary>1..65535 kept; any other int means the default.</summary>
    public static int ClampEmoteId(int id) => id is >= 1 and <= ushort.MaxValue ? id : 0;

    public static float ClampDelay(float seconds) =>
        float.IsNaN(seconds) || float.IsInfinity(seconds) ? DefaultDelaySeconds : Math.Clamp(seconds, 0f, MaxDelaySeconds);

    /// <summary>Ordered upgrade steps. A version newer than this build is kept as read; returns a warning then.</summary>
    public string? Migrate()
    {
        if (Version > CurrentVersion) return $"Config version {Version} is newer than this build ({CurrentVersion}); kept as read.";
        if (Version < 1) Version = 1; // v0 (none written) -> v1: no field changes
        return null;
    }

    /// <summary>
    /// Reads the settings without ever failing the load: an unreadable file gives defaults, a .bad copy and a warning.
    /// <paramref name="holdSaves"/> is true when no copy could be kept, so nothing should overwrite the file until a DJ edit.
    /// </summary>
    public static Configuration Load(Func<object?> read, Action keepCopy, out string? warning, out bool holdSaves)
    {
        warning = null;
        holdSaves = false;
        Configuration loaded;
        try { loaded = read() as Configuration ?? new Configuration(); }
        catch (Exception e)
        {
            string type = e.GetType().Name;
            try
            {
                keepCopy();
                warning = $"Settings couldn't be read ({type}); starting with defaults. A copy was kept as PicklesPlayback.json.bad.";
            }
            catch (Exception)
            {
                holdSaves = true;
                warning = $"Settings couldn't be read ({type}) and no copy could be kept; nothing is saved until you change something.";
            }
            return new Configuration();
        }
        bool energy = loaded.EnergyOverridesDropped, cue = loaded.CueDataDropped;
        if (energy || cue)
        {
            // One copy, one warning naming everything left out.
            string what = energy && cue ? "Your own energy values and some dances & VFX settings"
                        : energy ? "Your own energy values" : "Some dances & VFX settings";
            try
            {
                keepCopy();
                warning = what + " couldn't be read and were left out. A copy was kept as PicklesPlayback.json.bad.";
            }
            catch (Exception)
            {
                holdSaves = true;
                warning = what + " couldn't be read and no copy could be kept; nothing is saved until you change something.";
            }
        }
        return loaded;
    }

    /// <summary>Repairs nulls and bad values. Over-cap lists are kept as read; growth past the caps is refused elsewhere.</summary>
    public void Clamp()
    {
        SwitchDelaySeconds = ClampDelay(SwitchDelaySeconds);
        PlayEmoteId = ClampEmoteId(PlayEmoteId);
        StopEmoteId = ClampEmoteId(StopEmoteId);
        ExpressionEmoteId = ClampEmoteId(ExpressionEmoteId);
        CueSwapEmoteId = ClampEmoteId(CueSwapEmoteId);
        CompatibleEnergyRange = ClampEnergyRange(CompatibleEnergyRange);
        PreviewVolume = ClampPreviewVolume(PreviewVolume);
        SongModDirectories = (SongModDirectories ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList();
        CurrentQueue = (CurrentQueue ?? []).Where(i => i != null && i.IsValid).ToList();
        SavedQueues = (SavedQueues ?? []).Where(q => q != null && !string.IsNullOrWhiteSpace(q.Name)).ToList();
        foreach (var q in SavedQueues) q.Items = (q.Items ?? []).Where(i => i != null && i.IsValid).ToList();
        foreach (var i in AllItems()) ClampCue(i);
        CueMods = (CueMods ?? []).Where(m => m != null && !m.Broken && !string.IsNullOrWhiteSpace(m.ModDirectory))
            .GroupBy(m => m.ModDirectory, StringComparer.Ordinal).Select(g => g.First()).ToList();
        foreach (var m in CueMods)
            m.Roles = (m.Roles ?? []).Where(r => r != null && !r.Broken && !string.IsNullOrEmpty(r.GroupName) && Enum.IsDefined(r.Role))
                .GroupBy(r => r.GroupName, StringComparer.Ordinal).Select(g => g.Last()).ToList();
        RecentDances = (RecentDances ?? []).Where(r => r != null && r.IsValid)
            .GroupBy(r => (r.ModDirectory, r.GroupName, r.OptionName)).Select(g => g.First()).Take(MaxRecentDances).ToList();
        // Last entry wins for a repeated song.
        EnergyOverrides = (EnergyOverrides ?? []).Where(o => o != null && o.IsValid)
            .GroupBy(o => (o.ModDirectory, o.GroupName, o.BaseName)).Select(g => g.Last()).ToList();
    }

    public int SavedEntryCount => SavedQueues.Sum(q => q.Items.Count);

    // Broken or invalid changes go; a cue left empty is none. Over-cap cues are kept as read.
    private static void ClampCue(QueueItemData item)
    {
        if (item.Cue == null) return;
        var kept = item.Cue.Where(c => c != null && c.IsValid).ToList();
        item.Cue = kept.Count == 0 ? null : kept;
    }
}
