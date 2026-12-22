using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Qa;

/// <param name="Window">Part of a window's title or id; null: the main window.</param>
/// <param name="Tab">Part of a tab's label, or its number from 1.</param>
internal sealed record QaShotRequest(string Owner, string? Window = null, string? Tab = null, bool Tall = false);

/// <param name="DrawnNow">Drawn in this very frame, and past ImGui's hidden first frames.</param>
/// <param name="HasContent">The window or a visible child has something in its draw list.</param>
internal sealed record QaWindowState(Vector2 Pos, Vector2 FullSize, bool Collapsed, bool DrawnNow, bool InsideViewport, bool HasContent, bool MoreBelow);

internal sealed record QaTab(uint Id, string Label);

/// <param name="At">Its top left corner.</param>
/// <param name="Shared">It also lies inside another of our windows, so it may be that one's: ImGui doesn't say whose a tab bar is.</param>
internal sealed record QaTabBar(uint Id, uint Selected, IReadOnlyList<QaTab> Tabs, Vector2 At = default, bool Shared = false);

/// <summary>A drawn copy of a window.</summary>
internal interface IQaPicture : IDisposable
{
    int Width { get; }
    int Height { get; }
    /// <summary>Writes a PNG and lets go of the picture. Needs the game to keep drawing.</summary>
    Task SaveAsync(string path, CancellationToken token);
}

/// <summary>The game side: plain values in and out, everything looked up afresh on each call (ImGui moves its own memory).
/// Only called from the draw callbacks, or on the framework thread at unload.</summary>
internal interface IQaWindowSurface
{
    /// <summary>The plugin's windows, main window first, by their full ImGui names.</summary>
    IReadOnlyList<(string Name, bool IsOpen)> Windows();
    void SetOpen(string name, bool open);
    QaWindowState? Read(string name);
    void SetPlace(string name, Vector2 pos, Vector2 size);
    void SetCollapsed(string name, bool collapsed);
    (Vector2 Pos, Vector2 Size) WorkArea();
    /// <summary>Notes the tab bars other plugins have drawn this frame, before ours are.</summary>
    void BeforeWindows();
    /// <summary>The tab bars our windows drew this frame inside this one. Never another plugin's: their labels can be player names.</summary>
    IReadOnlyList<QaTabBar> TabBars(string name);
    void SelectTab(uint bar, uint tab);
    IQaPicture Draw(string name);
}

/// <summary>
/// Pictures of Cue-cumber's own windows. One job at a time, moved on frame by frame by the draw callbacks: show the window,
/// let it settle, copy it, put it back. Whatever ends the job, the same callback (or the next one, or the unload) undoes
/// what it changed. Nothing may escape the callbacks: Dalamud would replace the whole UI with an error window.
/// </summary>
internal sealed class QaScreenshot(IQaWindowSurface surface, string directory, Func<TimeSpan> clock, Func<DateTime> now, Func<bool> userPlaying, ILogSink log, TimeSpan? limit = null) : IDisposable
{
    private const int MaxFramesToAppear = 60, MaxFramesForTabs = 20, SettleFrames = 3, UndoTries = 10;
    private static readonly Vector2 Nudge = new(4, 0);
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(0.5), KeepFor = TimeSpan.FromDays(7);
    private static readonly Regex OwnFile = new(@"^[A-Za-z0-9_-]+-\d{8}-\d{6}-\d{3}\.png(\.tmp.*)?$", RegexOptions.CultureInvariant);

    private readonly TimeSpan limit = limit ?? TimeSpan.FromSeconds(10);
    private readonly CancellationTokenSource stop = new();
    private volatile Job? waiting;
    private Job? current;
    private IEnumerator<bool>? steps;
    private Undo? undo;
    private long lastDraw;   // when a frame last came by for this job (0: none yet)

    public string Folder { get; } = Path.Combine(directory, "screenshots");

    private sealed record Shot(IQaPicture Picture, string Name, string? Tab, IReadOnlyList<string> Tabs, bool MoreBelow);

