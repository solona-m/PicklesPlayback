using System;
using System.Collections.Generic;
using System.Linq;

namespace PicklesPlayback.Emotes;

internal sealed record EmoteRow(uint RowId, string Name, string Command);

internal sealed record EmoteChoice(ushort Id, string Name, string Command)
{
    public string Label => $"{Name} ({Command})";
}

/// <summary>The emotes a DJ can pick, and the defaults (/stepdance on Play, /bow on Stop, found through the English sheet).</summary>
internal sealed class EmoteCatalog
{
    public const string DefaultCommand = "/stepdance";
    public const string DefaultStopCommand = "/bow";

    public static readonly EmoteCatalog Empty = new(Array.Empty<EmoteChoice>(), null, null, false);

    private readonly Dictionary<int, EmoteChoice> byId;

    private EmoteCatalog(IReadOnlyList<EmoteChoice> choices, ushort? defaultId, ushort? stopDefaultId, bool loaded)
    {
        Choices = choices;
        DefaultId = defaultId;
        StopDefaultId = stopDefaultId;
        Loaded = loaded;
        byId = choices.ToDictionary(c => (int)c.Id);
    }

    /// <summary>Named rows with a command and an id in 1..65535, by name then id.</summary>
    public IReadOnlyList<EmoteChoice> Choices { get; }
    public ushort? DefaultId { get; }
    public ushort? StopDefaultId { get; }
    public bool Loaded { get; }

    public static EmoteCatalog Build(IEnumerable<EmoteRow> local, IEnumerable<(uint RowId, IReadOnlyList<string> Commands)> english)
    {
        var choices = local
            .Where(r => r.RowId is >= 1 and <= ushort.MaxValue && !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Command))
            .GroupBy(r => r.RowId).Select(g => g.First())
            .Select(r => new EmoteChoice((ushort)r.RowId, r.Name.Trim(), r.Command.Trim()))
            .OrderBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(c => c.Id)
            .ToList();
        var ids = choices.Select(c => (uint)c.Id).ToHashSet();
        var en = english.ToList();
        return new EmoteCatalog(choices, FindDefault(ids, en, DefaultCommand), FindDefault(ids, en, DefaultStopCommand), true);
    }

    // The lowest listed row whose English commands include this one.
    private static ushort? FindDefault(HashSet<uint> ids, List<(uint RowId, IReadOnlyList<string> Commands)> english, string command) =>
        english
            .Where(e => ids.Contains(e.RowId) && e.Commands.Any(c => string.Equals(c?.Trim(), command, StringComparison.OrdinalIgnoreCase)))
            .Select(e => (ushort?)e.RowId).OrderBy(id => id).FirstOrDefault();

    public EmoteChoice? Find(int id) => byId.GetValueOrDefault(id);

    /// <summary>0 means the default; an id not in this game version gives null.</summary>
    public EmoteChoice? Effective(int configuredId) =>
        configuredId == 0 ? (DefaultId is { } d ? Find(d) : null) : Find(configuredId);

    /// <summary>The Stop emote: 0 means the default (/bow); an id not in this game version gives null.</summary>
    public EmoteChoice? EffectiveStop(int configuredId) =>
        configuredId == 0 ? (StopDefaultId is { } d ? Find(d) : null) : Find(configuredId);
}
