using System.Collections.Generic;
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

    /// <param name="song">Null: the entry isn't in the library any more.</param>
    public void Skipped(ChangeCause cause, SongKey key, Song? song)
    {
        string why = song == null ? "not in the library"
            : song.Flags.HasFlag(SongFlag.DuplicateName) ? "duplicate song name"
            : "not loaded by Penumbra yet";
        Info($"{Prefix} change for \"{key.OptionName}\" skipped: {why}. Trigger: {cause.Describe()}.");
    }

    /// <param name="song">Null: the redraw completes a switch to silence.</param>
    public void Redraw(ChangeCause? cause, Song? song, bool ok)
    {
        string what = song == null ? "silence" : $"song start \"{song.Key.OptionName}\"";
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
        string what = w.Kind == PenumbraWriteKind.EnableMod
            ? $"enable mod \"{w.ModDirectory}\""
            : $"mod \"{w.ModDirectory}\" group \"{w.Group}\" -> \"{w.Option}\"";
        string line = $"{Prefix} change: {what} in the character's collection (temporary). Trigger: {trigger}. Result: {(w.Result.Ok ? "OK" : "failed")} ({Code(w.Result.Code)}).";
        if (w.Result.Ok) Info(line);
        else Warning(line);
    }

    private void Info(string line) => log.Info(LogText.StripPaths(line));
    private void Warning(string line) => log.Warning(LogText.StripPaths(line));
}