    // Done is set by whoever is first: the callback with a picture, or the caller giving up. After that the job only undoes.
    private sealed class Job(QaShotRequest request)
    {
        public QaShotRequest Request { get; } = request;
        public TaskCompletionSource<Shot> Done { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Undo(string name)
    {
        public string Name { get; } = name;
        public bool Close, Collapse;
        public (Vector2 Pos, Vector2 Size)? Place;
        public (uint Bar, uint Tab)? Tab;
        public int Tries;
    }

    // ------------------------------------------------------------------ the caller's side (thread pool)

    public async Task<JsonNode?> CaptureAsync(QaShotRequest request, CancellationToken token)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        end.CancelAfter(limit);
        var job = new Job(request);
        Interlocked.Exchange(ref lastDraw, 0);
        waiting = job;
        using (end.Token.Register(() => job.Done.TrySetException(stop.IsCancellationRequested || token.IsCancellationRequested
                   ? new QaException(QaError.Failed, "the plugin is unloading")
                   : new QaException(QaError.NotReady, Environment.TickCount64 - Interlocked.Read(ref lastDraw) < 500 ? "the window didn't settle in time"
                       : "the game isn't drawing plugin windows (minimized, UI hidden, group pose or a cutscene?)"))))
        {
            var shot = await job.Done.Task.ConfigureAwait(false);
            string path = Path.Combine(Folder, FileName(request.Owner, IdOf(shot.Name), now()));
            var (width, height) = (shot.Picture.Width, shot.Picture.Height);
            await SaveAsync(shot.Picture, path, token).ConfigureAwait(false);
            Prune();
            return new JsonObject
            {
                ["path"] = path, ["window"] = IdOf(shot.Name), ["title"] = TitleOf(shot.Name), ["width"] = width, ["height"] = height, ["tab"] = shot.Tab,
                ["tabs"] = new JsonArray(shot.Tabs.Select(t => (JsonNode)t).ToArray()), ["moreBelow"] = shot.MoreBelow,
            };
        }
    }

    private async Task SaveAsync(IQaPicture picture, string path, CancellationToken token)
    {
        using var end = CancellationTokenSource.CreateLinkedTokenSource(token, stop.Token);
        end.CancelAfter(limit);
        string temp = path + ".tmp";
        Task? save = null;
        try
        {
            Directory.CreateDirectory(Folder);
            save = picture.SaveAsync(temp, end.Token);
            await save.WaitAsync(end.Token).ConfigureAwait(false);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e)
        {
            // A save still under way may write its file yet: it goes as soon as that is over.
            if (save == null) picture.Dispose();
            _ = (save ?? Task.CompletedTask).ContinueWith(t => { _ = t.Exception; TryDelete(temp); }, TaskScheduler.Default);
            throw e is OperationCanceledException ? new QaException(QaError.Timeout, "the picture wasn't saved in time")
                                                  : new QaException(QaError.Failed, "couldn't save the picture: " + LogText.Describe(e));
        }
    }

    // ------------------------------------------------------------------ the draw callbacks (game's draw thread)

    /// <summary>Right before Cue-cumber's windows are drawn.</summary>
    public void BeforeDraw()
    {
        if (current == null && waiting == null) return;
        try { surface.BeforeWindows(); }
        catch (Exception e) { current?.Done.TrySetException(Failure(e)); }
    }

    /// <summary>Right after Cue-cumber's windows are drawn.</summary>
    public void AfterDraw()
    {
        if (current == null && waiting == null && undo == null) return;
        Interlocked.Exchange(ref lastDraw, Environment.TickCount64);
        try
        {
            if (current == null)
            {
                if (undo != null && !TryUndo()) return;   // the last job's leftovers first
                current = Interlocked.Exchange(ref waiting, null);
                if (current == null) return;
                steps = Steps(current);
            }
            bool more = false;
            try { more = !current.Done.Task.IsCompleted && steps!.MoveNext(); }
            catch (Exception e) { current.Done.TrySetException(Failure(e)); }
            if (more) return;
            (current, steps) = (null, null);
            TryUndo();
        }
        catch (Exception e)
        {
            current?.Done.TrySetException(Failure(e));
            (current, steps) = (null, null);
        }
    }

