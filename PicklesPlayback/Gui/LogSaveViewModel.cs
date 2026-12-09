using System;
using System.IO;
using System.Threading.Tasks;
using PicklesPlayback.Localization;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Gui;

/// <summary>
/// The Save logs button: the folder picker, the background save and the status line. The window is measured from the latest
/// click. Only Saving disables the button, so a picker closed some other way never leaves it stuck.
/// </summary>
internal sealed class LogSaveViewModel(Func<string, DateTimeOffset, LogSaveResult> save, Func<DateTimeOffset> now,
                                       Action<string, string, Action<bool, string>> openFolderDialog, string defaultFolder)
{
    private enum Phase { Idle, Picking, Saving, Done }

    // Immutable, swapped whole: the save task writes it, the draw reads it.
    private sealed record State(Phase Phase, DateTimeOffset RequestedAt = default, LogSaveResult? Result = null);

    private volatile State state = new(Phase.Idle);
    private string? lastFolder;

    public bool Busy => state.Phase == Phase.Saving;

    internal Task? Pending { get; private set; }

    public void Click()
    {
        if (Busy) return;
        state = new State(Phase.Picking, now());
        openFolderDialog(Strings.Settings.LogFolderTitle, lastFolder ?? defaultFolder, FolderPicked);
    }

    public void FolderPicked(bool ok, string path)
    {
        var s = state;
        if (s.Phase != Phase.Picking) return;
        if (!ok)
        {
            state = new State(Phase.Idle);
            return;
        }
        lastFolder = path;
        state = new State(Phase.Saving);
        var at = s.RequestedAt;
        Pending = Task.Run(() =>
        {
            LogSaveResult result;
            try { result = save(path, at); }
            catch (Exception e) { result = new LogSaveResult(LogSaveOutcome.Failed, Detail: LogText.Describe(e)); }
            state = new State(Phase.Done, Result: result);
        });
    }

    /// <summary>The picker goes with the window; a save already running finishes and its status stays.</summary>
    public void WindowClosed()
    {
        if (state.Phase == Phase.Picking) state = new State(Phase.Idle);
    }

    /// <summary>Built from the strings on every read, so it follows a language change.</summary>
    public (string Text, bool Warn)? Status
    {
        get
        {
            var s = state;
            var t = Strings.Settings;
            return s.Phase switch
            {
                Phase.Saving => (t.SavingLogs, false),
                Phase.Done when s.Result is { } r => r.Outcome switch
                {
                    LogSaveOutcome.Saved => (string.Format(t.LogSavedFmt, Path.GetFileName(r.FileName), r.Lines), false),
                    LogSaveOutcome.LogNotFound => (t.LogNotFound, true),
                    _ => (string.Format(t.LogSaveFailedFmt, r.Detail), true),
                },
                _ => null,
            };
        }
    }
}
