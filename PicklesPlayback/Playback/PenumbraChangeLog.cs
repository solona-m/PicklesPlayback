using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Playback;

/// <summary>
/// Every song change Cue-cumber makes to Penumbra, and what caused it, as Information (accepted) or Warning (refused,
/// not made) lines, so they reach dalamud.log at Dalamud's default level and so Save logs; the engine only calls in. The
/// writes are Cue-cumber temporary settings in the character's collection, never the saved settings. The two cleanup
/// lines (unload, and a previous collection after a collection change) are written by PenumbraIpc, which does the
/// cleanup. Never a collection ID or name, and every line has its paths stripped. Deliberately outside the localization
/// scan: this is diagnostic text.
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

    public void Silenced(ChangeCause cause, Song song, SwitchResult r)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes) Write(w, trigger);
        if (r.FailedAt == SwitchStage.NoOffOption)
            Warning($"{Prefix} change for \"{song.Key.OptionName}\" not made: the playlist has no Off option. Trigger: {trigger}.");
        else if (r.FailedAt == SwitchStage.Collection)
            Switched(cause, song, r with { Writes = [] }, new HashSet<(string, string)>());
        else if (r.Ok && r.Writes.Count == 0)
            Info($"{Prefix} change: none needed to silence \"{song.Key.OptionName}\", mod \"{song.Key.ModDirectory}\" is already off. Trigger: {trigger}.");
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

    /// <summary>Stop or the queue's end putting dances &amp; VFX back as they were before Play.</summary>
    public void Restored(ChangeCause cause, CueResult r)
    {
        string trigger = cause.Describe();
        foreach (var w in r.Writes) Write(w, trigger);
        foreach (var s in r.Skipped.Where(s => s.Kind == CueSkipKind.NotOurs))
            Info($"{Prefix} change: mod \"{s.Mod}\" left as is: its temporary setting isn't Cue-cumber's. Trigger: {trigger}.");
    }

    private static string Reason(CueSkip s) => s.Kind switch
    {
        CueSkipKind.ReadFailed => $"reading mod \"{s.Mod}\" settings failed ({Code(s.Code)})",
        CueSkipKind.ModOff => $"its mod is off (mod \"{s.Mod}\")",
        CueSkipKind.NotOurs => $"mod \"{s.Mod}\" has another plugin's temporary setting",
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
    public void Redraw(ChangeCause? cause, Song? song, bool ok, bool cue = false)
    {
        string what = song == null ? "silence" : cue ? $"dances & VFX for \"{song.Key.OptionName}\", the song restarts" : $"song start \"{song.Key.OptionName}\"";
        string line = $"{Prefix} redraw ({what}). Trigger: {cause?.Describe() ?? "?"}. Result: {(ok ? "OK" : "failed")}.";
        if (ok) Info(line);
        else Warning(line);
    }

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
        if (w.Kind == PenumbraWriteKind.RemoveTemporary)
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
            PenumbraWriteKind.SetOptions => $"mod \"{w.ModDirectory}\"{(w.Enabled is { } e ? e ? " turned on," : " turned off," : "")} groups "
                + string.Join("; ", (w.Groups ?? new Dictionary<string, IReadOnlyList<string>?>()).Select(g => $"\"{g.Key}\" -> {Value(g.Value)}"))
                + (w.Fallback ? " (fallback)" : w.Restore ? " (back as before Play)" : ""),
            _ => $"mod \"{w.ModDirectory}\" group \"{w.Group}\" -> \"{w.Option}\"",
        };
        string line = $"{Prefix} change: {what} in the character's collection (temporary). Trigger: {trigger}. Result: {(w.Result.Ok ? "OK" : "failed")} ({Code(w.Result.Code)}).";
        if (w.Result.Ok) Info(line);
        else Warning(line);
    }

    // A group's written value: its options, none (a Multi group with nothing on), or default (the key dropped).
    private static string Value(IReadOnlyList<string>? v) => v == null ? "default" : v.Count == 0 ? "none" : "\"" + string.Join(", ", v) + "\"";

    private void Info(string line) => log.Info(LogText.StripPaths(line));
    private void Warning(string line) => log.Warning(LogText.StripPaths(line));
}
