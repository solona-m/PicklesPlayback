using System;
using System.Collections.Generic;
using System.Linq;
using PicklesPlayback.Effects;
using PicklesPlayback.Localization;
using PicklesPlayback.ModUpdate;

namespace PicklesPlayback.Gui;

/// <summary>One tile: a catalogue entry (or something added before that the catalogue no longer lists) and what it can do.</summary>
internal sealed record EffectTile(string OptionId, string Name, string Menu, string Description, EffectSection Section, CatalogueEffect? Entry,
                                  string StateText, bool CanAdd, bool CanUninstall, string? Blocked);

/// <summary>A titled run of tiles.</summary>
internal sealed record EffectSectionView(string Title, IReadOnlyList<EffectTile> Tiles);

/// <summary>
/// The effect browser's state: sections (DJ Pickles effects, Event jars when the catalogue has any, Untested game
/// effects), a menu filter, and a search across every section with each tile marked by its section (AC-1, AC-11).
/// </summary>
internal sealed class EffectBrowserViewModel(IEffectControl control)
{
    public string Search { get; set; } = "";
    public string? Menu { get; set; }
    public string? ConfirmUninstall { get; private set; }
    private string confirmName = "";

    private EffectBrowserState? cachedFor;
    private int cachedGeneration = -1;
    private string cachedSearch = "", cachedMenu = "";
    private List<EffectSectionView> cached = [];
    private List<string> menus = [];

    public EffectBrowserState State => control.State;
    public EffectStatus Change => control.Change;

    public void Open() => control.Load();

    public IReadOnlyList<string> Menus { get { Sections(); return menus; } }

    public bool Searching => Search.Trim().Length > 0;

    /// <summary>The sections to draw, rebuilt only when the state, filter or language changes.</summary>
    public IReadOnlyList<EffectSectionView> Sections()
    {
        var s = control.State;
        if (ReferenceEquals(s, cachedFor) && cachedGeneration == Strings.Generation && cachedSearch == Search && cachedMenu == (Menu ?? "")) return cached;
        cachedFor = s;
        cachedGeneration = Strings.Generation;
        cachedSearch = Search;
        cachedMenu = Menu ?? "";
        cached = Build(s);
        return cached;
    }