    // Each yield waits for the next frame.
    private IEnumerator<bool> Steps(Job job)
    {
        var request = job.Request;
        var (name, open) = Find(surface.Windows(), request.Window);
        undo = new Undo(name) { Close = !open };
        if (!open) surface.SetOpen(name, true);

        // Its place is only known once it has been drawn: before that it may have none, or last session's.
        QaWindowState? first;
        for (int frame = 0; (first = surface.Read(name)) is not { DrawnNow: true }; frame++)
        {
            if (frame >= MaxFramesToAppear) throw new QaException(QaError.Refused, "the window is open but isn't being drawn");
            yield return true;
        }
        bool changed = !open;
        if (first.Collapsed)
        {
            undo.Collapse = changed = true;
            surface.SetCollapsed(name, false);
        }
        if (request.Tall)
        {
            var area = surface.WorkArea();
            var size = new Vector2(Math.Min(first.FullSize.X, area.Size.X), area.Size.Y);
            float x = Math.Clamp(first.Pos.X, area.Pos.X, area.Pos.X + area.Size.X - size.X);
            undo.Place = (first.Pos, first.FullSize);
            changed = true;
            surface.SetPlace(name, new Vector2(x, area.Pos.Y), size);
        }
        // Our windows can lie over each other, tab bars and all. The tab bars that move along with this window are its own.
        for (int i = 0; i < SettleFrames; i++) yield return true;
        var own = new HashSet<uint>();
        var shared = surface.TabBars(name).Where(b => b.Shared).ToList();
        if (shared.Count > 0 && surface.Read(name) is { } still)
        {
            undo.Place ??= (still.Pos, still.FullSize);
            changed = true;
            surface.SetPlace(name, still.Pos + Nudge, still.FullSize);
            for (int i = 0; i < SettleFrames; i++) yield return true;
            var moved = surface.Read(name)?.Pos - still.Pos;
            if (moved is { } by && by.Length() > 1)
                own = surface.TabBars(name).Where(b => shared.Any(s => s.Id == b.Id && Vector2.Distance(s.At + by, b.At) < 1)).Select(b => b.Id).ToHashSet();
            surface.SetPlace(name, still.Pos, still.FullSize);
            yield return true;
        }
        List<QaTabBar> Bars() => surface.TabBars(name).Where(b => !b.Shared || own.Contains(b.Id)).ToList();

        (uint Bar, uint Tab)? wanted = null;
        if (request.Tab != null)
        {
            // An opened or expanded window has to draw its tabs first, and a new row of tabs knows its selected one only a
            // frame later: read too soon, there would be nothing to go back to.
            for (int i = 0; i < SettleFrames || (i < MaxFramesForTabs && Bars() is var b && (b.Count == 0 || b.Any(x => x.Selected == 0))); i++) yield return true;
            var (bar, tab) = FindTab(Bars(), request.Tab);
            if (bar.Selected == 0) throw new QaException(QaError.Refused, "the window doesn't say which tab is selected, so it couldn't be put back");
            wanted = (bar.Id, tab.Id);
            if (bar.Selected != tab.Id)
            {
                undo.Tab = (bar.Id, bar.Selected);
                changed = true;
                surface.SelectTab(bar.Id, tab.Id);
            }
        }
        var since = clock();
        for (int i = 0; i < SettleFrames || (changed && clock() - since < SettleTime); i++) yield return true;

        if (Refusal(surface.Windows().Any(w => IdOf(w.Name) == IdOf(name) && w.IsOpen), surface.Read(name)) is { } why) throw new QaException(QaError.Refused, why);
        var bars = Bars();
        if (wanted is { } want && !bars.Any(b => b.Id == want.Bar && b.Selected == want.Tab)) throw new QaException(QaError.Refused, "the tab didn't stay selected");
        var shown = bars.FirstOrDefault(b => wanted == null || b.Id == wanted.Value.Bar);
        bool below = surface.Read(name)!.MoreBelow;
        var picture = surface.Draw(name);
        if (!job.Done.TrySetResult(new Shot(picture, name, shown?.Tabs.FirstOrDefault(t => t.Id == shown.Selected)?.Label, Labels(bars), below))) picture.Dispose();
    }

    /// <summary>Everything the last job changed goes back; true when there is nothing left to undo. One step that fails
    /// doesn't hold up the others, and is tried again for a few frames.</summary>
    private bool TryUndo()
    {
        if (undo is not { } u) return true;
        Exception? failed = null;
        if (u.Place is { } place && Did(() => surface.SetPlace(u.Name, place.Pos, place.Size))) u.Place = null;
        if (u.Collapse && Did(() => surface.SetCollapsed(u.Name, true))) u.Collapse = false;
        if (u.Tab is { } tab && Did(() => surface.SelectTab(tab.Bar, tab.Tab))) u.Tab = null;
        // A song the user started meanwhile keeps the window: closing the main one would stop their autoplay.
        if (u.Close && Did(() => { if (!userPlaying()) surface.SetOpen(u.Name, false); })) u.Close = false;
        if (failed != null && ++u.Tries < UndoTries) return false;
        if (failed != null) log.Warning("[Pickles] QA harness: couldn't put a window back after a screenshot (" + LogText.Describe(failed) + ").");
        undo = null;
        return true;

        bool Did(Action step)
        {
            try { step(); return true; }
            catch (Exception e) { failed = e; return false; }
        }
    }

