using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PicklesPlayback.Emotes;
using PicklesPlayback.Interop;
using PicklesPlayback.Library;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Playback;

/// <summary>What the song start check reads from the game. Reads only; framework thread.</summary>
internal interface ISongStartProbe
{
    /// <summary>Once per start.</summary>
    SongStartScene Scene();
    SongStartSample Read();
}

/// <summary>null: the game doesn't say.</summary>
internal sealed record SongStartScene(bool? InView, float? CameraDistance, bool? FirstPerson, int? PlayersNearby);

/// <param name="Staged">In group pose or a cutscene: the character in the picture may be a copy.</param>
/// <param name="Sounds">The sounds on the player's character, or null when they can't be read.</param>
internal sealed record SongStartSample(SongStartDance? Dance, SongStartAudio Audio, bool Staged, IReadOnlyList<LocalSound>? Sounds);

/// <param name="Body">The drawn character (0: none now). Only compared, never followed.</param>
/// <param name="Timeline">The game holds a timeline for the base animation; <paramref name="BaseTimeline"/> is only its id, set even when that failed.</param>
internal sealed record SongStartDance(string Mode, bool Looping, ushort Emote, ushort BaseTimeline, nint Body, bool Visible, bool? Timeline = null);

/// <param name="OwnCharacter">The volume of the player's own character's sounds.</param>
/// <param name="PlaysInBackground">The game's sound and music settings let the song play while the game isn't in front.</param>
internal sealed record SongStartAudio(bool? Muted, uint? Music, uint? Master, uint? OwnCharacter, bool? InFront, bool? PlaysInBackground, bool Headphone);

/// <summary>What the engine knows about a start.</summary>
/// <param name="Delay">How long this switch waited: only autoplay does.</param>
internal sealed record SongSwitchFacts(TimeSpan Delay, TimeSpan Writes, bool CueWritten, bool DanceChanged, bool FromStop);