    private List<EffectSectionView> Build(EffectBrowserState s)
    {
        var t = Strings.Effects;
        var tiles = new List<EffectTile>();
        if (s.Catalogue is { } c)
        {
            menus = c.Effects.Select(e => e.GroupName).Distinct(StringComparer.Ordinal).OrderBy(m => m, StringComparer.CurrentCultureIgnoreCase).ToList();
            foreach (var e in c.Effects) tiles.Add(Tile(e, s));
        }
        // added before and no longer in the catalogue (a version change): still listed, so it can come out
        if (s.Target != null)
            foreach (var (id, r) in s.Target.Records)
                if (r.State == EffectRecord.Done && s.Catalogue?.Find(id) == null)
                    tiles.Add(new EffectTile(id, id, "", "", r.Kind == EffectRecord.KindEvent ? EffectSection.Event : EffectSection.Pickles, null,
                                             t.StateInstalled, false, true, null));
        IEnumerable<EffectTile> shown = tiles;
        if (Menu != null) shown = shown.Where(x => x.Menu == Menu);
        var q = Search.Trim().ToLowerInvariant();
        if (q.Length > 0)
        {
            var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            shown = shown.Where(x => words.All(w => (x.Entry?.SearchText ?? x.Name.ToLowerInvariant()).Contains(w, StringComparison.Ordinal)
                                                   || x.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
            // one list, each tile marked with its section
            return [new EffectSectionView("", shown.ToList())];
        }
        var list = shown.ToList();
        var result = new List<EffectSectionView>
        {
            new(t.SectionPickles, list.Where(x => x.Section == EffectSection.Pickles && x.Entry != null).ToList()),
        };
        if (s.Catalogue?.Effects.Any(e => e.IsJar) == true || list.Any(x => x.Section == EffectSection.Event))
            result.Add(new EffectSectionView(t.SectionEvents, list.Where(x => x.Section == EffectSection.Event).ToList()));
        result.Add(new EffectSectionView(t.SectionUntested, list.Where(x => x.Section == EffectSection.Untested).ToList()));
        var added = list.Where(x => x.Entry == null && x.Section == EffectSection.Pickles).ToList();
        if (added.Count > 0) result.Add(new EffectSectionView(t.SectionAdded, added));
        return result.Where(r => r.Tiles.Count > 0 || r.Title == t.SectionPickles).ToList();
    }

    private static EffectTile Tile(CatalogueEffect e, EffectBrowserState s)
    {
        var t = Strings.Effects;
        s.Info.TryGetValue(e.OptionId, out var info);
        string state = info?.State switch
        {
            EffectState.Installed => t.StateInstalled,
            EffectState.FilesMissing => t.StateFilesMissing,
            EffectState.PartOfMod => t.StatePartOfMod,
            EffectState.PartOfModFilesMissing => t.StatePartOfModMissing,
            _ => "",
        };
        bool canAdd = s.Target != null && info is { CanAdd: true };
        string? blocked = s.Target == null ? null
                        : info is { State: EffectState.NotInstalled, CanAdd: false } ? RefusalText(info.AddBlocked, e.IsJar) : null;
        return new EffectTile(e.OptionId, e.OptionName, e.GroupName, e.Description, e.Section, e, state, canAdd, info is { CanUninstall: true }, blocked);
    }

    public static string SectionBadge(EffectSection section) => section switch
    {
        EffectSection.Event => Strings.Effects.BadgeEvent,
        EffectSection.Untested => Strings.Effects.BadgeUntested,
        _ => "",
    };

    public static string RefusalText(EffectRefusal r, bool jar) => r switch
    {
        EffectRefusal.NeedsMenus => jar ? Strings.Effects.RefusalNeedsFramework : Strings.Effects.RefusalNeedsMenus,
        EffectRefusal.ChangesBase => Strings.Effects.RefusalChangesBase,
        EffectRefusal.HelperEdited => Strings.Effects.RefusalHelperEdited,
        EffectRefusal.EventNotGated => Strings.Effects.RefusalEventNotGated,
        EffectRefusal.NameClash => Strings.Effects.RefusalNameClash,
        EffectRefusal.VersionMismatch => Strings.Effects.RefusalVersionMismatch,
        EffectRefusal.ManualEventCopy => Strings.Effects.RefusalManualEventCopy,
        EffectRefusal.NoMod => Strings.Effects.NoMod,
        EffectRefusal.SeveralCopies => Strings.Effects.SeveralCopies,
        EffectRefusal.NotRecorded => Strings.Effects.RefusalNotRecorded,
        EffectRefusal.PartOfMod => Strings.Effects.RefusalPartOfMod,
        EffectRefusal.NotMatched => Strings.Effects.RefusalNotMatched,
        _ => "",
    };

    /// <summary>The line about the copy: no mod, several copies, offline, failed. Null when all is well.</summary>
    public string? TopLine
    {
        get
        {
            var s = control.State;
            if (s.Loading && s.Catalogue == null) return Strings.Effects.Loading;
            if (s.Catalogue == null) return Strings.Effects.LoadFailed;
            if (s.Target == null && s.TargetProblem != EffectRefusal.None) return RefusalText(s.TargetProblem, false);
            if (s.Offline) return Strings.Effects.Offline;
            return null;
        }
    }

    public bool ShowRetryLoad => control.State is { Loading: false, Catalogue: null } or { Offline: true };
    public bool ShowOpenSettings => control.State.TargetProblem == EffectRefusal.SeveralCopies;

    /// <summary>Busy: the other tiles' buttons are off (one change at a time).</summary>
    public bool Busy => control.Change.Busy;

    public bool IsChanging(string optionId) => control.Change.Busy && control.Change.OptionId == optionId;

    public void Add(EffectTile tile)
    {
        if (tile.Entry != null && tile.CanAdd && !Busy) control.Add(tile.Entry);
    }

    public void AskUninstall(EffectTile tile)
    {
        if (!tile.CanUninstall || Busy) return;
        ConfirmUninstall = tile.OptionId;
        confirmName = tile.Name;
    }

    public string ConfirmText => string.Format(Strings.Effects.ConfirmUninstallFmt, confirmName);

    public void Confirm()
    {
        if (ConfirmUninstall is { } id) control.Uninstall(id, confirmName);
        ConfirmUninstall = null;
    }

    public void KeepIt() => ConfirmUninstall = null;

    public void Cancel() => control.Cancel();
    public void Retry() => control.Retry();
    public void ApplyAnyway() => control.ApplyAnyway();
    public void Dismiss() => control.Dismiss();
    public void RetryLoad() => control.Load();
    public void Refresh() => control.Refresh();

    /// <summary>The status line for the change in progress or just finished; null when there is none.</summary>
    public string? ChangeLine
    {
        get
        {
            var c = control.Change;
            var t = Strings.Effects;
            return c.Phase switch
            {
                EffectPhase.Queued => string.Format(t.QueuedFmt, c.Name),
                EffectPhase.Preparing => string.Format(t.PreparingFmt, c.Name),
                EffectPhase.Ready => string.Format(t.ReadyFmt, c.Name),
                EffectPhase.Waiting => c.Wait switch
                {
                    WaitReason.Song => t.WaitSong,
                    WaitReason.Editor => t.WaitEditor,
                    WaitReason.TryMod => t.WaitTryMod,
                    WaitReason.OtherTemp => string.Format(t.WaitOtherTempFmt, c.WaitSource),
                    _ => t.WaitPenumbra,
                },
                EffectPhase.Applied => string.Format(c.Action == EffectAction.Add ? t.AddedFmt : t.RemovedFmt, c.Name),
                EffectPhase.Refused => string.Format(t.FailedFmt, c.Name, RefusalText(c.Refusal, control.State.Catalogue?.Find(c.OptionId)?.IsJar == true)),
                EffectPhase.Failed => string.Format(t.FailedFmt, c.Name, ProblemText(c.Problem, c.NeedBytes)),
                EffectPhase.Cancelled => t.Cancelled,
                _ => null,
            };
        }
    }

    public string? KeptLine => control.Change is { Phase: EffectPhase.Applied, Kept: { Count: > 0 } k }
        ? string.Format(Strings.Effects.KeptFmt, string.Join(", ", k.Take(5)) + (k.Count > 5 ? ", …" : "")) : null;

    public bool ShowCancel => control.Change.Phase is EffectPhase.Queued or EffectPhase.Preparing or EffectPhase.Ready or EffectPhase.Waiting;
    public bool ShowRetry => control.Change is { Phase: EffectPhase.Waiting, Wait: WaitReason.OtherTemp };
    public bool ShowApplyAnyway => control.Change.OverrideAvailable;
    public string OverrideWarning => string.Format(Strings.Effects.OverrideWarningFmt, control.Change.WaitSource);
    public bool ShowDismiss => control.Change.Phase is EffectPhase.Applied or EffectPhase.Refused or EffectPhase.Failed or EffectPhase.Cancelled;

    public static string ProblemText(UpdateProblem p, long needBytes) => p switch
    {
        UpdateProblem.Network => Strings.ModUpdate.ProblemNetwork,
        UpdateProblem.Timeout => Strings.ModUpdate.ProblemTimeout,
        UpdateProblem.NotFound => Strings.ModUpdate.ProblemNotFound,
        UpdateProblem.BadManifest => Strings.ModUpdate.ProblemBadManifest,
        UpdateProblem.ShaMismatch => Strings.ModUpdate.ProblemShaMismatch,
        UpdateProblem.DiskFull => string.Format(Strings.ModUpdate.ProblemDiskFullFmt, Math.Max(1, needBytes / (1024 * 1024))),
        UpdateProblem.Locked => Strings.ModUpdate.ProblemLocked,
        UpdateProblem.WrongMod => Strings.ModUpdate.ProblemWrongMod,
        UpdateProblem.UnsafePath => Strings.ModUpdate.ProblemUnsafePath,
        UpdateProblem.MetaRewritten => Strings.ModUpdate.ProblemMetaRewritten,
        UpdateProblem.NotLoaded => Strings.ModUpdate.ProblemNotLoaded,
        _ => Strings.ModUpdate.ProblemFailed,
    };

    public string? Preview(EffectTile tile, bool clip)
    {
        if (tile.Entry is not { } e) return null;
        if (clip) return e.Clip is { } c ? control.Preview(c.Path, c.Sha256, CatalogueFormat.MaxClipBytes) : null;
        return e.Still is { } s ? control.Preview(s.Path, s.Sha256, CatalogueFormat.MaxStillBytes) : null;
    }
}

/// <summary>Which frame of a clip's sprite sheet shows at a time, and where it sits in the sheet (UVs).</summary>
internal static class SpriteSheet
{
    public static int Frame(PreviewClip clip, double seconds) =>
        clip.Frames <= 1 ? 0 : (int)(Math.Max(0, seconds) * clip.Fps) % clip.Frames;

    /// <summary>UV corners of <paramref name="frame"/>, for a sheet of the given pixel size.</summary>
    public static (float U0, float V0, float U1, float V1) Uv(PreviewClip clip, int frame, int sheetWidth, int sheetHeight)
    {
        if (sheetWidth <= 0 || sheetHeight <= 0) return (0, 0, 1, 1);
        int col = frame % clip.Columns, row = frame / clip.Columns;
        float u0 = (float)col * clip.FrameWidth / sheetWidth, v0 = (float)row * clip.FrameHeight / sheetHeight;
        return (u0, v0, Math.Min(1f, u0 + (float)clip.FrameWidth / sheetWidth), Math.Min(1f, v0 + (float)clip.FrameHeight / sheetHeight));
    }
}
