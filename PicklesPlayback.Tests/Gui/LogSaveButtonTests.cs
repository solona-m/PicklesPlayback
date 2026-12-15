using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using PicklesPlayback.Logging;
using Xunit;

namespace PicklesPlayback.Tests.Gui;

/// <summary>The Save logs button in Settings: its view model (picker, background save, status) and its place in the window.</summary>
public class LogSaveButtonTests
{
    internal sealed class Rig
    {
        public DateTimeOffset Now = new(2026, 12, 9, 13, 10, 0, TimeSpan.FromHours(-5));
        public readonly List<(string Title, string Start, Action<bool, string> Picked)> Opened = [];
        public readonly List<(string Folder, DateTimeOffset At)> Saves = [];
        public Func<string, DateTimeOffset, LogSaveResult> Result = (f, _) => new LogSaveResult(LogSaveOutcome.Saved, "Cue-cumber 2026-12-09 13-10-00.log", 3);
        public readonly LogSaveViewModel Vm;

        public Rig() => Vm = new LogSaveViewModel((f, at) => { Saves.Add((f, at)); return Result(f, at); }, () => Now,
                                                  (t, s, cb) => Opened.Add((t, s, cb)), @"C:\Docs");

        public void Pick(string folder) => Opened[^1].Picked(true, folder);
    }

    [Fact] // [AC-log-capture-1]
    public void Click_OpensFolderDialog_WithTitle()
    {
        var r = new Rig();
        r.Vm.Click();
        Assert.Equal(Strings.Settings.LogFolderTitle, Assert.Single(r.Opened).Title);
        Assert.Equal("Choose a folder for the log", Strings.Settings.LogFolderTitle);
    }

    [Fact] // [AC-log-capture-2][EDGE-log-capture-21]
    public void Click_FixesWindowAtClickTime()
    {
        var r = new Rig();
        var clicked = r.Now;
        r.Vm.Click();
        r.Now = r.Now.AddMinutes(2);
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal((@"D:\Out", clicked), Assert.Single(r.Saves));
    }

    [Fact] // [AC-log-capture-4][AC-log-capture-10]
    public void FolderPicked_ReturnsAtOnce_BusyAndSaving_ThenSaved()
    {
        var r = new Rig();
        using var gate = new ManualResetEventSlim();
        var inner = r.Result;
        r.Result = (f, at) => { gate.Wait(TimeSpan.FromSeconds(10)); return inner(f, at); };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        Assert.True(r.Vm.Busy);
        Assert.Equal(("Saving the log…", false), r.Vm.Status);
        gate.Set();
        r.Vm.Pending!.Wait();
        Assert.False(r.Vm.Busy);
        Assert.Equal(("Saved Cue-cumber 2026-12-09 13-10-00.log (3 lines).", false), r.Vm.Status);
    }

    [Fact] // [AC-log-capture-4]
    public void Failed_And_NotFound_ShowWarnings()
    {
        var r = new Rig { Result = (_, _) => new LogSaveResult(LogSaveOutcome.Failed, Detail: "IOException: disk full") };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal(("Couldn't save the log: IOException: disk full", true), r.Vm.Status);

        r.Result = (_, _) => new LogSaveResult(LogSaveOutcome.LogNotFound);
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal(("Couldn't find dalamud.log, so no log was saved.", true), r.Vm.Status);
    }

    [Fact] // [AC-log-capture-7]
    public void Cancel_SavesNothing_NoStatus()
    {
        var r = new Rig();
        r.Vm.Click();
        r.Opened[^1].Picked(false, "");
        Assert.Empty(r.Saves);
        Assert.Null(r.Vm.Status);
        Assert.Null(r.Vm.Pending);
        Assert.False(r.Vm.Busy);
    }

    [Fact] // [AC-log-capture-8]
    public void StartFolder_DefaultThenLastUsed()
    {
        var r = new Rig();
        r.Vm.Click();
        Assert.Equal(@"C:\Docs", r.Opened[^1].Start);
        r.Opened[^1].Picked(false, "");
        r.Vm.Click();
        Assert.Equal(@"C:\Docs", r.Opened[^1].Start);
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        r.Vm.Click();
        Assert.Equal(@"D:\Out", r.Opened[^1].Start);
    }

    [Fact] // [EDGE-log-capture-17]
    public void Click_WhileSaving_NoOp()
    {
        var r = new Rig();
        using var gate = new ManualResetEventSlim();
        r.Result = (_, _) => { gate.Wait(TimeSpan.FromSeconds(10)); return new LogSaveResult(LogSaveOutcome.Saved, "x.log", 0); };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Click();
        Assert.Single(r.Opened);
        Assert.True(r.Vm.Busy);
        gate.Set();
        r.Vm.Pending!.Wait();
        Assert.Single(r.Saves);
    }

    [Fact] // [EDGE-log-capture-17]
    public void Click_WhilePicking_ReopensDialog_RefreshesRequestedAt()
    {
        var r = new Rig();
        r.Vm.Click();
        r.Now = r.Now.AddMinutes(3);
        var second = r.Now;
        r.Vm.Click();
        Assert.Equal(2, r.Opened.Count);
        Assert.False(r.Vm.Busy);
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal(second, Assert.Single(r.Saves).At);
    }

    [Fact] // [EDGE-log-capture-18]
    public void WindowClosed_DropsPendingDialog()
    {
        var r = new Rig();
        r.Vm.Click();
        r.Vm.WindowClosed();
        r.Pick(@"D:\Out");
        Assert.Empty(r.Saves);
        Assert.Null(r.Vm.Pending);
        Assert.Null(r.Vm.Status);
    }

