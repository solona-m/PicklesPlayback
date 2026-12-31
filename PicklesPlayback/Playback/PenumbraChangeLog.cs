using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>
/// Every song change Cue-cumber makes to Penumbra, and what caused it, as Information (accepted) or Warning (refused,
/// not made) lines, so they reach dalamud.log at Dalamud's default level and so Save logs; the engine only calls in. The
/// writes are Cue-cumber temporary settings in the character's collection, never the saved settings; Stop and the
/// queue running out log the removal of all of them. The two cleanup
/// lines (unload, and a previous collection after a collection change) are written by PenumbraIpc, which does the
/// cleanup. Never a collection ID or name, and every line has its paths stripped. Deliberately outside the localization
/// scan: this is diagnostic text. It also logs the silent song check's Warning (docs/design/song-swap.md).
/// </summary>
internal sealed class PenumbraChangeLog(ILogSink log)
{
    private const string Prefix = "[Pickles] Penumbra";

    /// <param name="noOffLogged">The chain's no-Off groups already logged: each is logged once per chain.</param>
    /// <param name="holdFailures">Past the chain's cap: accepted writes are still logged, the failure lines aren't.</param>
    public void Switched(ChangeCause cause, Song song, SwitchResult r, ISet<(string ModDirectory, string Group)> noOffLogged, bool holdFailures = false)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes)
            if (w.Result.Ok || !holdFailures) Write(w, trigger);
        foreach (var g in r.NoOffGroups)
            if (noOffLogged.Add(g))
                Info($"{Prefix} change for \"{song.Key.OptionName}\" not made: group \"{g.Group}\" in mod \"{g.ModDirectory}\" has no Off option, left as is. Trigger: {trigger}.");
        if (holdFailures) return;
        string? reason = r.FailedAt switch
        {
            SwitchStage.Collection => r.Collection switch
            {
                CollectionProblem.NoCharacter => "no character",
                CollectionProblem.NoCollection => "no collection",
                _ => "collection lookup failed",
            },
            SwitchStage.SettingsRead => $"reading mod \"{song.Key.ModDirectory}\" settings failed ({Code(r.FailedResult.Code)})",
            _ => null,
        };
        if (reason != null) Warning($"{Prefix} change for \"{song.Key.OptionName}\" not made: {reason}. Trigger: {trigger}.");
    }

    public void Silenced(ChangeCause cause, SwitchResult r)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes) Write(w, trigger);
    }

    /// <summary>A song's dances &amp; VFX writes, after its switch. <paramref name="noOffLogged"/>: as for songs, once per chain.</summary>
    public void Cued(ChangeCause cause, Song song, CueResult r, ISet<(string ModDirectory, string Group)> noOffLogged)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes) Write(w, trigger);
        foreach (var s in r.Skipped) Info($"{Prefix} cue change for \"{song.Key.OptionName}\" skipped: {Reason(s)}. Trigger: {trigger}.");
        foreach (var g in r.NoOffGroups)
            if (noOffLogged.Add(g))
                Info($"{Prefix} change for \"{song.Key.OptionName}\" not made: group \"{g.Group}\" in mod \"{g.ModDirectory}\" has no Off option, left as is. Trigger: {trigger}.");
    }

    /// <summary>A Stop that removes nothing (from Interrupted, or after a refused silence) putting dances &amp; VFX back as they were before Play, mod by mod.</summary>
    public void Restored(ChangeCause cause, CueResult r)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes) Write(w, trigger);
        foreach (var s in r.Skipped.Where(s => s.Kind == CueSkipKind.NotOurs))
            Info($"{Prefix} change: mod \"{s.Mod}\" left as is: its temporary setting isn't Cue-cumber's. Trigger: {trigger}.");
    }

    private static string NoEffects(CueSkip s, string why) => $"the DJ mod's stage and effects may not show on the dance in mod \"{s.Mod}\": {why}";

    private static string NotMoved(MoveOutcome? why) => why switch
    {
        null => "its moved copy isn't ready yet",
        MoveOutcome.Low => "it is danced low, or made in Lalafell size",
        MoveOutcome.LimitReached => "this session's limit for moved copies is reached",
        MoveOutcome.NotWritten => "its moved copy couldn't be written",
        _ => "this app can't move it",
    };

    private static string Reason(CueSkip s) => s.Kind switch
    {
        CueSkipKind.ReadFailed => $"reading mod \"{s.Mod}\" settings failed ({Code(s.Code)})",
        CueSkipKind.ModOff => $"its mod is off (mod \"{s.Mod}\")",
        CueSkipKind.NotOurs => $"mod \"{s.Mod}\" has another plugin's temporary setting",
        CueSkipKind.MusicUnread => $"which music the dance in mod \"{s.Mod}\" plays isn't read yet, so it may play its own",
        CueSkipKind.MusicSong => $"the song's file can't be used, so the dance in mod \"{s.Mod}\" plays its own music",
        CueSkipKind.EffectsNotReady => NoEffects(s, "its copy with them isn't ready yet"),
        CueSkipKind.EffectsFailed => NoEffects(s, "a copy with them couldn't be made"),
        CueSkipKind.EffectsOtherDance => NoEffects(s, "another dance has its place"),
        CueSkipKind.NotMoved => $"the dance in mod \"{s.Mod}\" isn't moved to the venue's booth: {NotMoved(s.Move)}",
        CueSkipKind.KeepsOwnPlace => $"the dance in mod \"{s.Mod}\" keeps its own place although a venue's booth is on now; Stop and Play moves it",
        CueSkipKind.KeepsBoothPlace => $"the dance in mod \"{s.Mod}\" keeps its place at the booth although none is on now; Stop and Play moves it back",
        CueSkipKind.Companion when s.CompanionProblem == CompanionProblem.Conflict =>
            $"groups \"{s.Other}\" and \"{s.Group}\" in mod \"{s.Mod}\" need different choices in group \"{s.Companion?.Group}\"; \"{s.Group}\"'s (\"{s.Companion?.Option}\") is used",
        CueSkipKind.Companion =>
            $"group \"{s.Group}\" in mod \"{s.Mod}\" needs group \"{s.Companion?.Group}\" set to \"{s.Companion?.Option}\", which "
            + (s.CompanionProblem == CompanionProblem.LeftAlone ? "is set to Leave alone" : "is gone"),
        _ => $"group \"{s.Group}\" in mod \"{s.Mod}\": " + s.Problem switch
        {
            CueProblem.ModMissing => "its mod isn't a ticked dance & VFX mod, or isn't installed",
            CueProblem.GroupGone => "the group is gone",
            CueProblem.LeftAlone => "the group is set to Leave alone",
            CueProblem.OptionGone => "the option is gone",
            CueProblem.ModOff => "its mod is off",
            _ => "?",
        },
    };

    /// <param name="song">Null: the entry isn't in the library any more.</param>
    public void Skipped(ChangeCause cause, SongKey key, Song? song)
    {
        string why = song == null ? "not in the library"
            : song.Flags.HasFlag(SongFlag.DuplicateName) ? "duplicate song name"
            : "not loaded by Penumbra yet";
        Info($"{Prefix} change for \"{key.OptionName}\" skipped: {why}. Trigger: {cause.Describe()}.");
    }

    /// <param name="song">Null: the redraw completes a switch to silence.</param>
    /// <param name="cue">The redraw after Apply now (the song restarts).</param>
    /// <param name="seekTo">The redraw a progress-bar seek asked for: where the song carries on from.</param>
    public void Redraw(ChangeCause? cause, Song? song, bool ok, bool cue = false, TimeSpan? seekTo = null)
    {
        string what = song == null ? "silence"
            : seekTo is { } at ? $"jump in \"{song.Key.OptionName}\" to {Time(at)}{(cue ? ", with dances & VFX" : "")}"
            : cue ? $"dances & VFX for \"{song.Key.OptionName}\", the song restarts" : $"song start \"{song.Key.OptionName}\"";
        string line = $"{Prefix} redraw ({what}). Trigger: {cause?.Describe() ?? "?"}. Result: {(ok ? "OK" : "failed")}.";
        if (ok) Info(line);
        else Warning(line);
    }

    /// <summary>The song swap began in place of a redraw: it waits for Penumbra, then the song restarts (docs/design/song-swap.md).</summary>
    public void SwapHeld(ChangeCause? cause, Song song, TimeSpan? seekTo)
    {
        Info($"{Prefix} song swap (no redraw) for {SwapWhat(song, seekTo)}: waiting for Penumbra, then the song restarts. Trigger: {cause?.Describe() ?? "?"}.");
    }

    public void SwapStarted(Song song, TimeSpan? seekTo)
    {
        Info($"{Prefix} song swap (no redraw) for {SwapWhat(song, seekTo)}: started.");
    }

    public void SwapFellBack(Song song, SwapFailure why)
    {
        string reason = why switch
        {
            SwapFailure.EmitterGone => "the dance's sound was gone",
            SwapFailure.WrongFile => "Penumbra didn't resolve the new file in time",
            SwapFailure.NotStarted => "the song didn't start in time",
            SwapFailure.Unavailable => "the song swap stopped being available",
            _ => "?",
        };
        Info($"{Prefix} song swap for \"{song.Key.OptionName}\" fell back to a redraw: {reason}.");
    }

    /// <summary>Debug: why a switch redraws although the song swap is on (for in-game diagnosis).</summary>
    public void SwapNotTried(Song song, string why) =>
        log.Debug(LogText.StripPaths($"{Prefix} song swap not tried for \"{song.Key.OptionName}\": {why}; redrawing."));

    /// <summary>A dance emote ran in place of a redraw for a dance/VFX-only cue (docs/design/dance-vfx-swap.md).</summary>
    public void RanAgain(ChangeCause? cause, Song song, DanceRerun request, ushort emoteId)
    {
        string how = request.Mode == DanceRerunMode.ChosenEmote ? $"emote {emoteId} played, sent to the server" : "its loop restarted, this client only";
        Info($"{Prefix} a dance emote ran instead of a redraw for \"{song.Key.OptionName}\" ({how}). Trigger: {cause?.Describe() ?? "?"}.");
    }

    public void RerunFallback(Song song, string why) =>
        Info($"{Prefix} dances & VFX for \"{song.Key.OptionName}\" need a redraw: {why}.");

    public void SongRestartedWithDance(Song song) =>
        Info($"{Prefix} the song \"{song.Key.OptionName}\" restarted with the dance; timed from here.");

    public void ChosenEmoteNotRunning(ushort emoteId) =>
        Warning($"{Prefix} the dance emote {emoteId} isn't running any more: pick a looping dance emote your DJ mod replaces.");

    public void ChosenEmoteLostSong(Song song, ushort emoteId) =>
        Warning($"{Prefix} the song \"{song.Key.OptionName}\" stopped after emote {emoteId} played: pick a looping dance emote your DJ mod replaces, " +
                "with its song effect. The next switch, or Apply now with a changed cue, redraws you.");

    /// <summary>After a song start's redraw, the dance's song sound wasn't seen playing on this client
    /// (docs/design/song-swap.md, Silent song check). <paramref name="started"/>: a new emitter was recorded.</summary>
    public void SongSoundMissing(ChangeCause? cause, Song song, bool started, bool liveBefore, TimeSpan window)
    {
        int n = (int)window.TotalSeconds;
        string what = started
            ? $"the dance's song sound started but isn't playing on this client after {n} s"
            : $"the dance's song sound never started on this client within {n} s";
        Warning($"[Pickles] Song sound check: \"{song.Key.OptionName}\" after its redraw: {what} " +
                $"(before the redraw the dance's song sound was live: {(liveBefore ? "yes" : "no")}). Trigger: {cause?.Describe() ?? "?"}.");
    }

    private static string SwapWhat(Song song, TimeSpan? seekTo) =>
        seekTo is { } at ? $"jump in \"{song.Key.OptionName}\" to {Time(at)}" : $"\"{song.Key.OptionName}\"";

    /// <summary>A seek's temporary mod: added (Info), or refused (Warning, with what is left in Penumbra).</summary>
    public void Seeked(ChangeCause cause, Song song, TimeSpan at, SeekRedirect r)
    {
        string what = r.Outcome switch
        {
            SeekRedirectOutcome.Set => "",
            SeekRedirectOutcome.RemoveFailed => " (removing the earlier jump's failed: it stays)",
            SeekRedirectOutcome.AddFailedAfterRemove => " (the earlier jump's was removed)",
            _ => "",
        };
        string line = $"{Prefix} change: jump in \"{song.Key.OptionName}\" to {Time(at)}: Cue-cumber's seek temporary mod points the song at a cut copy, in the character's collection{what}. Trigger: {cause.Describe()}. Result: {(r.Outcome == SeekRedirectOutcome.Set ? "OK" : "failed")} ({Code(r.Result.Code)}).";
        if (r.Outcome == SeekRedirectOutcome.Set) Info(line);
        else Warning(line);
    }

    /// <summary>A seek stopped before any Penumbra write: the cut, or the collection lookup, failed.</summary>
    public void SeekNotMade(ChangeCause cause, Song song, TimeSpan at, string reason) =>
        Warning($"{Prefix} change for \"{song.Key.OptionName}\" not made: jump to {Time(at)}: {reason}. Trigger: {cause.Describe()}.");

    /// <summary>The seek temporary mod removed (song change, Stop, interruption, a restart from the start).</summary>
    public void SeekRemoved(ChangeCause cause, IpcResult r)
    {
        string line = $"{Prefix} change: remove Cue-cumber's seek temporary mod. Trigger: {cause.Describe()}. Result: {(r.Ok ? "OK" : "failed")} ({Code(r.Code)}).";
        if (r.Ok) Info(line);
        else Warning(line);
    }

    /// <summary>A seek command that didn't apply (not the playing song, length unknown): Debug only.</summary>
    public void SeekIgnored(string why) => log.Debug($"[Pickles] Seek ignored: {why}.");

    private static string Time(TimeSpan t) => $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public void Held(int count, ChangeCause? chain) =>
        Info($"{Prefix}: {count} more failed song attempts not logged. Trigger: {chain?.Describe() ?? "?"}.");

    public static string Code(int code) => code switch
    {
        0 => "0 success",
        1 => "1 nothing changed",
        IpcResult.CallFailed => "-1 call threw or no answer",
        2 => "2 collection missing",
        3 => "3 mod missing",
        4 => "4 group missing",
        5 => "5 option missing",
        17 => "17 Penumbra shutting down",
        19 => "19 locked by another plugin",
        20 => "20 temporary settings impossible",
        _ => "code " + code,
    };

    private void Write(PenumbraWrite w, string trigger)
    {
        if (w.Kind == PenumbraWriteKind.RemoveOwnTemporary)
        {
            if (w.Removal == TempRemoval.NotOurs) return;   // logged by Restored as "left as is"
            string found = w.Removal == TempRemoval.NoneThere ? " (none was there)" : "";
            string rline = $"{Prefix} change: remove Cue-cumber's temporary setting on mod \"{w.ModDirectory}\" (dances and VFX back as before Play){found}. Trigger: {trigger}. Result: {(w.Result.Ok ? "OK" : "failed")} ({Code(w.Result.Code)}).";
            if (w.Result.Ok) Info(rline);
            else Warning(rline);
            return;
        }
        string what = w.Kind switch
        {
            PenumbraWriteKind.EnableMod => $"enable mod \"{w.ModDirectory}\"",
            PenumbraWriteKind.RemoveTemporary => "remove Cue-cumber's temporary settings",
            PenumbraWriteKind.SetOptions => $"mod \"{w.ModDirectory}\"{(w.Enabled is { } e ? e ? " turned on," : " turned off," : "")} groups "
                + string.Join("; ", (w.Groups ?? new Dictionary<string, IReadOnlyList<string>?>()).Select(g => $"\"{g.Key}\" -> {Value(g.Value)}"))
                + (w.Fallback ? " (fallback)" : w.Restore ? " (back as before Play)" : ""),
            PenumbraWriteKind.SetDanceRedirect => "Cue-cumber's dance temporary mod, so the cued dance's own files win" + (w.PlaysSong ? " and its music is the song" : "") + (w.ShowsEffects ? ", and it shows the DJ mod's effects" : "") + (w.MovesDance ? ", and it stands at the venue's booth" : "") + ",",
            PenumbraWriteKind.RemoveDanceRedirect => "remove Cue-cumber's dance temporary mod",
            _ => $"mod \"{w.ModDirectory}\" group \"{w.Group}\" -> \"{w.Option}\"",
        };
        string where = w.Kind is PenumbraWriteKind.RemoveTemporary or PenumbraWriteKind.RemoveDanceRedirect ? "" : " (temporary)";
        string line = $"{Prefix} change: {what} in the character's collection{where}. Trigger: {trigger}. Result: {(w.Result.Ok ? "OK" : "failed")} ({Code(w.Result.Code)}).";
        if (w.Result.Ok) Info(line);
        else Warning(line);
    }

    // A group's written value: its options, none (a Multi group with nothing on), or default (the key dropped).
    private static string Value(IReadOnlyList<string>? v) => v == null ? "default" : v.Count == 0 ? "none" : "\"" + string.Join(", ", v) + "\"";

    private void Info(string line) => log.Info(LogText.StripPaths(line));
    private void Warning(string line) => log.Warning(LogText.StripPaths(line));
}