    private static Exception Failure(Exception e) => e as QaException ?? new QaException(QaError.Failed, LogText.Describe(e));

    /// <summary>Ends any job. On the framework thread, also puts its window back; elsewhere ImGui can't be touched.</summary>
    public void Stop(bool onFrameworkThread)
    {
        stop.Cancel();
        if (!onFrameworkThread) return;
        (current, steps) = (null, null);
        while (!TryUndo()) { }   // no later frame to try again in; gives up by itself
    }

    public void Dispose() => Stop(false);

    // ------------------------------------------------------------------ rules

    public static string IdOf(string name) => name.IndexOf("###", StringComparison.Ordinal) is var i and >= 0 ? name[(i + 3)..] : name;

    public static string TitleOf(string name) => name.IndexOf("##", StringComparison.Ordinal) is var i and >= 0 ? name[..i] : name;

    public static (string Name, bool IsOpen) Find(IReadOnlyList<(string Name, bool IsOpen)> windows, string? asked)
    {
        if (asked == null && windows.Count > 0) return windows[0];
        var found = Matches(windows, w => [IdOf(w.Name), TitleOf(w.Name)], asked ?? "");
        if (found.Count == 1) return found[0];
        throw new QaException(QaError.BadRequest, $"'{asked}' matches {found.Count} windows; there are: " + string.Join(", ", windows.Select(w => $"{IdOf(w.Name)} (\"{TitleOf(w.Name)}\")")));
    }

    public static (QaTabBar Bar, QaTab Tab) FindTab(IReadOnlyList<QaTabBar> bars, string asked)
    {
        string there = bars.Count == 0 ? "this window shows no tabs" : "there are: " + string.Join("; ", bars.Select(b => string.Join(", ", b.Tabs.Select((t, i) => $"{i + 1} \"{t.Label}\""))));
        if (int.TryParse(asked, out int number))
        {
            if (bars.Count > 1) throw new QaException(QaError.BadRequest, $"tab {number} is ambiguous, more than one row of tabs is showing: use its label; {there}");
            if (bars.Count == 1 && number >= 1 && number <= bars[0].Tabs.Count) return (bars[0], bars[0].Tabs[number - 1]);
            throw new QaException(QaError.BadRequest, $"no tab {number}; {there}");
        }
        var found = Matches(bars.SelectMany(b => b.Tabs.Select(t => (Bar: b, Tab: t))).ToList(), t => [t.Tab.Label], asked);
        return found.Count == 1 ? found[0] : throw new QaException(QaError.BadRequest, $"'{asked}' matches {found.Count} tabs; {there}");
    }

    // The whole text wins over a part of it.
    private static List<T> Matches<T>(IReadOnlyList<T> all, Func<T, string[]> texts, string asked)
    {
        if (asked.Trim().Length == 0) return [];
        var whole = all.Where(x => texts(x).Any(t => t.Equals(asked, StringComparison.OrdinalIgnoreCase))).ToList();
        return whole.Count > 0 ? whole : all.Where(x => texts(x).Any(t => t.Contains(asked, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    private static List<string> Labels(IReadOnlyList<QaTabBar> bars) => bars.SelectMany(b => b.Tabs.Select(t => t.Label)).ToList();

    /// <summary>Why this window can't be pictured properly now, or null.</summary>
    public static string? Refusal(bool open, QaWindowState? s) =>
        !open ? "the window was closed meanwhile"
        : s is not { DrawnNow: true } ? "the window is open but isn't being drawn"
        : s.Collapsed ? "the window is still collapsed"
        : !s.InsideViewport ? "part of the window is outside the game's screen and would be cut off: use --tall, or ask the user to move it"
        : !s.HasContent ? "the window drew nothing"
        : null;

    public static string FileName(string owner, string window, DateTime at) => $"{Safe(owner)}-{Safe(window)}-{at:yyyyMMdd-HHmmss-fff}.png";

    private static string Safe(string text)
    {
        string s = Regex.Replace(text, "[^A-Za-z0-9_-]+", "_");
        return s.Length == 0 ? "_" : s.Length > 40 ? s[..40] : s;
    }

    /// <summary>Pictures show the user's song and mod names: ours go after a week.</summary>
    private void Prune()
    {
        try
        {
            foreach (var f in new DirectoryInfo(Folder).GetFiles())
                if (OwnFile.IsMatch(f.Name) && now() - f.LastWriteTime > KeepFor) TryDelete(f.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* in use: pruned later */ }
    }
}
