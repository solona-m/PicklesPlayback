using System.Reflection;
using Newtonsoft.Json.Linq;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Localization;
using PicklesPlayback.Penumbra;
using PicklesPlayback.Playback;
using PicklesPlayback.Queues;
using Xunit;
using static PicklesPlayback.Tests.SongLibraryTests;
using Edit = PicklesPlayback.Playback.EditCommand;

namespace PicklesPlayback.Tests;

[CollectionDefinition("Localization switch", DisableParallelization = true)]
public class LocalizationSwitchCollection { }

/// <summary>
/// Switches the global CheapLoc table, so these run alone and every test puts English back. Rendered text is observed where
/// every draw reads it: holder values, Messages, and the view-model, Format and StatusLine outputs.
/// </summary>
[Collection("Localization switch")]
public class LocalizationSwitchTests
{
    public static TheoryData<string> Translations => LocalizationTests.Translations;
    public static TheoryData<string> AllLocales => LocalizationTests.AllLocales;

    private static Dictionary<string, LocalizationTests.LocEntry> Json(string lang) => LocalizationTests.Load(lang);
    private static string Msg(string lang, string key) => Json(lang)[key].Message;

    private static void In(string lang, Action body)
    {
        try { PicklesLanguage.Use(lang); body(); }
        finally { PicklesLanguage.Use("en"); }
    }

    private static readonly PropertyInfo[] Holders = typeof(Strings).GetProperties(BindingFlags.Public | BindingFlags.Static)
                                                                    .Where(p => p.PropertyType.Name.EndsWith("Strings")).ToArray();

