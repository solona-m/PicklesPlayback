using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using Dalamud.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;
using PicklesPlayback.Library;

namespace PicklesPlayback;

[Serializable]
public sealed class QueueItemData
{
    public string ModDirectory { get; set; } = "";
    public string GroupName { get; set; } = "";
    public string OptionName { get; set; } = "";

    [JsonIgnore]
    public bool IsValid => !string.IsNullOrEmpty(ModDirectory) && !string.IsNullOrEmpty(GroupName) && !string.IsNullOrEmpty(OptionName);

    public SongKey ToKey() => new(ModDirectory, GroupName, OptionName);

    public static QueueItemData From(SongKey k) => new() { ModDirectory = k.ModDirectory, GroupName = k.GroupName, OptionName = k.OptionName };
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

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<string> SongModDirectories { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<QueueItemData> CurrentQueue { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<SavedQueue> SavedQueues { get; set; } = [];

    [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
    public List<EnergyOverrideData> EnergyOverrides { get; set; } = [];

    // A malformed override list is dropped on its own; any other bad setting still fails the load as before.
    [OnError]
    internal void OnError(StreamingContext _, ErrorContext error)
    {
        if (error.Path?.StartsWith(nameof(EnergyOverrides), StringComparison.Ordinal) != true) return;
        error.Handled = true;
        EnergyOverridesDropped = true;
    }

    /// <summary>The override list couldn't be read and was dropped; Load keeps a copy of the file.</summary>
    [JsonIgnore]
    internal bool EnergyOverridesDropped { get; private set; }

    public static int ClampEnergyRange(int range) => Math.Clamp(range, 0, MaxCompatibleEnergyRange);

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
        if (loaded.EnergyOverridesDropped)
        {
            try
            {
                keepCopy();
                warning = "Your own energy values couldn't be read and were left out. A copy was kept as PicklesPlayback.json.bad.";
            }
            catch (Exception)
            {
                holdSaves = true;
                warning = "Your own energy values couldn't be read and no copy could be kept; nothing is saved until you change something.";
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
        CompatibleEnergyRange = ClampEnergyRange(CompatibleEnergyRange);
        SongModDirectories = (SongModDirectories ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList();
        CurrentQueue = (CurrentQueue ?? []).Where(i => i != null && i.IsValid).ToList();
        SavedQueues = (SavedQueues ?? []).Where(q => q != null && !string.IsNullOrWhiteSpace(q.Name)).ToList();
        foreach (var q in SavedQueues) q.Items = (q.Items ?? []).Where(i => i != null && i.IsValid).ToList();
        // Last entry wins for a repeated song.
        EnergyOverrides = (EnergyOverrides ?? []).Where(o => o != null && o.IsValid)
            .GroupBy(o => (o.ModDirectory, o.GroupName, o.BaseName)).Select(g => g.Last()).ToList();
    }

    public int SavedEntryCount => SavedQueues.Sum(q => q.Items.Count);
}
