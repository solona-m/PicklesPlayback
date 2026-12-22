namespace PicklesPlayback.Qa;

/// <summary>One stretch of listening to the game's own output, outside the game.</summary>
/// <param name="Sessions">The game's Windows audio sessions found (0: nothing to hear it by).</param>
internal sealed record Listening(IReadOnlyList<float> Peaks, int Sessions, bool MixerMuted, float MixerVolume);

internal interface IAudioMeter
{
    Task<Listening> ListenAsync(TimeSpan time);
}

internal enum Heard { No, Unclear, Yes }

/// <summary>What was seen around one song switch. Null: unknown.</summary>
internal sealed record SwitchFacts
{
    public bool BarMoves { get; init; }
    public Heard Heard { get; init; }
    /// <summary>The dance loop just before the switch (null: nothing was playing before, so it can't be judged).</summary>
    public bool? DancingBefore { get; init; }
    public bool? DancingAfter { get; init; }
    public bool? HasDrawObject { get; init; }
    /// <summary>A setting that explains silence by itself, or null.</summary>
    public string? Blocked { get; init; }
    public bool HooksReady { get; init; }
    public bool EmitterPlaying { get; init; }
    public bool ConditionHeld { get; init; } = true;
}

/// <summary>Levels and verdicts, pure (docs/qa-harness.md says what each one proves).</summary>
internal static class HearingRules
{
    /// <summary>Under this a level counts as silence whatever the floor was.</summary>
    public const float Silence = 0.003f;

    public static float Percentile(IReadOnlyList<float> values, double p)
    {
        if (values.Count == 0) return 0;
        var sorted = values.Order().ToList();
        return sorted[(int)Math.Clamp(Math.Ceiling(p * sorted.Count) - 1, 0, sorted.Count - 1)];
    }

    /// <summary>The level a song has to pass, from the level with no song on.</summary>
    public static float Threshold(IReadOnlyList<float> floor) => Math.Max(Silence, 2 * Percentile(floor, 0.9));

    public static Heard Judge(IReadOnlyList<float> peaks, float threshold)
    {
        if (peaks.Count == 0) return Heard.Unclear;
        if (Percentile(peaks, 0.5) > threshold) return Heard.Yes;
        return Percentile(peaks, 0.9) <= threshold ? Heard.No : Heard.Unclear;
    }

    public static string Verdict(SwitchFacts f)
    {
        if (!f.ConditionHeld) return "condition-not-met";
        if (!f.BarMoves) return "not-started";
        if (f.Heard == Heard.Yes) return "heard";
        // No dance before the switch means no song to lose; a dance the switch itself ended is a finding, not an excuse.
        if (f.HasDrawObject == false || (f.DancingBefore ?? f.DancingAfter) == false) return "not-dancing";
        if (f.Blocked != null) return "blocked";
        if (f.Heard == Heard.Unclear || f.DancingAfter == null) return "unclear";
        if (f.DancingAfter == false) return "silent-dance-lost";
        if (!f.HooksReady) return "silent-emitter-unknown";
        return f.EmitterPlaying ? "silent-emitter-active" : "silent-no-emitter";
    }

    public static bool IsSilent(string verdict) => verdict.StartsWith("silent-", StringComparison.Ordinal);

    /// <summary>The run in one line. Silence only counts when the same run also heard a song, with the same settings.</summary>
    /// <param name="rows">Each song start's camera view (null: left alone) and verdict.</param>
    /// <param name="views">The views the run was asked to cover: "not reproduced" needs a heard song in every one.</param>
    public static (bool Reproduced, string Summary) Conclude(IReadOnlyList<(string? View, string Verdict)> rows, IReadOnlyList<string?> views, string conditions)
    {
        int silent = rows.Count(r => IsSilent(r.Verdict)), heard = rows.Count(r => r.Verdict == "heard"), other = rows.Count - silent - heard;
        string rest = other == 0 ? "" : $"; {other} couldn't be judged, see their verdicts";
        if (heard == 0) return (false, $"inconclusive: no positive control (no song in this run was heard) under {conditions}{rest}");
        if (silent > 0)
        {
            var where = rows.Where(r => IsSilent(r.Verdict) && r.View != null).GroupBy(r => r.View).Select(g => $"{g.Count()} with the camera {g.Key}").ToList();
            return (true, $"reproduced: {silent} of {rows.Count} song starts were silent while the bar moved{(where.Count == 0 ? "" : " (" + string.Join(", ", where) + ")")}, under {conditions}{rest}");
        }
        var missing = views.Where(v => !rows.Any(r => r.View == v && r.Verdict == "heard")).ToList();
        if (missing.Count > 0) return (false, $"inconclusive: no song start could be judged with the camera {string.Join(" or ", missing)}, under {conditions}{rest}");
        return (false, $"not reproduced under {conditions} ({heard} of {rows.Count} song starts heard{rest})");
    }
}