    /// <summary>Every string field of every holder, as "Holder.Field" → value.</summary>
    private static Dictionary<string, string> Snapshot() =>
        Holders.SelectMany(h =>
        {
            var o = h.GetValue(null)!;
            return o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance).Where(f => f.FieldType == typeof(string))
                    .Select(f => (Key: h.Name + "." + f.Name, Value: (string)f.GetValue(o)!));
        }).ToDictionary(x => x.Key, x => x.Value);

    [Fact] // [AC-localization-1][AC-dances-vfx-16] (the Cue holder makes ten)
    public void HolderList_CoversAllNine()
    {
        Assert.Equal(new[] { "Command", "Cue", "Effects", "Library", "Main", "ModUpdate", "Msg", "NowPlaying", "Penumbra", "Queue", "Settings", "Tour" }, Holders.Select(h => h.Name).Order());
    }

    [Theory] // [AC-localization-1]
    [MemberData(nameof(Translations))]
    public void EachShippedLanguageLoads(string lang)
    {
        In(lang, () =>
        {
            Assert.Equal(lang, PicklesLanguage.Current);
            Assert.Equal(Msg(lang, "Messages.Ready"), Strings.Msg.Ready);
            Assert.Equal(Msg(lang, "Main.Library"), Strings.Main.Library);
            Assert.Equal(Msg(lang, "Library.QueueNext"), Strings.Library.QueueNext);
            Assert.Equal(Msg(lang, "Queue.StopFirst"), Strings.Queue.StopFirst);
            Assert.Equal(Msg(lang, "NowPlaying.Playing"), Strings.NowPlaying.Playing);
            Assert.Equal(Msg(lang, "Settings.Search"), Strings.Settings.Search);
            Assert.Equal(Msg(lang, "Tour.Replay"), Strings.Tour.Replay);
            Assert.Equal(Msg(lang, "Tour.Replay") + "###tourreplay", Strings.Tour.ReplayButton);
            Assert.Equal(Msg(lang, "Penumbra.NoAnswer"), Strings.Penumbra.NoAnswer);
            Assert.Equal(Msg(lang, "Command.Help"), Strings.Command.Help);
        });
    }

    [Fact] // [AC-localization-1]
    public void Japanese_ReachesEveryOutputPath()
    {
        In("ja", () =>
        {
            Assert.Equal(Msg("ja", "Messages.Ready"), Messages.Ready);
            // [AC-song-start-log-4]: the chat line names the labels the DJ sees
            foreach (var label in new[] { Msg("ja", "Main.Settings"), Msg("ja", "Tour.HelpHeading"), Msg("ja", "Settings.SaveLogs"), "Solona" }) Assert.Contains(label, Messages.SongSilent);
            Assert.DoesNotContain("##", Messages.SongSilent);
            var notInGame = Messages.EmoteNotInGame(5);
            Assert.Equal(string.Format(Msg("ja", "Messages.EmoteNotInGame.Fmt"), 5), notInGame);
            Assert.Contains("5", notInGame);
            Assert.Equal(Msg("ja", "Messages.PenumbraMissing"), StatusLine.For(PenumbraStatus.Missing, CollectionState.Ok).Text);
            Assert.Equal(string.Format(Msg("ja", "Queue.TotalUnknown.Fmt"), "1:05", 2), Format.Total(TimeSpan.FromSeconds(65), 2));
            Assert.Equal(Msg("ja", "NowPlaying.Playing"),
                         new NowPlayingViewModel(PlaybackSnapshot.Initial with { State = PlaybackState.Playing, Length = TimeSpan.FromMinutes(1) }).StateText);
            Assert.Equal(string.Format(Msg("ja", "Library.EnergyTipOwn.Fmt"), 7), LibraryViewModel.EnergyTooltip(7, true));
            Assert.Equal(Msg("ja", "Queue.HintOn"), QueueViewModel.RowHint(true));
            Assert.Equal(Msg("ja", "Command.Help"), CommandParser.HelpText);
            Assert.Equal(Msg("ja", "Command.XlHelp"), Strings.Command.XlHelp);
            Assert.Equal(string.Format(Msg("ja", "Main.Title.Fmt"), Plugin.BuildNumber), Strings.Main.TitleText);
            Assert.Equal(Msg("ja", "Queue.NameEmpty"), SavedQueueStore.ValidateName(" "));
            var q = new QueueModel();
            Assert.Equal(string.Format(Msg("ja", "Queue.Cap.Fmt"), QueueModel.MaxEntries),
                         q.Add(Enumerable.Range(0, QueueModel.MaxEntries + 1).Select(i => new SongKey("M", "G", "s" + i))));
            Assert.Equal(Msg("ja", "Penumbra.NoMod"), new IpcResult(3).Message);
            Assert.Equal(string.Format(Msg("ja", "Penumbra.EditorNotInstalled.Fmt"), "DJ"),
                         MainModResolver.Resolve("DJ", new Dictionary<string, string>(), Array.Empty<string>(), _ => 0).EditorNote);
        });
    }

    [Fact] // [AC-localization-2][EDGE-localization-9]
    public void Switch_RerendersCachedTexts()
    {
        var qvm = new QueueViewModel(_ => { }, _ => { });
        var row = new QueueRow(Guid.NewGuid(), new SongKey("M", "P", "x"), "x", "", "x", null, null, EntryStatus.Ok, null, false, false, null, null);
        var snap = ControllerSnapshot.Initial with { Queue = new[] { row }, LibraryLoaded = true };
        var lvm = new LibraryViewModel(_ => { });
        var lib = Lib(Mod("M", G("M", "P", OffOpt(), S("a (00:01:00)"), S("b (00:01:00)"))));
        var notLoaded = lib.WithLoadedState(_ => new Dictionary<string, (string[], int)> { ["P"] = (new[] { "Off", "a (00:01:00)" }, 0) });
        var tour = new TourViewModel(_ => { });
        tour.Start();

        var enTotal = qvm.TotalLabel(snap);
        var enHint = lvm.CachedNotLoadedHint(notLoaded);
        var enCounter = tour.Counter;
        Assert.Same(enCounter, tour.Counter);
        Assert.Equal("Total 0:00 + 1 unknown", enTotal.Text);
        In("de", () =>
        {
            var deTotal = qvm.TotalLabel(snap);
            Assert.Equal(string.Format(Msg("de", "Queue.TotalUnknown.Fmt"), "0:00", 1), deTotal.Text);
            Assert.Equal(Msg("de", "Queue.TotalTipOne"), deTotal.Tip);
            Assert.Equal(Msg("de", "Library.NotLoadedOne"), lvm.CachedNotLoadedHint(notLoaded));
            Assert.Equal(string.Format(Msg("de", "Tour.Counter.Fmt"), 1, TourViewModel.Steps.Count), tour.Counter);
            Assert.Same(tour.Counter, tour.Counter);
            Assert.Equal(Msg("de", "Tour.NowPlayingTitle"), TourViewModel.Steps[0].Title);
            Assert.Equal(Msg("de", "Tour.NowPlayingTitle"), tour.Current.Title);
        });
        Assert.Equal(enTotal.Text, qvm.TotalLabel(snap).Text);
        Assert.Equal(enHint, lvm.CachedNotLoadedHint(notLoaded));
        Assert.Equal(enCounter, tour.Counter);
    }

    [Fact] // [AC-localization-2][EDGE-localization-8]
    public void Switch_KeepsTourStepAndIds()
    {
        var tour = new TourViewModel(_ => { });
        tour.Start();
        tour.Next(); tour.Next(); tour.Next();
        Assert.Equal(3, tour.Step);
        string Id(string label) => label[label.IndexOf("###", StringComparison.Ordinal)..];
        var ids = (Id(Strings.Tour.SkipButton), Id(Strings.Tour.BackButton), Id(Strings.Tour.ReplayButton));
        In("fr", () =>
        {
            Assert.Equal(3, tour.Step);
            Assert.True(tour.Active);
            Assert.Equal(TourTarget.Queue, tour.Current.Target);
            Assert.Equal(Msg("fr", "Tour.QueueTitle"), tour.Current.Title);
            Assert.Equal(TourViewModel.Steps[3].Title, tour.Current.Title);
            Assert.Equal(Msg("fr", "Tour.Next"), tour.NextLabel);
            Assert.Equal(ids, (Id(Strings.Tour.SkipButton), Id(Strings.Tour.BackButton), Id(Strings.Tour.ReplayButton)));
        });
        Assert.Contains("tour.NextLabel + \"###tournext\"", Repo.Read("PicklesPlayback/Gui/MainWindow.cs"));
    }

    private static readonly string[] LabelSuffixes = ["Button", "Check", "Slider", "Combo", "Menu", "Item"];

    [Fact] // [AC-localization-2][EDGE-localization-7]
    public void WidgetLabelsCarryStableIds()
    {
        Dictionary<string, string>? first = null;
        foreach (var lang in LocalizationTests.Locales)
            In(lang, () =>
            {
                var ids = Snapshot().Where(kv => LabelSuffixes.Any(s => kv.Key.EndsWith(s, StringComparison.Ordinal)))
                                    .ToDictionary(kv => kv.Key, kv =>
                                    {
                                        int i = kv.Value.IndexOf("###", StringComparison.Ordinal);
                                        Assert.True(i > 0, $"[{lang}] {kv.Key} has no ### id: {kv.Value}");
                                        var id = kv.Value[i..];
                                        Assert.True(id.All(char.IsAscii), $"[{lang}] {kv.Key} id isn't ASCII");
                                        return id;
                                    });
                Assert.True(ids.Count > 20, $"only {ids.Count} label fields");
                Assert.Equal(ids.Count, ids.Values.Distinct().Count());
                if (first == null) first = ids;
                else Assert.Equal(first, ids);
            });
    }

    [Theory] // [AC-localization-1]
    [InlineData("JA")]
    [InlineData(" ja ")]
    public void LanguageCode_IsNormalized(string lang)
    {
        In(lang, () =>
        {
            Assert.Equal("ja", PicklesLanguage.Current);
            Assert.Equal(Msg("ja", "Messages.Ready"), Messages.Ready);
        });
    }

    [Fact] // [AC-localization-4][EDGE-localization-3][EDGE-localization-11]
    public void FirstUse_InitializesHoldersUnderEnglish_BeforeAnyTranslatedTable()
    {
        // In game the first Use("ja") is the first touch of Strings; a translated template that throws in a holder
        // constructor must not fail the type initializer, so English goes in first.
        var src = Repo.Read("PicklesPlayback/Localization/PicklesLanguage.cs").Replace("\r\n", "\n");
        int use = src.IndexOf("internal static void Use(string? langCode, Func<string, string?> readResource)", StringComparison.Ordinal);
        Assert.True(use >= 0);
        int first = src.IndexOf("English();", use, StringComparison.Ordinal);
        int setup = src.IndexOf("CheapLoc.Loc.Setup(json, Self);", use, StringComparison.Ordinal);
        Assert.True(first > use && setup > first, "English() runs before the first Loc.Setup");
        Assert.Contains("if (!started)", src[use..first]);
    }

    [Theory] // [AC-localization-3][EDGE-localization-4]
    [InlineData("it")]
    [InlineData("tw")]
    [InlineData("no")]
    [InlineData("")]
    [InlineData(null)]
    public void UnshippedOrEmptyLanguage_IsEnglish(string? lang)
    {
        var english = Snapshot();
        try
        {
            PicklesLanguage.Use("ja");
            PicklesLanguage.Use(lang);
            Assert.Equal("en", PicklesLanguage.Current);
            Assert.Equal(english, Snapshot());
            Assert.Equal("Ready.", Messages.Ready);
        }
        finally { PicklesLanguage.Use("en"); }
    }

    public static TheoryData<string> BrokenCases => new()
    {
        "null-reader", "", "null", "{ broken", "{\"Messages.Ready\":null}", "{\"Messages.Ready\":{\"message\":\"\"}}", "bad-format", "bad-draw-format",
    };

    [Theory] // [AC-localization-4][EDGE-localization-3]
    [MemberData(nameof(BrokenCases))]
    public void BrokenResource_FallsBackToEnglish(string kase)
    {
        var english = Snapshot();
        string? Reader(string lang)
        {
            if (kase == "null-reader") return null;
            if (kase is not ("bad-format" or "bad-draw-format")) return kase;
            var ja = JObject.Parse(LocalizationTests.Raw("ja"));
            // Tour.Counter is formatted in a holder constructor; Main.SongCount only while drawing (QA finding).
            if (kase == "bad-format") ja["Tour.Counter.Fmt"]!["message"] = "Step {0 of";
            else ja["Main.SongCount.Fmt"]!["message"] = "{0} / {1 songs";
            return ja.ToString();
        }
        try
        {
            PicklesLanguage.Use("de");
            var ex = Record.Exception(() => PicklesLanguage.Use("ja", Reader));
            Assert.Null(ex);
            Assert.Equal("en", PicklesLanguage.Current);
            var now = Snapshot();
            Assert.Equal(english, now);
            Assert.DoesNotContain(now.Values, v => v.StartsWith('#') || v.Length == 0);
        }
        finally { PicklesLanguage.Use("en"); }
    }

    [Fact] // [AC-localization-4][EDGE-localization-1]
    public void MissingKey_ShowsEnglishForThatKeyOnly()
    {
        var ja = JObject.Parse(LocalizationTests.Raw("ja"));
        ja.Remove("Messages.Ready");
        try
        {
            PicklesLanguage.Use("ja", _ => ja.ToString());
            Assert.Equal("ja", PicklesLanguage.Current);
            Assert.Equal("Ready.", Messages.Ready);
            Assert.Equal(Msg("ja", "Messages.NoCharacter"), Messages.NoCharacter);
        }
        finally { PicklesLanguage.Use("en"); }
    }

    [Fact] // [AC-localization-1][EDGE-localization-21]
    public void Reload_RaisesChangedAfterNewHolders()
    {
        string? seen = null;
        int gen = Strings.Generation;
        void Handler() => seen = Strings.Command.XlHelp;
        Strings.Changed += Handler;
        try
        {
            In("ko", () =>
            {
                Assert.Equal(Msg("ko", "Command.XlHelp"), seen);
                Assert.True(Strings.Generation > gen);
            });
        }
        finally { Strings.Changed -= Handler; }
        Assert.Equal(Strings.Command.XlHelp, seen);   // and back to English with the restore
    }

    // The pre-localization CompatibleHint, kept verbatim as the English reference.
    private static string? OldHint(int? bpm, string? code, int? energy, int range)
    {
        range = Configuration.ClampEnergyRange(range);
        if (LibraryViewModel.CompatibleBlockedReason(bpm, code, energy) != null) return null;
        bool key = code != null && Camelot.Compatible(code).Count > 0;
        int? e = energy is >= 1 and <= 10 ? energy : null;
        (int Min, int Max) Bounds(int x, int r) => (Math.Max(1, x - r), Math.Min(10, x + r));
        string Text((int Min, int Max) b) => b.Min == b.Max ? $"{b.Min}" : $"{b.Min}-{b.Max}";
        string Join(List<string> parts, string last) =>
            parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + $" {last} " + parts[^1];
        var sets = new List<string>();
        var hidden = new List<string>();
        if (bpm is { } b) { sets.Add($"BPM to {Math.Max(0, b - LibraryViewModel.CompatibleBpmRange)}-{Math.Min(999, b + LibraryViewModel.CompatibleBpmRange)}"); hidden.Add("BPM"); }
        if (e is { } en)
        {
            var (narrow, wide) = (Bounds(en, range), Bounds(en, LibraryViewModel.WideEnergyRange(range)));
            sets.Add("energy to " + Text(narrow) + (wide != narrow ? $" ({wide.Min}-{wide.Max} if that shows fewer than {LibraryViewModel.CompatibleWidenBelow} songs)" : ""));
        }
        if (key) { sets.Add($"keys to {code} plus compatible keys"); hidden.Add("key"); }
        if (e != null) hidden.Add("energy");
        var stay = new List<string>();
        if (bpm == null) stay.Add("BPM");
        if (!key) stay.Add("keys");
        stay.Add("name and artist stay.");
        string text = "Sets " + Join(sets, "and") + ".";
        if (e == null) text += " This song has no energy, so the energy range is cleared.";
        text += " Songs with no " + Join(hidden, "or") + " are hidden.";
        string kept = string.Join(", ", stay);
        return text + " " + char.ToUpperInvariant(kept[0]) + kept[1..];
    }

    private static IEnumerable<(int? Bpm, string? Code, int? Energy, int Range)> HintCases()
    {
        foreach (var bpm in new int?[] { null, 5, 120, 995 })
        foreach (var code in new[] { null, "8B", "nope" })
        foreach (var energy in new int?[] { null, 1, 5, 10, 11 })
        for (int range = 0; range <= 9; range++)
            yield return (bpm, code, energy, range);
    }

    [Theory] // [AC-localization-5][EDGE-localization-19]
    [MemberData(nameof(AllLocales))]
    public void CompatibleHint_AllCombinations_AllLanguages(string lang)
    {
        In(lang, () =>
        {
            int shown = 0;
            foreach (var (bpm, code, energy, range) in HintCases())
            {
                string? text = null;
                var ex = Record.Exception(() => text = LibraryViewModel.CompatibleHint(bpm, code, energy, range));
                Assert.Null(ex);
                bool blocked = LibraryViewModel.CompatibleBlockedReason(bpm, code, energy) != null;
                Assert.Equal(blocked, text == null);
                if (text == null) continue;
                shown++;
                Assert.DoesNotContain('{', text);
                Assert.DoesNotContain('}', text);
                if (lang == "en") Assert.Equal(OldHint(bpm, code, energy, range), text);
            }
            Assert.True(shown > 400, $"only {shown} hints");
        });
    }

    [Theory] // [AC-localization-5][EDGE-localization-6]
    [MemberData(nameof(AllLocales))]
    public void UserNamesWithBracesAreLiteral(string lang)
    {
        In(lang, () =>
        {
            Assert.Contains("{1}#'x", Messages.GroupHasNoOff("{1}#'x"));
            Assert.Contains("{0}", LibraryViewModel.MenuLabel("{0}", 3));
            var store = new SavedQueueStore(new Configuration(), () => DateTime.UtcNow);
            var items = new[] { new QueueItemData { ModDirectory = "M", GroupName = "G", OptionName = "o" } };
            Assert.Null(store.Save("{0}", items, false));
            Assert.Contains("{0}", store.Save("{0}", items, false));

            using var r = new ControllerRig();
            r.Start();
            r.Add("a (00:01:00)");
            r.Controller.Post(new Edit.SaveQueueAs("{0}", false));
            r.Update();
            Assert.Equal(string.Format(Msg(lang, "Queue.Saved.Fmt"), "{0}"), r.Snap.EditMessage);
        });
    }

    [Fact] // [EDGE-localization-10]
    public void NewMessagesUseNewLanguage_SongModRefusalRecognized()
    {
        In("es", () =>
        {
            var q = new QueueModel();
            Assert.Equal(string.Format(Msg("es", "Queue.Cap.Fmt"), QueueModel.MaxEntries),
                         q.Add(Enumerable.Range(0, QueueModel.MaxEntries + 1).Select(i => new SongKey("M", "G", "s" + i))));
            var refusal = Messages.TooManySongMods(Configuration.MaxSongMods);
            Assert.Equal(string.Format(Msg("es", "Messages.TooManySongMods.Fmt"), Configuration.MaxSongMods), refusal);
            Assert.Equal(refusal, SettingsViewModel.SongModMessage(ControllerSnapshot.Initial with { EditMessage = refusal }));
        });
    }

    [Fact] // [EDGE-localization-11]
    public void Plugin_ConstructsLocSetupFirst()
    {
        var src = Repo.Read("PicklesPlayback/Plugin.cs").Replace("\r\n", "\n");
        int ctor = src.IndexOf("public Plugin()", StringComparison.Ordinal);
        Assert.True(ctor >= 0);
        var first = src[(src.IndexOf('{', ctor) + 1)..].TrimStart();
        Assert.StartsWith("locSetup = new LocSetup(PluginInterface);", first);
        Assert.Contains("private void OnLanguageChanged() => commandInfo.HelpMessage = Strings.Command.XlHelp;", src);
        Assert.Contains("Strings.Changed += OnLanguageChanged;", src);
        var dispose = src[src.IndexOf("public void Dispose()", StringComparison.Ordinal)..];
        Assert.Contains("Strings.Changed -= OnLanguageChanged;", dispose);
        Assert.Contains("locSetup.Dispose();", dispose);
    }

    [Fact] // [EDGE-settings-tabs-4][AC-settings-tabs-8]
    public void SettingsTabLabels_FollowTheLanguage_KeepTheirIds() => In("ja", () =>
    {
        Assert.Equal(Msg("ja", "Settings.TabMods") + "###settingsmods", Strings.Settings.ModsTabItem);
        Assert.Equal(Msg("ja", "Settings.TabAdvanced") + "###settingsadvanced", Strings.Settings.AdvancedTabItem);
        Assert.Equal(Msg("ja", "Tour.HelpHeading") + "###settingshelp", Strings.Tour.HelpTabItem);
    });
}
