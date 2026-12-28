using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;
using PicklesPlayback.ModUpdate.Wings;

namespace PicklesPlayback.Gui;

/// <summary>What the updater needs from Settings and the notice; <see cref="ModUpdater"/> in the game.</summary>
internal interface IModUpdateControl
{
    UpdateStatus Status { get; }
    AppliedNotice? Notice { get; }
    void CheckNow();
    void UpdateNow();
    void ChooseCopy(string folder);
    void DismissNotice();
    void RemoveOldWings();
}

internal sealed class ModUpdaterControl(ModUpdater updater) : IModUpdateControl
{
    public UpdateStatus Status => updater.Status;
    public AppliedNotice? Notice => updater.Notice;
    public void CheckNow() => updater.CheckNow();
    public void UpdateNow() => updater.UpdateNow();
    public void ChooseCopy(string folder) => updater.ChooseCopy(folder);
    public void DismissNotice() => updater.DismissNotice();
    public void RemoveOldWings() => updater.RemoveOldWings();
}

/// <summary>Settings → DJ mod updates: the status line and buttons.</summary>
internal sealed class ModUpdateViewModel(IModUpdateControl control, Configuration config, Action save)
{
    public bool Auto => config.ModUpdateAuto;

    public void ToggleAuto()
    {
        config.ModUpdateAuto = !config.ModUpdateAuto;
        save();
    }

    public bool CheckNowEnabled => control.Status.Phase is not (UpdatePhase.Checking or UpdatePhase.Downloading);

    public void CheckNow() => control.CheckNow();

    /// <summary>Update now shows when an update waits only for the click (auto off), or after the bounded wait on another plugin.</summary>
    public bool ShowUpdateNow => control.Status is { Phase: UpdatePhase.Ready } && !config.ModUpdateAuto
                                 || control.Status is { Phase: UpdatePhase.Waiting, OverrideAvailable: true };

    public string? UpdateNowWarning => control.Status is { Phase: UpdatePhase.Waiting, OverrideAvailable: true } s
        ? string.Format(Strings.ModUpdate.OverrideWarningFmt, s.WaitSource) : null;

    public void UpdateNow() => control.UpdateNow();

    public IReadOnlyList<string> Copies => control.Status is { Phase: UpdatePhase.Ambiguous, Copies: { } c } ? c : [];

    public void ChooseCopy(string folder) => control.ChooseCopy(folder);

    /// <summary>Booth pictures the updater couldn't move and left as they were, or null when there are none.</summary>
    public string? ReviewText => control.Status.Review is > 0 and var n ? string.Format(Strings.ModUpdate.BoothReviewFmt, n) : null;

    private const int NamesShown = 8;

    /// <summary>The player's dances with old wings that can be changed, or null. Hidden while something else is going on.</summary>
    public string? OldWingsText => Listed(Strings.ModUpdate.OldWingsFmt, fixable: true);

    /// <summary>Those that can't be changed, and what to do about them.</summary>
    public string? OldWingsKeptText => Listed(Strings.ModUpdate.OldWingsKeptFmt, fixable: false);

    public bool ShowRemoveOldWings => OldWingNames(fixable: true).Count > 0;

    /// <summary>The button's tip: every dance it changes.</summary>
    public string RemoveOldWingsTip => Strings.ModUpdate.RemoveOldWingsTip + "\n" + string.Join("\n", OldWingNames(fixable: true));

    public void RemoveOldWings() => control.RemoveOldWings();

    private string? Listed(string format, bool fixable)
    {
        var names = OldWingNames(fixable);
        return names.Count == 0 ? null : string.Format(format, names.Count, string.Join(", ", names.Take(NamesShown)) + (names.Count > NamesShown ? ", …" : ""));
    }

    private List<string> OldWingNames(bool fixable) =>
        control.Status is { Phase: UpdatePhase.UpToDate or UpdatePhase.Applied or UpdatePhase.Failed, OldWings: { } dances }
            ? dances.Where(d => d.Fixable == fixable).Select(d => LibraryViewModel.Safe(d.Name)).ToList() : [];