    [Fact] // [EDGE-log-capture-18]
    public void WindowClosed_DuringSave_StatusKept()
    {
        var r = new Rig();
        using var gate = new ManualResetEventSlim();
        var inner = r.Result;
        r.Result = (f, at) => { gate.Wait(TimeSpan.FromSeconds(10)); return inner(f, at); };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.WindowClosed();
        gate.Set();
        r.Vm.Pending!.Wait();
        Assert.Single(r.Saves);
        Assert.Equal(("Saved Cue-cumber 2026-12-09 13-10-00.log (3 lines).", false), r.Vm.Status);
    }

    [Fact] // [EDGE-log-capture-19]
    public void SaveThrows_FailedStatus_NotBusy()
    {
        var r = new Rig { Result = (_, _) => throw new InvalidOperationException("boom") };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.False(r.Vm.Busy);
        Assert.Equal(("Couldn't save the log: InvalidOperationException: boom", true), r.Vm.Status);
    }

    [Fact] // [EDGE-log-capture-22]
    public void Status_ShowsFileNameOnly()
    {
        var r = new Rig { Result = (_, _) => new LogSaveResult(LogSaveOutcome.Saved, @"C:\Users\someone\Docs\Cue-cumber 2026-12-09 13-10-00.log", 2) };
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal(("Saved Cue-cumber 2026-12-09 13-10-00.log (2 lines).", false), r.Vm.Status);
    }

    [Fact] // [AC-log-capture-1]
    public void HelpText_MentionsDebugLogLevel()
    {
        var help = Strings.Settings.SaveLogsHelp;
        Assert.Contains("Debug", help);
        Assert.Contains("Dalamud's log level", help);
        Assert.Contains("/xldev", help);
        Assert.Contains("Cue-cumber <date>.log", help);
        Assert.DoesNotContain("Log level)", help);
        Assert.Equal("Save the last 10 minutes of logs", Strings.Settings.SaveLogs);
    }

    private static string Src(params string[] path) =>
        File.ReadAllText(Path.Combine([PlayEmoteTests.SourceRoot(), .. path])).Replace("\r\n", "\n");

    /// <summary>A method body from its signature to its closing brace or the next override, whichever comes first.</summary>
    internal static string Body(string src, string signature)
    {
        int a = src.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(a >= 0, signature);
        int close = src.IndexOf("\n    }", a, StringComparison.Ordinal), next = src.IndexOf("public override", a + signature.Length, StringComparison.Ordinal);
        int end = new[] { close, next }.Where(i => i >= 0).DefaultIfEmpty(src.Length).Min();
        return src[a..end];
    }

    private static void InOrder(string src, params string[] needles)
    {
        int at = 0;
        foreach (var n in needles)
        {
            int i = src.IndexOf(n, at, StringComparison.Ordinal);
            Assert.True(i >= 0, $"'{n}' missing or out of order");
            at = i + n.Length;
        }
    }

    [Fact] // [AC-log-capture-1]
    public void Settings_HelpSection_DrawsSaveLogsButton_HelpAndStatus()
    {
        var src = Src("Gui", "SettingsWindow.cs");
        InOrder(src, "Shiny.SectionHeading(p, Messages.TourHelpHeading);", "ImGui.Button(Strings.Tour.ReplayButton)",
                "ImGui.SetTooltip(Messages.TourNeedsSongs);", "ImGui.BeginDisabled(logVm.Busy);",
                "if (ImGui.Button(Strings.Settings.SaveLogsButton)) logVm.Click();", "ImGui.EndDisabled();",
                "Wrapped(p.TextDim, Strings.Settings.SaveLogsHelp);", "if (logVm.Status is { } status) Wrapped(status.Warn ? p.Warn : p.TextDim, status.Text);");
        var onClose = Body(src, "public override void OnClose()");
        Assert.Contains("vm.WindowClosed();", onClose);
        Assert.Contains("logVm.WindowClosed();", onClose);
        Assert.Contains("fileDialog.Reset();", onClose);
        var postDraw = Body(src, "public override void PostDraw()");
        InOrder(postDraw, "fileDialog.Draw();", "scope?.Dispose();");
        Assert.DoesNotContain("Reset()", postDraw);
        Assert.Contains("fileDialog.OpenFolderDialog(title, picked, start, false)", src);
        Assert.Contains("Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)", src);   // [AC-log-capture-8]
    }

    [Fact] // [AC-log-capture-1]
    public void Plugin_PassesSaverBeforeShowTour()
    {
        var plugin = Src("Plugin.cs");
        Assert.Contains("LogSaver.CandidateDirectories(PluginInterface.ConfigFile.FullName)", plugin);
        Assert.Contains("redact: LogSaver.UserNames()", plugin);   // [AC-log-capture-6]
        Assert.Contains("new SettingsWindow(() => controller.Snapshot, controller.Post, saver.Save, ShowTour, runtime)", plugin);
        Assert.Matches(@"new SettingsWindow\([^;]*ShowTour, runtime\)", plugin);   // [AC-psync-refresh-setting-5]
    }
}

[Collection("Localization switch")]
public class LogSaveStatusLanguageTests
{
    [Fact] // [EDGE-log-capture-20]
    public void Status_FollowsLanguage()
    {
        var r = new LogSaveButtonTests.Rig();
        r.Vm.Click();
        r.Pick(@"D:\Out");
        r.Vm.Pending!.Wait();
        Assert.Equal("Saved Cue-cumber 2026-12-09 13-10-00.log (3 lines).", r.Vm.Status!.Value.Text);
        try
        {
            PicklesLanguage.Use("de");
            string de = LocalizationTests.Load("de")["Settings.LogSaved.Fmt"].Message;
            Assert.Equal(string.Format(de, "Cue-cumber 2026-12-09 13-10-00.log", 3), r.Vm.Status!.Value.Text);
        }
        finally { PicklesLanguage.Use("en"); }
    }
}
