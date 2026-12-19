using System;
using System.Collections.Generic;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Gui;

/// <summary>What the updater needs from Settings and the notice; <see cref="ModUpdater"/> in the game.</summary>
internal interface IModUpdateControl
{
    UpdateStatus Status { get; }
    AppliedNotice? Notice { get; }
    void CheckNow();
    void UpdateNow();
    bool SetLink(string link);
    void ChooseCopy(string folder);
    void DismissNotice();
}

internal sealed class ModUpdaterControl(ModUpdater updater) : IModUpdateControl
{
    public UpdateStatus Status => updater.Status;
    public AppliedNotice? Notice => updater.Notice;
    public void CheckNow() => updater.CheckNow();
    public void UpdateNow() => updater.UpdateNow();
    public bool SetLink(string link) => updater.SetLink(link);
    public void ChooseCopy(string folder) => updater.ChooseCopy(folder);
    public void DismissNotice() => updater.DismissNotice();
}

/// <summary>Settings → DJ mod updates: the status line, buttons and the update link (shown masked once saved).</summary>
internal sealed class ModUpdateViewModel(IModUpdateControl control, Configuration config, Action save)
{
    /// <summary>The link being typed (empty unless editing).</summary>
    public string LinkInput { get; set; } = "";

    public bool EditingLink { get; private set; } = config.ModUpdateLink.Length == 0;

    public bool LinkInvalid { get; private set; }

    /// <summary>The saved link as shown: scheme and host only.</summary>
    public string MaskedLink => UrlRedaction.Masked(config.ModUpdateLink);

    public bool Auto => config.ModUpdateAuto;

    public void ToggleAuto()
    {
        config.ModUpdateAuto = !config.ModUpdateAuto;
        save();
    }

    public void SaveLink()
    {
        LinkInvalid = !control.SetLink(LinkInput);
        if (LinkInvalid) return;
        LinkInput = "";
        EditingLink = config.ModUpdateLink.Length == 0;
    }

    /// <summary>Change: an empty field, never the old link.</summary>
    public void ChangeLink()
    {
        LinkInput = "";
        EditingLink = true;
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