/// <summary>
/// One log line for every song start, saying whether the song's sound plays on this client, with what is needed to find out why
/// not; and a chat line for the DJ when it doesn't (docs/design/song-start-log.md). While a known dance stays silent and nothing
/// explains it, it restarts the dance's loop on this client, twice at most. Otherwise it only reads: no hook, and nothing in
/// Penumbra changes. The engine starts, ticks and ends it; nothing it does can stop playback.
/// </summary>
/// <param name="resolve">The file Penumbra gives this character for a game path.</param>
/// <param name="danceMod">The mod whose cued dance is on now; null: the DJ's own setup.</param>
/// <param name="emote">What became of the last On Play emote or loop restart.</param>
/// <param name="tellDj">Shows the chat line, to the DJ only.</param>
/// <param name="restartLoop">Restarts this emote's loop on this client; null when it did, else why not.</param>
/// <param name="expressionPending">The expression of this start is still to run.</param>
internal sealed class SongStartCheck(ISongStartProbe probe, IClock clock, ILogSink log, Func<string, string?> resolve, Func<string?> danceMod,
                                     Func<EmoteRun> emote, Func<ushort, ushort?> loopTimeline, Action tellDj,
                                     Func<ushort, string?> restartLoop, Func<bool> expressionPending)
{
    public static readonly TimeSpan Deadline = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(0.1), Steady = TimeSpan.FromSeconds(1), Danced = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Freeze = TimeSpan.FromSeconds(1);
    /// <summary>Silence before a loop restart: twice what the slowest normal start took (1.2 s after the body was back).</summary>
    public static readonly TimeSpan SilentWait = TimeSpan.FromSeconds(2.5);
    private const int MaxSpans = 3, MaxTries = 2;

    private readonly RepeatLimiter chat = new(LogCapture.Window, () => clock.Now);
    private readonly HashSet<(ushort Emote, string Mod)> proven = [];   // dances that have played a song this session
    private HashSet<string> earlier = [];
    private string? drawnMod;   // whose dance the last song start's redraw showed; null: the DJ's own setup
    private Run? run;
    private bool broken;

    /// <summary>The game just before the redraw.</summary>
    internal sealed record Look(SongStartScene Scene, SongStartSample Sample);

    private sealed class Span { public TimeSpan From; public TimeSpan? To; public (int, nint) Key; }

    /// <summary>A loop restart asked for; <see cref="After"/> comes from the next read.</summary>
    private sealed class Try { public TimeSpan At; public string? Refusal; public bool Visible, Checked; public bool? Before, After; }

    private sealed class Run
    {
        public required Look Before;
        public required Song Song;
        public required ChangeCause? Cause;
        public required SongSwitchFacts Facts;
        public required TimeSpan StartedAt;
        public required string Path;
        public required string? Resolved;
        public required HashSet<string> Files;      // the song's files as Penumbra gives them
        public required HashSet<(int, nint)> Old;   // sounds from before the redraw, until they are gone
        public required HashSet<string> Earlier;    // the files of the song before
        public bool OldSong;
        public SongStartSample? Now;
        public TimeSpan NextRead, LastRead, Frozen;   // Frozen: time the game hung, which the deadline doesn't count
        public ushort Emote;
        public TimeSpan? Redraw, DancingSince, DanceEnded;
        public bool BodyGone, Muted, Background, Staged, Again;
        public readonly List<Span> Seen = [];
        public TimeSpan? VisibleAt, HeardAt;         // the body after the redraw; the song's first sound
        public TimeSpan? SilentSince;                // the dance's loop runs, and nothing explains that no song sounds
        public string? Held;                         // why the last read didn't count as such
        public readonly List<Try> Tries = [];
    }

    /// <summary>What a sound on the character is to the song.</summary>
    private enum Kind { Other, Song, OtherSong }

    // ------------------------------------------------------------------ the engine's calls

    /// <summary>This emote, with the dance that is on now, has played a song this session.</summary>
    public bool Proven(ushort emote) => proven.Contains((emote, danceMod() ?? ""));

    /// <summary>Just before a song start's redraw; null when the check is off.</summary>
    public Look? BeforeRedraw()
    {
        if (broken) return null;
        try { return new Look(probe.Scene(), probe.Read()); }
        catch (Exception e) { Fail(e); return null; }
    }

    /// <summary>The redraw was accepted: the song starts now.</summary>
    public void Begin(Look before, Song song, ChangeCause? cause, SongSwitchFacts facts)
    {
        if (broken) return;
        try
        {
            string path = song.GamePaths.FirstOrDefault(p => p.Equals("sound/bpmloop.scd", StringComparison.OrdinalIgnoreCase)) ?? song.GamePaths.FirstOrDefault() ?? "?";
            var files = song.GamePaths.Select(p => (Path: p, File: resolve(p) is { Length: > 0 } f ? Clean(f) : null)).ToList();
            var old = before.Sample.Sounds ?? [];
            run = new Run
            {
                Before = before, Song = song, Cause = cause, Facts = facts, StartedAt = clock.Now, Path = path,
                Resolved = files.FirstOrDefault(f => f.Path == path).File,
                Files = files.Where(f => f.File != null && Rooted(f.File)).Select(f => f.File!).ToHashSet(StringComparer.OrdinalIgnoreCase),
                Old = old.Select(s => (s.Slot, s.Resource)).ToHashSet(), Earlier = earlier,
            };
            run.OldSong = old.Any(s => s.SoundId != 0 && IsSong(run, s));
            // The same dance played a song until this redraw: known, also when its first start this session is a silent one.
            // A switch replaced before its redraw can have changed the dance already, so its mod has to be the drawn one too.
            string? mod = danceMod();
            if (!facts.DanceChanged && mod == drawnMod && before.Sample.Dance is { Looping: true } dance && old.Any(s => s.SoundId != 0 && IsSong(run, s) && !IsIntro(s)))
                proven.Add((dance.Emote, mod ?? ""));
            drawnMod = mod;
            earlier = run.Files;
        }
        catch (Exception e) { Fail(e); }
    }

    /// <param name="playing">The song playing now; null when none is.</param>
    public void Tick(Song? playing)
    {
        if (run is not { } r) return;
        try
        {
            if (!ReferenceEquals(playing, r.Song)) End(null);
            else if (clock.Now >= r.NextRead) Read(r);
        }
        catch (Exception e) { Fail(e); }
    }

    /// <summary>Something else happened before the verdict: the start still gets its line. Nothing when it had one.</summary>
    public void End(string? why)
    {
        if (run is not { } r) return;
        run = null;
        try
        {
            string seen = r.Seen.Count == 0 ? "no song sound yet" : $"song sound seen {Spans(r)}";
            log.Info(Line(r, $"check ended after {Seconds(clock.Now - r.StartedAt)} s{(why == null ? "" : $" ({why})")}, {seen}."));
        }
        catch (Exception e) { Fail(e); }
    }

    private void Fail(Exception e)
    {
        run = null;
        broken = true;
        log.Info($"[Pickles] Song start: the check is off until the plugin reloads ({e.GetType().Name}).");
    }

    // ------------------------------------------------------------------ reading

    private void Read(Run r)
    {
        var now = r.Now = probe.Read();
        var at = clock.Now - r.StartedAt;
        if (r.Tries.LastOrDefault() is { Checked: false } last) (last.Checked, last.After) = (true, now.Dance?.Timeline);
        if (at - r.LastRead is var gap && gap > Freeze)
        {
            if (r.Frozen < Deadline) r.Frozen += gap;
            r.DancingSince += gap;   // nor does it count as dancing
            r.SilentSince += gap;
        }
        r.LastRead = at;

        nint body = now.Dance?.Body ?? 0, before = r.Before.Sample.Dance?.Body ?? 0;
        if (body == 0) r.BodyGone = true;
        else if (r.Redraw == null && (r.BodyGone || (before != 0 && body != before))) r.Redraw = at;
        if (r.Redraw != null && body != 0 && now.Dance!.Visible) r.VisibleAt ??= at;
        // Every frame until the redraw and the new body are seen: the character is away for a frame or two, and often comes back at the same address.
        r.NextRead = r.VisibleAt == null && at < Steady ? clock.Now : clock.Now + Every;

        r.Muted |= IsMuted(now.Audio);
        r.Background |= IsBackground(now.Audio);
        r.Staged |= now.Staged;

        bool looping = now.Dance?.Looping == true;
        // Another emote starts its own dance: its sound needs its own time to load.
        if (looping && now.Dance is { } dance && dance.Emote != r.Emote) { r.Emote = dance.Emote; r.DancingSince = null; r.SilentSince = null; }
        if (looping) { r.DanceEnded = null; if (body != 0) r.DancingSince ??= at; else r.DancingSince = null; }
        else
        {
            if (r.DancingSince != null || (r.DanceEnded == null && r.Before.Sample.Dance?.Looping == true && now.Dance != null)) r.DanceEnded ??= at;
            r.DancingSince = null;
        }

        List<LocalSound> fresh = [];
        if (now.Sounds != null)
        {
            r.Old.IntersectWith(now.Sounds.Select(s => (s.Slot, s.Resource)));
            fresh = now.Sounds.Where(s => !r.Old.Contains((s.Slot, s.Resource))).ToList();
            var playing = fresh.Where(s => s.SoundId != 0 && KindOf(r, s) == Kind.Song).Select(s => ((int, nint)?)(s.Slot, s.Resource)).FirstOrDefault();
            var open = r.Seen.LastOrDefault(s => s.To == null);
            if (open != null && open.Key != playing) { open.To = at; open = null; }
            if (open == null && playing is { } key)
            {
                r.HeardAt ??= at;
                r.Seen.Add(new Span { From = at, Key = key });
                if (r.Seen.Count > MaxSpans) r.Seen.RemoveAt(0);
            }
        }

        bool plays = r.Seen.LastOrDefault() is { To: null };
        if (plays && at - r.Seen[^1].From >= Steady && !EmotePending(r, at)) { Heard(r); return; }
        if (at < Deadline + r.Frozen) { RestartIfSilent(r, now, fresh, at); return; }
        if (plays) { Heard(r); return; }
        Verdict(r, now, fresh, at);
    }

    /// <summary>Still to run, or ran less than a second ago: it may yet end the song's sound.</summary>
    private bool EmotePending(Run r, TimeSpan at)
    {
        if (!r.Facts.DanceChanged && !r.Facts.FromStop) return false;
        var e = emote();
        if (e.For < r.StartedAt) return at < Steady;   // the controller hands it over in the start's own frame
        return e.Pending || (e.RanAt is { } ran && clock.Now - ran < Steady);
    }

    // ------------------------------------------------------------------ the loop restart

    /// <summary>The redraw can leave the dance running without the effect that plays the song; its loop, started again, starts that too.</summary>
    private void RestartIfSilent(Run r, SongStartSample now, List<LocalSound> fresh, TimeSpan at)
    {
        if (r.HeardAt != null || r.Tries.Count >= MaxTries) return;
        if (now.Sounds == null || now.Sounds.Any(s => s.File == null)) { r.Held = "the game's sounds couldn't be read"; return; }   // the wait goes on
        var e = emote();
        r.Held = Explained(r, now, fresh, latched: false)
            ?? (now.Sounds.Any(s => IsSong(r, s) && !(s.SoundId == 0 && IsIntro(s))) ? "a song's sound is there but not playing"
                : now.Dance is not { } d || loopTimeline(d.Emote) != d.BaseTimeline ? "the dance isn't in its loop"
                : !proven.Contains((d.Emote, danceMod() ?? "")) ? "this dance hasn't played a song yet this session"
                : e.Pending ? "an emote was still to run" : null);
        if (r.Held != null) { r.SilentSince = null; return; }
        r.SilentSince ??= at;
        if (e.RanAt - r.StartedAt >= r.SilentSince) r.SilentSince = at;   // also in the frame the wait began: emotes run after this check
        if (at - r.SilentSince < SilentWait) { r.Held = "the wait for it wasn't over"; return; }
        if (expressionPending()) { r.Held = "the expression was still to run"; return; }
        if (at > Deadline + r.Frozen - SilentWait) { r.Held = "too little time was left"; return; }
        var t = new Try { At = at, Visible = now.Dance!.Visible, Before = now.Dance.Timeline };
        r.Tries.Add(t);
        r.SilentSince = at;
        t.Refusal = restartLoop(now.Dance.Emote);
    }

    // ------------------------------------------------------------------ the verdict

    /// <summary>What explains that no song sounds, or null.</summary>
    /// <param name="latched">Also what was so only for a moment since the redraw.</param>
    private static string? Explained(Run r, SongStartSample now, List<LocalSound> fresh, bool latched)
    {
        var (staged, muted, background) = latched ? (r.Staged, r.Muted, r.Background) : (now.Staged, IsMuted(now.Audio), IsBackground(now.Audio));
        var songs = fresh.Where(s => KindOf(r, s) != Kind.Other).ToList();
        return now.Sounds == null || fresh.Any(s => s.File == null) ? "the game's sounds couldn't be read"
            : staged ? "group pose or a cutscene"
            : muted ? "the game's music, master or own character volume was off"
            : background ? "the game was in the background with its sound off"
            : songs.Any(s => s.Loading) ? "the sound is still loading"
            : songs.FirstOrDefault(s => s.SoundId != 0 && KindOf(r, s) == Kind.OtherSong).File is { } other ? $"another song file plays ({Leaf(other)})"
            : now.Sounds.Any(s => s.SoundId != 0 && r.Old.Contains((s.Slot, s.Resource)) && IsSong(r, s)) ? "the sound from before the redraw is still there"
            : now.Dance?.Looping != true || now.Dance.Body == 0 ? "not dancing"
            : null;
    }

    private static bool IsMuted(SongStartAudio a) => a.Muted == true || a.Music == 0 || a.Master == 0 || a.OwnCharacter == 0;
    private static bool IsBackground(SongStartAudio a) => a is { InFront: false, PlaysInBackground: false };

    private void Heard(Run r)
    {
        run = null;
        if (r.Now?.Dance is { Looping: true } d) proven.Add((d.Emote, danceMod() ?? ""));
        log.Info(Line(r, $"the song's sound plays ({Spans(r)})."));
    }

    private void Verdict(Run r, SongStartSample now, List<LocalSound> fresh, TimeSpan at)
    {
        var song = fresh.Where(s => KindOf(r, s) == Kind.Song).ToList();
        var others = fresh.Where(s => KindOf(r, s) == Kind.OtherSong).ToList();
        // The intro's own sound isn't the loop's, so it never shows that the dance asks for another song file.
        var wrong = others.Where(s => s.SoundId == 0 && !s.Loading && !Rooted(Clean(s.File!)) && !IsIntro(s)).ToList();
        string? skip = Explained(r, now, fresh, latched: true)
            ?? (r.DancingSince is not { } since || at - since < Danced ? "the dance only just began"
                : wrong.Count == 0 && !proven.Contains((now.Dance!.Emote, danceMod() ?? "")) ? "this dance hasn't played a song yet this session"
                : null);
        if (skip is null or "the game's sounds couldn't be read" && !r.Again)
        {
            r.Again = true;   // a name that can't be read for a moment looks like no sound: one more look decides
            r.NextRead = clock.Now;
            return;
        }
        run = null;
        string seen = r.Seen.Count == 0 ? "never" : Spans(r);
        if (skip != null)
        {
            string state = now.Sounds == null ? "unreadable" : song.Count == 0 ? "none" : song.Any(s => s.Loading) ? "loading" : "there but not playing";
            log.Info(Line(r, $"not judged: {skip}. Song sound: {state} (seen: {seen})."));
            return;
        }
        string what = $"NO SONG SOUND on this client {Seconds(Deadline + r.Frozen)} s after the redraw (seen: {seen}).";
        if (song.Count > 0) what += " The song's sound is there but not playing.";
        if (wrong.Count > 0) what += $" The dance asks for {string.Join(", ", wrong.Select(s => Clean(s.File!)).Distinct())}, but the song is {string.Join(", ", r.Song.GamePaths)}.";
        if (r.Tries.Count == 0 && r.HeardAt == null && r.Held != null) what += $" Its loop wasn't restarted: {r.Held}.";
        log.Warning(Line(r, what) + " Chat line: " + Tell() + ".");
    }

    private string Tell()
    {
        if (!chat.Allow(out _)) return "not shown (one an hour)";
        try { tellDj(); return "shown"; }
        catch (Exception e) { return $"failed ({e.GetType().Name})"; }
    }

    // ------------------------------------------------------------------ which sound is it

    private static Kind KindOf(Run r, LocalSound s)
    {
        if (s.File == null) return Kind.Other;
        string file = Clean(s.File);
        if (!Rooted(file))
            return r.Song.GamePaths.Contains(file, StringComparer.OrdinalIgnoreCase) ? Kind.Song : IsBpm(file) ? Kind.OtherSong : Kind.Other;
        if (r.Files.Contains(file) || r.Song.SongFiles?.Values.Any(f => file.EndsWith("/" + Clean(f).TrimStart('/'), StringComparison.OrdinalIgnoreCase)) == true) return Kind.Song;
        return IsBpm(file) || file.Contains("/" + r.Song.Key.ModDirectory + "/", StringComparison.OrdinalIgnoreCase) ? Kind.OtherSong : Kind.Other;
    }

    private static bool IsSong(Run r, LocalSound s) => KindOf(r, s) != Kind.Other || (s.File is { } f && r.Earlier.Contains(Clean(f)));

    // Penumbra can put "|…|" in front of a file it replaced.
    private static string Clean(string file)
    {
        if (file.StartsWith('|') && file.IndexOf('|', 1) is var end and > 0) file = file[(end + 1)..];
        return file.Replace('\\', '/');
    }

    private static bool Rooted(string file) => file.StartsWith('/') || (file.Length > 1 && file[1] == ':');
    private static string Leaf(string file) { file = Clean(file); return file[(file.LastIndexOf('/') + 1)..]; }
    private static bool IsIntro(LocalSound s) => s.File is { } f && Leaf(f).Equals("bpmstart.scd", StringComparison.OrdinalIgnoreCase);
    private static bool IsBpm(string file) => Leaf(file).StartsWith("bpm", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------------ the line

    private string Line(Run r, string what)
    {
        var f = r.Facts;
        var now = r.Now ?? r.Before.Sample;
        var (was, scene, audio) = (r.Before.Sample.Dance, r.Before.Scene, now.Audio);
        string cue = f.DanceChanged ? "dance changed" : f.CueWritten ? "dances & VFX written, same dance" : "no cue change";
        string dance = now.Dance is not { } d ? "?" : $"{Doing(was)} before, {Doing(d)} now, base animation {d.BaseTimeline} (the emote's loop: "
            + $"{(loopTimeline(d.Emote) is { } loop ? YesNo(loop == d.BaseTimeline) : "?")}, timeline: {YesNo(d.Timeline)}), {(d.Body == 0 ? "no body" : d.Visible ? "body visible" : "body hidden")}"
            + (r.DanceEnded is { } ended ? $", dance ended at +{Seconds(ended)} s" : "");
        string file = r.Resolved == null ? $"? for {r.Path}"
            : !Rooted(r.Resolved) ? $"none from a mod for {r.Path}"
            : $"\"{Leaf(r.Resolved)}\" for {r.Path} (the song's own: {(r.Song.SongFiles?.GetValueOrDefault(r.Path) is { } own ? YesNo(r.Resolved.EndsWith("/" + Clean(own).TrimStart('/'), StringComparison.OrdinalIgnoreCase)) : "?")})";
        string view = scene.InView is { } inView ? inView ? "in view" : "not in view" : "?";
        string line = $"[Pickles] Song start: \"{r.Song.Key.OptionName}\": {what} "
            + $"Switch: {r.Cause?.Describe() ?? "?"}, delay {Seconds(f.Delay)} s, {cue}, Penumbra writes {f.Writes.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture)} ms{(r.OldSong ? ", old song still sounding" : "")}. "
            + $"Redraw {(r.Redraw is { } took ? Hundredths(took) : "?")} s{(r.VisibleAt is { } shown ? $", body visible at {Hundredths(shown)} s" : r.Redraw != null ? ", body not seen visible" : "")}; {EmoteText(r)}{TriesText(r)}. "
            + $"Dance: {dance}. File: {file}. "
            + $"View: {view}, camera {(scene.CameraDistance is { } c ? c.ToString("0.0", CultureInfo.InvariantCulture) : "?")}{(scene.FirstPerson == true ? " (first person)" : "")}, "
            + $"{scene.PlayersNearby?.ToString(CultureInfo.InvariantCulture) ?? "?"} players nearby. "
            + $"Music: {(audio.Muted is { } muted ? muted ? "muted" : "on" : "?")} {Number(audio.Music)}, master {Number(audio.Master)}, own character {Number(audio.OwnCharacter)}. "
            + $"Headphone mode: {YesNo(audio.Headphone)}. Game in front: {(audio.InFront is { } front ? YesNo(front) : "?")}.";
        return LogText.StripPaths(line);
    }

    private string EmoteText(Run r)
    {
        if (!r.Facts.DanceChanged && !r.Facts.FromStop) return "loop restart not needed (same dance)";
        var e = emote();
        return e.For < r.StartedAt || e.Pending ? $"{(r.Facts.FromStop ? "On Play emote" : "loop restart")} not yet" : e.Text;
    }

    private static string TriesText(Run r)
    {
        if (r.Tries.Count == 0) return "";
        var tries = r.Tries.Select(t => $"{(t.Refusal == null ? "loop restarted" : "loop restart refused")} at +{Seconds(t.At)} s "
            + $"(body {(t.Visible ? "visible" : "hidden")}, timeline {YesNo(t.Before)}, then {YesNo(t.After)}){(t.Refusal == null ? "" : ": " + t.Refusal)}");
        string end = r.HeardAt is not { } heard ? "still no song sound"
            : r.Tries.LastOrDefault(t => t.Refusal == null) is { } ran ? $"song sound {Seconds(heard - ran.At)} s later" : "song sound seen";
        return $"; silent, so {string.Join(", ", tries)}: {end}";
    }

    private static string Doing(SongStartDance? d) => d == null ? "?" : d.Looping ? $"emote {d.Emote} looping" : $"not dancing ({d.Mode})";
    private static string Spans(Run r) => string.Join(", ", r.Seen.Select(s => s.To is { } to ? $"{Seconds(s.From)}-{Seconds(to)} s" : $"{Seconds(s.From)} s on"));
    private static string Seconds(TimeSpan t) => t.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture);
    private static string Hundredths(TimeSpan t) => t.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture);
    private static string Number(uint? n) => n?.ToString(CultureInfo.InvariantCulture) ?? "?";
    private static string YesNo(bool? b) => b switch { true => "yes", false => "no", null => "?" };
}
