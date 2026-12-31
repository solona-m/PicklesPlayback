using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace PicklesPlayback.Emotes;

/// <summary>An Emote sheet row; <paramref name="CategoryId"/> is its EmoteCategory row (3 = Expressions, 0 = unknown);
/// <paramref name="LoopTimelineId"/> is its loop ActionTimeline (the sheet's ActionTimeline[0], 0 = none);
/// <paramref name="ModeId"/> is its EmoteMode row (0 = none: a one-shot emote such as /bow; dances and sitting have one);
/// <paramref name="LoopKey"/> is that timeline's Key ("emote/dance_male_loop"); <paramref name="HoldsLoop"/>: its mode is a
/// dance's, which loops until the player moves (sitting and sleeping are other modes).</summary>
internal sealed record EmoteRow(uint RowId, string Name, string Command, uint CategoryId = 0, uint LoopTimelineId = 0, uint ModeId = 0,
                                string LoopKey = "", bool HoldsLoop = false);

internal sealed record EmoteChoice(ushort Id, string Name, string Command)
{
    public string Label => $"{Name} ({Command})";
}

/// <summary>
/// The emotes a DJ can pick, split into expressions (picked under Expression only) and the rest (On Play and On Stop),
/// with the defaults /stepdance (Play), /bow (Stop) and /smile (Expression), found through the English sheet.
/// </summary>
internal sealed class EmoteCatalog
{
    public const string DefaultCommand = "/stepdance";
    public const string DefaultStopCommand = "/bow";
    public const string DefaultExpressionCommand = "/smile";

    /// <summary>EmoteCategory row of the Expressions category (a row id, the same in every client language).</summary>
    public const uint ExpressionsCategoryId = 3;

    public static readonly EmoteCatalog Empty = new(Array.Empty<EmoteChoice>(), Array.Empty<EmoteChoice>(), null, null, null, false,
                                                    new Dictionary<int, ushort>(), new HashSet<int>(),
                                                    new Dictionary<string, IReadOnlyList<ushort>>());

    private readonly Dictionary<int, EmoteChoice> byId;
    private readonly HashSet<int> expressionIds;
    private readonly Dictionary<int, ushort> loops;
    private readonly HashSet<int> looping;
    private readonly Dictionary<string, IReadOnlyList<ushort>> danceKeys;   // a dance's loop key, lower-cased -> its emotes, lowest id first

    private EmoteCatalog(IReadOnlyList<EmoteChoice> choices, IReadOnlyList<EmoteChoice> expressions, ushort? defaultId,
                         ushort? stopDefaultId, ushort? expressionDefaultId, bool loaded, Dictionary<int, ushort> loops, HashSet<int> looping,
                         Dictionary<string, IReadOnlyList<ushort>> danceKeys)
    {
        this.danceKeys = danceKeys;
        this.loops = loops;
        this.looping = looping;
        LoopInfoKnown = choices.Any(c => looping.Contains(c.Id));
        LoopingChoices = LoopInfoKnown ? choices.Where(c => looping.Contains(c.Id)).ToList() : choices;
        Choices = choices;
        ExpressionChoices = expressions;
        DefaultId = defaultId;
        StopDefaultId = stopDefaultId;
        ExpressionDefaultId = expressionDefaultId;
        Loaded = loaded;
        byId = choices.Concat(expressions).ToDictionary(c => (int)c.Id);
        expressionIds = expressions.Select(c => (int)c.Id).ToHashSet();
    }

    /// <summary>Named non-expression rows with a command and an id in 1..65535, by name then id (On Play and On Stop).</summary>
    public IReadOnlyList<EmoteChoice> Choices { get; }
    /// <summary>The Expressions category's rows, in the same order (Expression only).</summary>
    public IReadOnlyList<EmoteChoice> ExpressionChoices { get; }
    public ushort? DefaultId { get; }
    public ushort? StopDefaultId { get; }
    public ushort? ExpressionDefaultId { get; }
    public bool Loaded { get; }
    /// <summary>Some listed non-expression row has an EmoteMode: only then can <see cref="Loops"/> tell a looping emote from a
    /// one-shot one (docs/design/dance-vfx-swap.md).</summary>
    public bool LoopInfoKnown { get; }
    /// <summary><see cref="Choices"/> that loop (all of them while <see cref="LoopInfoKnown"/> is false).</summary>
    public IReadOnlyList<EmoteChoice> LoopingChoices { get; }