    /// <summary>The status line, and whether it's a warning.</summary>
    public (string Text, bool Warn) StatusText()
    {
        var s = control.Status;
        var t = Strings.ModUpdate;
        string v = s.Version ?? "";
        return s.Phase switch
        {
            UpdatePhase.Idle => (t.StatusIdle, false),
            UpdatePhase.NotEnrolled => (t.StatusNotEnrolled, false),
            UpdatePhase.Checking => (t.StatusChecking, false),
            UpdatePhase.Downloading => (string.Format(t.StatusDownloadingFmt, v), false),
            UpdatePhase.UpToDate => (string.Format(t.StatusUpToDateFmt, v), false),
            UpdatePhase.Ready => (string.Format(t.StatusReadyFmt, v), false),
            UpdatePhase.Applied => (string.Format(t.StatusAppliedFmt, v), false),
            UpdatePhase.Ambiguous => (t.StatusAmbiguous, true),
            UpdatePhase.Unsupported => (s.Problem == UpdateProblem.WrongMod ? t.ProblemWrongMod : t.StatusUnsupported, true),
            UpdatePhase.NoMatch => (t.StatusNoMatch, true),
            UpdatePhase.Waiting => (s.Wait switch
            {
                WaitReason.Song => t.WaitSong,
                WaitReason.Editor => t.WaitEditor,
                WaitReason.TryMod => t.WaitTryMod,
                WaitReason.OtherTemp => string.Format(t.WaitOtherTempFmt, s.WaitSource),
                _ => t.WaitPenumbra,
            }, s.Wait is WaitReason.Editor or WaitReason.OtherTemp),
            _ => (ProblemText(s), true),
        };
    }

    public static string ProblemText(UpdateStatus s)
    {
        var t = Strings.ModUpdate;
        return s.Problem switch
        {
            UpdateProblem.Network => t.ProblemNetwork,
            UpdateProblem.Timeout => t.ProblemTimeout,
            UpdateProblem.NotFound => t.ProblemNotFound,
            UpdateProblem.NotAChannel => t.LinkInvalid,
            UpdateProblem.BadManifest => t.ProblemBadManifest,
            UpdateProblem.ShaMismatch => t.ProblemShaMismatch,
            UpdateProblem.DiskFull => string.Format(t.ProblemDiskFullFmt, Math.Max(1, s.NeedBytes / (1024 * 1024))),
            UpdateProblem.Locked => t.ProblemLocked,
            UpdateProblem.WrongMod => t.ProblemWrongMod,
            UpdateProblem.UnsafePath => t.ProblemUnsafePath,
            UpdateProblem.MetaRewritten => t.ProblemMetaRewritten,
            UpdateProblem.NotLoaded => t.ProblemNotLoaded,
            UpdateProblem.Unsupported => t.StatusUnsupported,
            _ => t.ProblemFailed,
        };
    }
}

/// <summary>The "DJ mod updated" strip at the top of the main window, until closed.</summary>
internal sealed class ModUpdateNoticeViewModel(IModUpdateControl control)
{
    public bool Visible => control.Notice != null;

    public string Title
    {
        get
        {
            var n = control.Notice!;
            string version = n.SameVersion ? string.Format(Strings.ModUpdate.NoticeSameVersionFmt, n.Version, n.Seq) : n.Version;
            return string.Format(Strings.ModUpdate.NoticeTitleFmt, version);
        }
    }

    /// <summary>Pickles' notes (plain text), then what was kept, repaired or renamed, then picture warnings.</summary>
    public IReadOnlyList<(string Text, bool Warn)> Lines
    {
        get
        {
            var n = control.Notice!;
            var t = Strings.ModUpdate;
            var lines = new List<(string, bool)>();
            if (n.Notes.Length > 0) lines.Add((n.Notes, false));
            if (n.Kept.Count > 0) lines.Add((t.NoticeKept + " " + string.Join(", ", n.Kept), false));
            foreach (var note in n.MergeNotes)
            {
                if (note.Kind == MergeNoteKind.StayedDeleted) lines.Add((string.Format(t.NoticeStayedDeletedFmt, note.What), false));
                else if (note.Kind == MergeNoteKind.Renamed) lines.Add((string.Format(t.NoticeRenamedFmt, note.What), false));
                else lines.Add((t.NoticeKept + " " + note.What, false));
            }
            if (n.Repaired > 0) lines.Add((string.Format(t.NoticeRepairedFmt, n.Repaired), false));
            if (n.Rebased > 0) lines.Add((string.Format(t.NoticeBoothFmt, n.Rebased), false));
            if (n.OldWings > 0) lines.Add((string.Format(t.NoticeOldWingsFmt, n.OldWings), false));
            foreach (var panel in n.Panels)
            {
                string name = panel switch { FilePlanner.TablePanel => t.PanelTable, FilePlanner.LaptopPanel => t.PanelLaptop, _ => panel };
                lines.Add((string.Format(t.NoticePictureFmt, name), true));
            }
            return lines;
        }
    }

    public void Close() => control.DismissNotice();
}