    public static EmoteCatalog Build(IEnumerable<EmoteRow> local, IEnumerable<(uint RowId, IReadOnlyList<string> Commands)> english)
    {
        var listed = local
            .Where(r => r.RowId is >= 1 and <= ushort.MaxValue && !string.IsNullOrWhiteSpace(r.Name) && !string.IsNullOrWhiteSpace(r.Command))
            .GroupBy(r => r.RowId).Select(g => g.First())
            .ToList();
        var loops = listed.Where(r => r.LoopTimelineId is >= 1 and <= ushort.MaxValue)
                          .ToDictionary(r => (int)r.RowId, r => (ushort)r.LoopTimelineId);
        var looping = listed.Where(r => r.ModeId != 0).Select(r => (int)r.RowId).ToHashSet();
        var rows = listed
            .Select(r => (Choice: new EmoteChoice((ushort)r.RowId, r.Name.Trim(), r.Command.Trim()), Expression: r.CategoryId == ExpressionsCategoryId))
            .OrderBy(r => r.Choice.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Choice.Id)
            .ToList();
        var choices = rows.Where(r => !r.Expression).Select(r => r.Choice).ToList();
        var expressions = rows.Where(r => r.Expression).Select(r => r.Choice).ToList();
        var danceKeys = listed.Where(r => r.HoldsLoop && r.LoopKey.Length > 0 && r.CategoryId != ExpressionsCategoryId)
                              .GroupBy(r => r.LoopKey.ToLowerInvariant())
                              .ToDictionary(g => g.Key, g => (IReadOnlyList<ushort>)g.Select(r => (ushort)r.RowId).OrderBy(id => id).ToList());
        var ids = choices.Select(c => (uint)c.Id).ToHashSet();
        var exprIds = expressions.Select(c => (uint)c.Id).ToHashSet();
        var en = english.ToList();
        return new EmoteCatalog(choices, expressions, FindDefault(ids, en, DefaultCommand), FindDefault(ids, en, DefaultStopCommand),
                                FindDefault(exprIds, en, DefaultExpressionCommand), true, loops, looping, danceKeys);
    }

    /// <summary>The dance emotes whose loop these game paths replace, lowest id first: chara/human/cNNNN/animation/aNNNN/bt_common/&lt;key&gt;.pap.</summary>
    public IReadOnlyList<ushort> DanceEmotes(IEnumerable<string> gamePaths) =>
        danceKeys.Count == 0 ? Array.Empty<ushort>()
            : gamePaths.Select(p => DancePap.Match(p)).Where(m => m.Success)
                       .SelectMany(m => danceKeys.GetValueOrDefault(m.Groups[1].Value.ToLowerInvariant()) ?? Array.Empty<ushort>())
                       .Distinct().OrderBy(id => id).ToList();

    private static readonly Regex DancePap = new(@"^chara/human/c\d{4}/animation/a\d{4}/bt_common/(.+)\.pap$",
                                                 RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // The lowest listed row whose English commands include this one.
    private static ushort? FindDefault(HashSet<uint> ids, List<(uint RowId, IReadOnlyList<string> Commands)> english, string command) =>
        english
            .Where(e => ids.Contains(e.RowId) && e.Commands.Any(c => string.Equals(c?.Trim(), command, StringComparison.OrdinalIgnoreCase)))
            .Select(e => (ushort?)e.RowId).OrderBy(id => id).FirstOrDefault();

    /// <summary>Any row, expression or not.</summary>
    public EmoteChoice? Find(int id) => byId.GetValueOrDefault(id);

    public bool IsExpression(int id) => expressionIds.Contains(id);

    /// <summary>The emote's loop ActionTimeline (Emote sheet ActionTimeline[0]); null when the row isn't listed or has none in 1..65535.</summary>
    public ushort? LoopTimeline(int id) => loops.TryGetValue(id, out var loop) ? loop : null;

    /// <summary>The row has an EmoteMode (it holds a pose or a loop, unlike a one-shot such as /bow). Meaningful only while
    /// <see cref="LoopInfoKnown"/>.</summary>
    public bool Loops(int id) => looping.Contains(id);

    /// <summary>The On Play emote: 0 means the default; an id not in this game version, or an expression, gives null.</summary>
    public EmoteChoice? Effective(int configuredId) => NotExpression(configuredId == 0 ? DefaultId : configuredId);

    /// <summary>The Stop emote: 0 means the default (/bow); an id not in this game version, or an expression, gives null.</summary>
    public EmoteChoice? EffectiveStop(int configuredId) => NotExpression(configuredId == 0 ? StopDefaultId : configuredId);

    /// <summary>The Expression: 0 means the default (/smile); an id not in this game version, or not an expression, gives null.</summary>
    public EmoteChoice? EffectiveExpression(int configuredId)
    {
        int? id = configuredId == 0 ? ExpressionDefaultId : configuredId;
        return id is { } i && IsExpression(i) ? Find(i) : null;
    }

    private EmoteChoice? NotExpression(int? id) => id is { } i && !IsExpression(i) ? Find(i) : null;
}
