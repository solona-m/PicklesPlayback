using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Newtonsoft.Json;
using PicklesPlayback.Gui;
using PicklesPlayback.Localization;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>
/// Guards the string tables, which fail silently everywhere else: a missing or broken translation just shows English.
/// Reads data, IL and source only, so it runs in parallel with everything (the switching tests are in their own collection).
/// </summary>
public class LocalizationTests
{
    internal const string Source = "en";
    internal static readonly string[] Locales = ["en", "ja", "de", "fr", "zh", "ko", "es", "ru"];

    public static TheoryData<string> Translations => Data(Locales.Where(l => l != Source));
    public static TheoryData<string> AllLocales => Data(Locales);
    public static TheoryData<string> SpacedLanguages => Data(["de", "fr", "es", "ru", "ko"]);

    private static TheoryData<string> Data(IEnumerable<string> langs)
    {
        var d = new TheoryData<string>();
        foreach (var l in langs) d.Add(l);
        return d;
    }

    internal sealed class LocEntry
    {
        [JsonProperty("message")] public string Message { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
    }

    internal static Assembly PluginAssembly => typeof(Plugin).Assembly;

    internal static string Raw(string lang)
    {
        var name = $"PicklesPlayback.Localization.{lang}.json";
        using var s = PluginAssembly.GetManifestResourceStream(name);
        Assert.True(s != null, $"{name} isn't embedded: check <EmbeddedResource Include=\"Localization\\*.json\" /> in PicklesPlayback.csproj.");
        using var r = new StreamReader(s!);
        return r.ReadToEnd();
    }

    internal static Dictionary<string, LocEntry> Load(string lang) => JsonConvert.DeserializeObject<Dictionary<string, LocEntry>>(Raw(lang))!;

    /// <summary>{0}, {0,-8}, {0:0.##}, but not the {{0}} escape.</summary>
    private static readonly Regex PlaceholderRx = new(@"(?<!\{)\{(\d+)(?:,-?\d+)?(?::[^}]*)?\}", RegexOptions.Compiled);

    private static HashSet<int> Placeholders(string s) => PlaceholderRx.Matches(s).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();

    /// <summary>Keys whose translation really is the English word (a unit, a loanword the game uses such as VFX, a separator or a "{0}: {1}" pair).</summary>
    private static readonly Dictionary<string, string[]> SameAsEnglish = new()
    {
        ["ja"] = ["Effects.SizeMb.Fmt", "Effects.SizeKb.Fmt", "Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Cue.RoleVfx", "Cue.VfxWord", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["de"] = ["Effects.SizeMb.Fmt", "Effects.SizeKb.Fmt", "Settings.TabMods", "Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Library.HintListSeparator", "Settings.Emote", "Cue.RoleVfx", "Cue.VfxWord", "Cue.Line.Fmt", "Cue.LineProblem.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["fr"] = ["Settings.TabMods", "Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Library.HintListSeparator", "Settings.HeadExpression", "Settings.Expression", "Settings.Emote", "Cue.RoleVfx", "Cue.VfxWord", "Cue.Options.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["zh"] = ["Effects.SizeMb.Fmt", "Effects.SizeKb.Fmt", "Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Cue.RoleVfx", "Cue.VfxWord", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["ko"] = ["Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Library.HintListSeparator", "Cue.RoleVfx", "Cue.VfxWord", "Cue.Line.Fmt", "Cue.LineProblem.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["es"] = ["Effects.SizeMb.Fmt", "Effects.SizeKb.Fmt", "Settings.TabMods", "Settings.HeadExperimental", "Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Library.HintListSeparator", "Settings.Emote", "Cue.RoleVfx", "Cue.VfxWord", "Cue.Line.Fmt", "Cue.LineProblem.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
        ["ru"] = ["Main.FilterBpm", "Main.ColBpm", "Main.BpmValue.Fmt", "Library.HintHiddenBpm", "Library.HintListSeparator", "Cue.RoleVfx", "Cue.VfxWord", "Cue.Line.Fmt", "Cue.LineProblem.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"],
    };

    // ------------------------------------------------------------------ data

    [Fact] // [AC-localization-1]
    public void EveryLocaleIsEmbeddedAndParses()
    {
        foreach (var lang in Locales) Assert.NotEmpty(Load(lang));
    }

    [Theory] // [AC-localization-1][EDGE-localization-1][EDGE-localization-2][AC-honorific-title-9]
    [MemberData(nameof(Translations))]
    public void KeysMatchEnglish(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var missing = en.Keys.Except(tr.Keys).Order().ToList();
        var orphaned = tr.Keys.Except(en.Keys).Order().ToList();
        Assert.True(missing.Count == 0, $"[{lang}] missing:\n  " + string.Join("\n  ", missing));
        Assert.True(orphaned.Count == 0, $"[{lang}] not in en.json:\n  " + string.Join("\n  ", orphaned));
    }

    [Theory] // [AC-localization-1][EDGE-localization-14][AC-honorific-title-9][EDGE-settings-tabs-11]
    [MemberData(nameof(Translations))]
    public void TranslationsAreNotCopiedEnglish(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var copied = en.Where(kv => tr.TryGetValue(kv.Key, out var t) && t.Message == kv.Value.Message && !SameAsEnglish[lang].Contains(kv.Key))
                       .Select(kv => kv.Key).Order().ToList();
        Assert.True(copied.Count == 0, $"[{lang}] copied English:\n  " + string.Join("\n  ", copied));
        foreach (var k in SameAsEnglish[lang]) Assert.True(en.ContainsKey(k), $"[{lang}] stale allow-list key {k}");
    }

    [Theory] // [EDGE-localization-22]
    [MemberData(nameof(AllLocales))]
    public void NoEmptyMessages(string lang)
    {
        var blank = Load(lang).Where(kv => string.IsNullOrWhiteSpace(kv.Value.Message)).Select(kv => kv.Key).ToList();
        Assert.True(blank.Count == 0, $"[{lang}] blank:\n  " + string.Join("\n  ", blank));
    }

    [Theory] // [AC-localization-5][EDGE-localization-5]
    [MemberData(nameof(Translations))]
    public void PlaceholderIndicesMatchEnglish(string lang)
    {
        var tr = Load(lang);
        var problems = Load(Source).Where(kv => tr.ContainsKey(kv.Key) && !Placeholders(kv.Value.Message).SetEquals(Placeholders(tr[kv.Key].Message)))
                                   .Select(kv => $"  {kv.Key}: en {kv.Value.Message} / {lang} {tr[kv.Key].Message}").ToList();
        Assert.True(problems.Count == 0, $"[{lang}] placeholder mismatch:\n" + string.Join("\n", problems));
    }

    [Theory] // [AC-localization-5][EDGE-localization-5]
    [MemberData(nameof(Translations))]
    public void PlaceholderFormatSpecifiersMatchEnglish(string lang)
    {
        static Dictionary<int, string> Spec(string s)
        {
            var map = new Dictionary<int, string>();
            foreach (Match m in PlaceholderRx.Matches(s)) map[int.Parse(m.Groups[1].Value)] = m.Value;
            return map;
        }
        var tr = Load(lang);
        var problems = new List<string>();
        foreach (var (key, src) in Load(Source))
        {
            if (!tr.TryGetValue(key, out var t)) continue;
            var got = Spec(t.Message);
            foreach (var (i, token) in Spec(src.Message))
                if (got.TryGetValue(i, out var g) && g != token) problems.Add($"  {key}: en \"{token}\", {lang} \"{g}\"");
        }
        Assert.True(problems.Count == 0, $"[{lang}] format specifier mismatch:\n" + string.Join("\n", problems));
    }

    [Theory] // [AC-localization-5][EDGE-localization-5]
    [MemberData(nameof(AllLocales))]
    public void EveryFormatStringSurvivesStringFormat(string lang)
    {
        var en = Load(Source);
        var problems = new List<string>();
        foreach (var (key, entry) in Load(lang))
        {
            if (!key.EndsWith(".Fmt", StringComparison.Ordinal) || !en.TryGetValue(key, out var src)) continue;
            var idx = Placeholders(src.Message);
            var args = Enumerable.Range(0, idx.Count == 0 ? 1 : idx.Max() + 1).Select(i => (object)$"<{i}>").ToArray();
            var ex = Record.Exception(() => string.Format(entry.Message, args));
            if (ex != null) problems.Add($"  {key}: {ex.Message} ({entry.Message})");
        }
        Assert.True(problems.Count == 0, $"[{lang}] can't format:\n" + string.Join("\n", problems));
    }

    [Fact] // [EDGE-localization-18]
    public void FormatKeysAreNamedFmt()
    {
        var problems = new List<string>();
        foreach (var (key, e) in Load(Source))
        {
            bool args = Placeholders(e.Message).Count > 0, fmt = key.EndsWith(".Fmt", StringComparison.Ordinal);
            if (args && !fmt) problems.Add($"  {key} takes arguments but isn't named .Fmt");
            if (!args && fmt) problems.Add($"  {key} is named .Fmt but takes no arguments");
            if (e.Message.Replace("{{", "").Replace("}}", "").Count(c => c is '{' or '}') != Placeholders(e.Message).Count * 2 && args)
                problems.Add($"  {key} has a stray brace");
        }
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Theory] // [EDGE-localization-15]
    [MemberData(nameof(Translations))]
    public void LineBreaksMatchEnglish(string lang)
    {
        var tr = Load(lang);
        var bad = Load(Source).Where(kv => tr.ContainsKey(kv.Key) && kv.Value.Message.Count(c => c == '\n') != tr[kv.Key].Message.Count(c => c == '\n'))
                              .Select(kv => kv.Key).ToList();
        Assert.True(bad.Count == 0, $"[{lang}] line breaks differ:\n  " + string.Join("\n  ", bad));
    }

    [Theory] // [EDGE-localization-23]
    [MemberData(nameof(AllLocales))]
    public void NoTranslationContainsDoubleHash(string lang)
    {
        var bad = Load(lang).Where(kv => kv.Value.Message.Contains("##")).Select(kv => kv.Key).ToList();
        Assert.True(bad.Count == 0, $"[{lang}] '##' would turn the rest of a label into an id:\n  " + string.Join("\n  ", bad));
    }

    private static readonly string[] HintSentenceKeys =
        ["Library.HintNoEnergy", "Library.HintNoBpm", "Library.HintNoKey", "Library.HintHidden.Fmt", "Library.HintStay"];

    [Theory] // [EDGE-localization-24]
    [MemberData(nameof(SpacedLanguages))]
    public void SpacedLanguagesKeepHintSentenceSpace(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        foreach (var k in HintSentenceKeys)
        {
            Assert.StartsWith(" ", en[k].Message);
            Assert.True(tr[k].Message.StartsWith(' '), $"[{lang}] {k} lost its leading space: \"{tr[k].Message}\"");
        }
    }

    [Fact] // [AC-localization-9]
    public void EveryEnglishEntryHasADescription()
    {
        var bare = Load(Source).Where(kv => string.IsNullOrWhiteSpace(kv.Value.Description)).Select(kv => kv.Key).ToList();
        Assert.True(bare.Count == 0, "en.json entries without a translator note:\n  " + string.Join("\n  ", bare));
    }

    // ------------------------------------------------------------------ IL

    [Fact] // [AC-localization-9][EDGE-localization-17]
    public void CodeKeysMatchEnglishJson()
    {
        using var asm = AssemblyDefinition.ReadAssembly(PluginAssembly.Location);
        var found = new Dictionary<string, string>();
        var nonLiteral = new List<string>();
        foreach (var type in asm.MainModule.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call || ins.Operand is not MethodReference mr) continue;
            if (mr.DeclaringType.FullName != "PicklesPlayback.PicklesLoc" || mr.Name != "Localize") continue;
            var fallback = ins.Previous;
            var key = fallback?.Previous;
            if (key?.OpCode != OpCodes.Ldstr || fallback?.OpCode != OpCodes.Ldstr) { nonLiteral.Add($"  {type.FullName}.{method.Name}"); continue; }
            found[(string)key.Operand] = (string)fallback.Operand;
        }
        Assert.True(nonLiteral.Count == 0, "PicklesLoc.Localize with a non-literal key or fallback:\n" + string.Join("\n", nonLiteral.Distinct()));

        var en = Load(Source);
        var undocumented = found.Keys.Except(en.Keys).Order().ToList();
        if (undocumented.Count > 0)
            Assert.Fail("Keys in code but not in en.json. Paste:\n" + string.Join(",\n", undocumented.Select(k =>
                $"  {JsonConvert.ToString(k)}: {{\n    \"message\": {JsonConvert.ToString(found[k])},\n    \"description\": \"\"\n  }}")));
        var stale = en.Keys.Except(found.Keys).Order().ToList();
        Assert.True(stale.Count == 0, "en.json keys no code uses (remove from all 8 files):\n  " + string.Join("\n  ", stale));
        foreach (var (key, text) in found)
            Assert.True(en[key].Message == text, $"en.json disagrees with the code for {key}:\n  code: {text}\n  json: {en[key].Message}");
    }

    [Fact] // [EDGE-localization-17]
    public void OnlyPicklesLocCallsCheapLoc()
    {
        using var asm = AssemblyDefinition.ReadAssembly(PluginAssembly.Location);
        var direct = new List<string>();
        int wrapped = 0;
        foreach (var type in asm.MainModule.GetTypes())
        foreach (var method in type.Methods.Where(m => m.HasBody))
        foreach (var ins in method.Body.Instructions)
        {
            if (ins.OpCode != OpCodes.Call || ins.Operand is not MethodReference mr || mr.Name != "Localize") continue;
            if (mr.DeclaringType.FullName == "PicklesPlayback.PicklesLoc") wrapped++;
            else if (mr.DeclaringType.FullName == "CheapLoc.Loc" && type.FullName != "PicklesPlayback.PicklesLoc") direct.Add($"  {type.FullName}.{method.Name}");
        }
        Assert.True(direct.Count == 0, "CheapLoc.Loc.Localize called directly; use PicklesLoc.Localize:\n" + string.Join("\n", direct.Distinct()));
        Assert.True(wrapped > 150, $"only {wrapped} PicklesLoc.Localize calls found: the scan no longer sees them");
    }

    [Fact] // [AC-localization-4][EDGE-localization-11]
    public void UnsetLanguageFallsBackToEnglishNotToTheKey()
    {
        // The module initializer set the English fallbacks; without them CheapLoc answers "#Messages.Ready".
        Assert.Equal("Ready.", PicklesLoc.Localize("Messages.Ready", "Ready."));
    }

    // ------------------------------------------------------------------ protected tokens and labels

    internal static Regex Latin(string token) => new($"(?<![A-Za-z0-9]){Regex.Escape(token)}(?![A-Za-z0-9])");
    internal static Regex Slash(string token, string? word = null) =>
        new($"(?<![A-Za-z0-9_/]){Regex.Escape(token)}{(word == null ? "" : " " + Regex.Escape(word))}(?![A-Za-z0-9])");

    private static readonly Regex[] Brands = [Latin("Cue-cumber"), Latin("Penumbra"), Latin("Honorific"), Latin("Pickles Playlist Editor"), Slash("/xllog"), Slash("/pickles"), Latin("dalamud.log"), Slash("/xldev")];

    [Theory] // [AC-localization-6][EDGE-localization-13]
    [MemberData(nameof(Translations))]
    public void BrandTokensAndOffSurvive(string lang)
    {
        // Self-check: the ASCII lookarounds match next to CJK text, where \b would not.
        Assert.Matches(Latin("Penumbra"), "Penumbraを");
        Assert.Matches(Slash("/pickles"), "で/pickles");
        Assert.DoesNotMatch(Slash("/pickles"), "x/pickles");

        var tr = Load(lang);
        var problems = new List<string>();
        foreach (var (key, e) in Load(Source))
            foreach (var rx in Brands)
                if (rx.IsMatch(e.Message) && !rx.IsMatch(tr[key].Message)) problems.Add($"  {key}: lost {rx}");
        foreach (var key in new[] { "Messages.GroupHasNoOff.Fmt" })
            if (!Latin("Off").IsMatch(tr[key].Message)) problems.Add($"  {key}: lost the option name Off");
        Assert.True(problems.Count == 0, $"[{lang}]\n" + string.Join("\n", problems));
    }

    [Theory] // [AC-localization-6][EDGE-localization-20]
    [MemberData(nameof(Translations))]
    public void CommandWordsSurviveInCommandHelp(string lang)
    {
        var en = Load(Source);
        var tr = Load(lang);
        var problems = new List<string>();
        foreach (var key in en.Keys.Where(k => k.StartsWith("Command.", StringComparison.Ordinal)).Append("Tour.SettingsBody"))
        {
            foreach (var w in new[] { "play", "next", "prev", "stop", "config" })
                if (Slash("/pickles", w).IsMatch(en[key].Message) && !Slash("/pickles", w).IsMatch(tr[key].Message)) problems.Add($"  {key}: lost /pickles {w}");
            foreach (var w in new[] { "next", "prev", "stop" })
                if (Latin(w).IsMatch(en[key].Message) && !Latin(w).IsMatch(tr[key].Message)) problems.Add($"  {key}: lost the command word {w}");
        }
        Assert.True(problems.Count == 0, $"[{lang}]\n" + string.Join("\n", problems));
    }

    [Fact] // [AC-localization-6][EDGE-localization-20]
    public void CommandParser_StillEnglishOnly()
    {
        Assert.Equal(CommandKind.ToggleWindow, CommandParser.Parse("").Kind);
        Assert.IsType<Playback.PlaybackCommand.Play>(CommandParser.Parse("play").Command);
        Assert.IsType<Playback.PlaybackCommand.Next>(CommandParser.Parse("next").Command);
        Assert.IsType<Playback.PlaybackCommand.Previous>(CommandParser.Parse("prev").Command);
        Assert.IsType<Playback.PlaybackCommand.Previous>(CommandParser.Parse("previous").Command);
        Assert.IsType<Playback.PlaybackCommand.Stop>(CommandParser.Parse("stop").Command);
        Assert.Equal(CommandKind.OpenSettings, CommandParser.Parse("config").Kind);
        Assert.Equal(CommandKind.OpenSettings, CommandParser.Parse("settings").Kind);
        Assert.Equal(CommandKind.Help, CommandParser.Parse("spielen").Kind);
        var src = Repo.Read("PicklesPlayback/CommandParser.cs");
        int parse = src.IndexOf("public static CommandAction Parse(", StringComparison.Ordinal);
        Assert.True(parse >= 0);
        var body = src[parse..src.IndexOf("};", parse, StringComparison.Ordinal)];
        Assert.DoesNotContain("Strings.", body);
        Assert.DoesNotContain("PicklesLoc", body);
        Assert.Contains("public const string Name = \"/pickles\";", src);
    }

    private static readonly (string Help, string Label)[] HelpLabelPairs =
    [
        ("Tour.SettingsBody", "Tour.Replay"), ("Tour.SettingsBody", "Tour.HelpHeading"),   // [AC-settings-tabs-9]
        ("Settings.CueSwapHelp", "Settings.SongSwap"),
        ("Tour.SavedBody", "Main.Save"), ("Tour.SavedBody", "Main.Load"), ("Tour.SavedBody", "Main.Append"),
        ("Tour.QueueBody", "Main.FilterCompatible"),
        ("Messages.AutoFilterCompatibleLabel", "Settings.HeadFilterCompatible"),
        ("Settings.OtherReRead", "Settings.Rescan"),
        ("Tour.FiltersBody", "Main.Keys"), ("Tour.FiltersBody", "Main.IncludeCompatibleKeys"), ("Tour.FiltersBody", "Main.ClearFilters"),
        ("Tour.SongsBody", "Main.AddSelected.Fmt"), ("Tour.SongsBody", "Library.QueueNext"),
        ("Queue.StopFirst", "Main.Append"),
        ("Messages.EmoteHelp", "Settings.HeadExpression"), ("Messages.StopEmoteHelp", "Settings.HeadExpression"),
        ("Cue.Notice", "Cue.HeaderNone"),   // [EDGE-dances-vfx-notice-15][AC-cue-all-dances-10]
    ];

    private static string PlainLabel(string s) => Regex.Replace(s, @"\s*[\(（]?\s*\{\d+\}\s*[\)）]?\s*", "").Trim();

    [Theory] // [EDGE-localization-12]
    [MemberData(nameof(AllLocales))]
    public void HelpTextsNameTheirLabels(string lang)
    {
        var t = Load(lang);
        var problems = HelpLabelPairs.Where(p => !t[p.Help].Message.Contains(PlainLabel(t[p.Label].Message), StringComparison.OrdinalIgnoreCase))
                                     .Select(p => $"  {p.Help} doesn't name {p.Label} \"{PlainLabel(t[p.Label].Message)}\"").ToList();
        Assert.True(problems.Count == 0, $"[{lang}]\n" + string.Join("\n", problems));
    }

    // ------------------------------------------------------------------ source scans

    private static readonly string[] ScannedFiles =
    [
        "Messages.cs", "Playback/QueueModel.cs", "Queues/SavedQueueStore.cs", "Playback/SongSwitcher.cs", "Penumbra/IPenumbraControl.cs",
        "Library/MainModResolver.cs", "CommandParser.cs",
        "Playback/Cue.cs", "Playback/CueApplier.cs", "Library/CueModCatalog.cs",   // [AC-dances-vfx-16]
    ];

    private static IEnumerable<(string File, string Src, int From, int To)> ScanTargets()
    {
        string root = PlayEmoteTests.SourceRoot();
        string Read(string rel) => File.ReadAllText(Path.Combine(root, rel)).Replace("\r\n", "\n");
        foreach (var f in Directory.GetFiles(Path.Combine(root, "Gui"), "*.cs").Order())
        {
            var s = File.ReadAllText(f).Replace("\r\n", "\n");
            yield return ("Gui/" + Path.GetFileName(f), s, 0, s.Length);
        }
        foreach (var f in ScannedFiles) { var s = Read(f); yield return (f, s, 0, s.Length); }
        var pc = Read("Playback/PlaybackController.cs");
        int a = pc.IndexOf("case EditCommand.SaveQueueAs", StringComparison.Ordinal), b = pc.IndexOf("case EditCommand.SetDelay", StringComparison.Ordinal);
        Assert.True(a >= 0 && b > a, "saved-queue region of PlaybackController");
        yield return ("Playback/PlaybackController.cs", pc, a, b);
        var plugin = Read("Plugin.cs");
        int c = plugin.IndexOf("new CommandInfo(", StringComparison.Ordinal);
        Assert.True(c >= 0, "new CommandInfo( in Plugin.cs");
        yield return ("Plugin.cs", plugin, c, plugin.IndexOf(';', c));
    }

    [Fact] // [AC-localization-9][EDGE-localization-25][AC-penumbra-change-log-7][EDGE-penumbra-change-log-25]
    public void NoHardCodedEnglishLiterals()
    {
        // The Penumbra change log's English is diagnostic text, deliberately outside the scan.
        Assert.DoesNotContain("Playback/PenumbraChangeLog.cs", ScannedFiles);
        Assert.DoesNotContain("Playback/ChangeCause.cs", ScannedFiles);
        // Self-check on synthetic snippets: these are caught...
        foreach (var bad in new[]
                 {
                     "ImGui.Button($\"Add selected ({n})###addsel\");",
                     "var x = $\"x {(b ? \"not an expression\" : \"\")}\";",
                     "Shiny.SectionHeading(p, \"Library\");",
                     "ImGui.TableSetupColumn(\"Library\", 0);",
                     "ImGui.Text(\"\\u0041pple\");",
                 })
            Assert.True(EnglishLiterals("Gui/MainWindow.cs", bad, 0, bad.Length).Count > 0, bad);
        // ...and these are not.
        foreach (var ok in new[] { "Wrapped(\"\\n\");", "ImGui.Button(\"###keys\");", "// \"Library\" in a comment", "log.Warning(\"[Pickles] English is fine here\");" })
            Assert.True(EnglishLiterals("Gui/MainWindow.cs", ok, 0, ok.Length).Count == 0, ok);

        var problems = ScanTargets().SelectMany(t => EnglishLiterals(t.File, t.Src, t.From, t.To)).ToList();
        Assert.True(problems.Count == 0, "Hard-coded English (move it into a Strings holder):\n" + string.Join("\n", problems));
    }

    private static List<string> EnglishLiterals(string file, string src, int from, int to)
    {
        var problems = new List<string>();
        foreach (var lit in CsLiterals.Scan(src).Where(l => l.Offset >= from && l.Offset < to))
        {
            int cut = lit.Text.IndexOf("##", StringComparison.Ordinal);
            string visible = cut < 0 ? lit.Text : lit.Text[..cut];
            if (!visible.Any(char.IsLetter)) continue;
            if (InLogCall(src, lit.Offset) || Allowed(file, src, lit)) continue;
            problems.Add($"  {file}:{lit.Line}: \"{lit.Text}\"");
        }
        return problems;
    }

    private static bool InLogCall(string src, int at)
    {
        int stmt = new[] { src.LastIndexOf(';', at), src.LastIndexOf('{', at), src.LastIndexOf('}', at) }.Max() + 1;
        return Regex.IsMatch(src[stmt..at], @"\b[lL]og\.\w+\(");
    }

    private static string Before(string src, int at) => src[(src.LastIndexOf('\n', Math.Max(0, at - 1)) + 1)..at];

    private static bool Inside(string src, int at, string open, string close)
    {
        int a = src.IndexOf(open, StringComparison.Ordinal);
        if (a < 0 || at < a) return false;
        int b = src.IndexOf(close, a, StringComparison.Ordinal);
        return b > at;
    }

    // Each entry holds only at its own site: the same text anywhere else is still reported.
    private static bool Allowed(string file, string src, CsLiterals.Lit lit)
    {
        string before = Before(src, lit.Offset);
        // The ##panes table has no header row, so its column names are never drawn.
        if (file == "Gui/MainWindow.cs" && before.EndsWith("ImGui.TableSetupColumn(", StringComparison.Ordinal)
            && Inside(src, lit.Offset, "BeginTable(\"##panes\"", "EndTable")) return true;
        // Chat command words stay English (Parse and Name).
        if (file == "CommandParser.cs" && (Inside(src, lit.Offset, "public static CommandAction Parse(", "};")
                                           || before.Contains("public const string Name =", StringComparison.Ordinal))) return true;
        // A width sample for the emote pickers.
        if (file == "Gui/SettingsWindow.cs" && lit.Text == "Step Dance (/stepdance)" && before.EndsWith("CalcTextSize(", StringComparison.Ordinal)
            && Inside(src, lit.Offset, "private void DrawEmoteCombo(", "ImGui.EndCombo();")) return true;
        // Width samples: ColumnWidth's second argument.
        if (Regex.IsMatch(before, @"ColumnWidth\([^,()]+,\s*$")) return true;
        // ImGui printf formats.
        if (Regex.IsMatch(lit.Text, @"^%[-+ #0-9.]*[dfi]$") && Regex.IsMatch(before, @"ImGui\.Slider(Float|Int)\(")) return true;
        // The folder arrow glyph.
        if (file == "Gui/MainWindow.cs" && lit.Text == "v" && before.EndsWith("folder.Open ? ", StringComparison.Ordinal)) return true;
        // Ids.
        if (before.EndsWith("ImGui.PushID(", StringComparison.Ordinal)) return true;
        return false;
    }

    private static readonly Regex WidgetCall = new(@"ImGui\.(Button|Checkbox|SliderFloat|SliderInt|BeginCombo|BeginMenu|MenuItem|Selectable|BeginTabBar|BeginTabItem)\(", RegexOptions.Compiled);
    private static readonly Regex DerivedField = new(@"^Strings\.\w+\.\w+(Button|Check|Slider|Combo|Menu|Item)$", RegexOptions.Compiled);

    [Fact] // [AC-localization-2][EDGE-localization-7][EDGE-localization-26]
    public void WidgetLabelsAreIdPinned()
    {
        var problems = new List<string>();
        int calls = 0;
        foreach (var (file, src, _, _) in ScanTargets().Where(t => t.File.StartsWith("Gui/", StringComparison.Ordinal)))
            foreach (Match m in WidgetCall.Matches(src))
            {
                calls++;
                string arg = FirstArgument(src, m.Index + m.Length).Trim();
                bool ok = arg.StartsWith("\"##", StringComparison.Ordinal)                   // (a) a pure id
                          || DerivedField.IsMatch(arg)                                       // (b) a derived holder field
                          || arg.Contains("##", StringComparison.Ordinal)                      // (c) data label + "##...", also inside $"...##folder"
                          || Regex.IsMatch(arg, "\"###[^\"]*\"$")                            // (d) ends in a "###..." literal
                          || (file == "Gui/SettingsWindow.cs" && m.Groups[1].Value == "BeginCombo" && arg == "comboLabel")
                          || (m.Groups[1].Value == "MenuItem" && arg == "e.ToString()");    // the digits 1-10
                if (!ok) problems.Add($"  {file}:{src[..m.Index].Count(ch => ch == '\n') + 1}: ImGui.{m.Groups[1].Value}({arg}");
            }
        Assert.True(calls > 30, $"only {calls} widget calls found");
        var settings = ScanTargets().Single(t => t.File == "Gui/SettingsWindow.cs").Src;
        var combos = Regex.Matches(settings, @"DrawEmoteCombo\(([^,]+),").Select(x => x.Groups[1].Value.Trim()).Where(a => !a.StartsWith("string ")).ToList();
        Assert.Equal(new[] { "Strings.Settings.EmoteCombo", "Strings.Settings.StopEmoteCombo", "Strings.Settings.ExpressionCombo", "Strings.Settings.CueSwapEmoteCombo" }, combos);
        Assert.True(problems.Count == 0, "Widget labels without a stable id:\n" + string.Join("\n", problems));
    }

    // The text of a call's first argument: up to the first comma or close paren at depth 0, skipping strings.
    private static string FirstArgument(string src, int at)
    {
        int depth = 0;
        var sb = new StringBuilder();
        for (int i = at; i < src.Length; i++)
        {
            char c = src[i];
            if (c == '"')
            {
                int j = i + 1;
                while (j < src.Length && src[j] != '"') { if (src[j] == '\\') j++; j++; }
                sb.Append(src, i, j - i + 1);
                i = j;
                continue;
            }
            if (c is '(' or '[' or '{') depth++;
            else if (c is ')' or ']' or '}') { if (depth == 0) break; depth--; }
            else if (c == ',' && depth == 0) break;
            sb.Append(c);
        }
        return Regex.Replace(sb.ToString(), @"\s+", " ");
    }

    [Fact] // [EDGE-localization-26]
    public void FixedLabelsAreDerivedFields()
    {
        var problems = new List<string>();
        bool tourNext = false;
        foreach (var (file, src, _, _) in ScanTargets().Where(t => t.File.StartsWith("Gui/", StringComparison.Ordinal)))
        {
            // Translated text + "##id" or "###id": the id would carry the text (or the label is concatenated per frame).
            // Window titles (###PicklesPlayback...) are set once per language change in PreDraw (Decision 11), not per frame.
            foreach (Match m in Regex.Matches(src, @"(?:Strings\.\w+\.(\w+)|Messages\.(\w+))\s*\+\s*""##(?!#PicklesPlayback)"))
            {
                string member = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
                if (!member.EndsWith("Fmt", StringComparison.Ordinal)) problems.Add($"  {file}: {m.Value} (use a derived holder field)");
            }
            tourNext |= src.Contains("tour.NextLabel + \"###tournext\"", StringComparison.Ordinal);
        }
        Assert.True(tourNext, "the tour's Next/Done button keeps its ###tournext id");
        Assert.True(problems.Count == 0, "Fixed labels concatenated per frame:\n" + string.Join("\n", problems));
    }

    [Fact] // [EDGE-localization-27]
    public void NoChatNamedLocalizationMembers()
    {
        foreach (var f in new[] { "PicklesPlayback/Localization/Strings.cs", "PicklesPlayback/Messages.cs", "PicklesPlayback/CommandParser.cs", "PicklesPlayback/Plugin.cs" })
        {
            var s = Repo.Read(f);
            Assert.DoesNotContain("Strings.Chat", s);
            Assert.DoesNotContain("ChatStrings", s);
        }
    }

    [Fact] // [AC-localization-7][EDGE-localization-16]
    public void PluginDrawsOnlyDalamudsDefaultFont()
    {
        string root = PlayEmoteTests.SourceRoot();
        foreach (var f in Directory.GetFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith("obj/") || rel.StartsWith("bin/")) continue;
            var s = File.ReadAllText(f);
            foreach (var t in new[] { "PushFont", "IFontHandle", "FontAtlas", "UiBuilder.Font" })
                Assert.False(s.Contains(t, StringComparison.Ordinal), $"{rel} uses {t}: a custom font may lack CJK or Cyrillic glyphs");
        }
    }

    [Fact] // [AC-localization-8]
    public void ReadmeSaysLanguagesFollowDalamudAndAreMachineTranslated()
    {
        var readme = Regex.Replace(Repo.Read("README.md"), @"\s+", " ");
        Assert.Matches(@"#+ Languages", readme);
        foreach (var t in new[] { "Japanese", "German", "French", "Chinese", "Korean", "Spanish", "Russian", "Dalamud", "machine-translated", "not been reviewed by native speakers" })
            Assert.Contains(t, readme);
    }

    // ------------------------------------------------------------------ English pins

    private static string LabelText(string label)
    {
        int i = label.IndexOf("###", StringComparison.Ordinal);
        Assert.True(i > 0, $"no ### id in {label}");
        return label[..i];
    }

    [Fact] // [AC-cue-all-dances-10][EDGE-cue-all-dances-49]
    public void CueAllDancesKeys_InEveryLocale_RewordedKeysChanged_NoDanceGroupsRemoved()
    {
        string[] added = ["Cue.RecentHeading", "Cue.AllDancesHeading", "Cue.TurnOffHeading", "Cue.LookingForDances", "Cue.NoDancesFound",
                          "Cue.RescanDancesTip", "Cue.WholeModHint", "Cue.DanceModCap.Fmt", "Cue.LoadDanceCap.Fmt", "Cue.AddingDanceMod.Fmt",
                          "Cue.DanceGone.Fmt", "Cue.DanceSource.Fmt", "Cue.DanceRowTip.Fmt"];
        foreach (var lang in Locales)
        {
            var d = Load(lang);
            foreach (var k in added) Assert.True(d.ContainsKey(k), $"[{lang}] missing {k}");
            Assert.False(d.ContainsKey("Cue.NoDanceGroups"), $"[{lang}] still has Cue.NoDanceGroups");
        }
        var en = Load("en");
        Assert.Equal("Search dances, creators or mods", en["Cue.SearchHint"].Message);
        Assert.Equal("No dances or VFX found in your Penumbra mods.", en["Cue.EmptyNoMods"].Message);
        Assert.StartsWith("The panel under the library lists every installed dance.", en["Cue.SettingsHelp"].Message);
        Assert.DoesNotContain("Settings", en["Cue.DanceModCap.Fmt"].Message);
    }

    [Fact] // [AC-song-start-log-4]
    public void SongSilentLine_EveryLanguage_HasTheThreeLabelsAndSolona()
    {
        foreach (var lang in Locales)
        {
            var d = Load(lang);
            string line = d["Messages.SongSilent.Fmt"].Message;
            foreach (var need in new[] { "{0}", "{1}", "{2}", "Solona" }) Assert.Contains(need, line);
            foreach (var key in new[] { "Main.Settings", "Tour.HelpHeading", "Settings.SaveLogs" }) Assert.DoesNotContain("##", d[key].Message);
        }
    }

    /// <summary>
    /// The English that the rewritten source scans (Decision 26) used to pin as literals in GUI source, now pinned at the
    /// holder each draw call reads. Under the module-initialized fallbacks the holders hold exactly today's English.
    /// </summary>
    [Fact] // [AC-localization-3][AC-honorific-title-9]
    public void EnglishPins()
    {
        var m = Strings.Main;
        // Table columns, both tables (MainWindowSourceTests QueueTable_..., LibraryTable_..., MainWindow_EnergyColumnsAndFilter).
        Assert.Equal(new[] { "Song", "Key", "BPM", "Energy", "Length" }, new[] { m.ColSong, m.ColKey, m.ColBpm, m.ColEnergy, m.ColLength });
        // Queue menu (QueueMenu_OpenedAndDrawnAfterEndTable).
        Assert.Equal("Delete", LabelText(m.DeleteItem));
        // [AC-dances-vfx-notice-9] the Dances & VFX notice
        Assert.Equal("New: the Dances & VFX panel under the library lists every dance you have installed. Pick one for each song.", Strings.Cue.Notice);
        Assert.Equal("Close. This notice won't show again.", Strings.Cue.NoticeCloseTip);
        Assert.Equal("Open settings", LabelText(Strings.Cue.NoticeOpenSettingsButton));
        Assert.Equal("Filter compatible", LabelText(m.FilterCompatibleItem));
        // Library menu (LibraryMenu_DrawnAfterClipperAndTable).
        Assert.Equal("Queue at end", Strings.Library.QueueAtEnd);
        Assert.Equal("Queue next", Strings.Library.QueueNext);
        Assert.Equal("Queue at end (3 songs)", LibraryViewModel.MenuLabel(Strings.Library.QueueAtEnd, 3));
        // Energy menus (MainWindow_EnergyMenus).
        Assert.Equal("Energy", Strings.Library.EnergyVerb);
        Assert.Equal("Energy", m.QueueEnergy);
        Assert.Equal("Clear my energy", LabelText(m.ClearMyEnergyItem));
        // Filter row (LibraryFilters_DividersBetweenBpmEnergyKeys).
        Assert.Equal("BPM", m.FilterBpm);
        Assert.Equal("Energy", m.FilterEnergy);
        // Queue header (AutoMixButtonTests).   [AC-auto-mix-1][AC-auto-mix-2]
        Assert.Equal("Auto mix", m.AutoMix);
        Assert.Equal("Really mix?", m.ReallyMix);
        Assert.Equal(new[] { "Mountain", "Explosive start", "Big finish", "Waves" },   // [AC-mix-shapes-10]
                     new[] { m.ShapeMountainItem, m.ShapeExplosiveItem, m.ShapeBigFinishItem, m.ShapeWavesItem }.Select(LabelText));
        // Row tooltips (RowTooltips_SayRightClickForMore, LibraryDragTests).
        Assert.Equal("Double-click to add to the queue. Drag into the queue to place it anywhere. Ctrl-click to select several, Shift-click to select every song from the last one you selected. Right-click for more.", m.SongRowTip);   // [AC-shift-select-mini-mode-4]
        // Mini player buttons (MiniModeTests).   [AC-shift-select-mini-mode-8]
        Assert.Equal("Mini player: the song, its progress, the play buttons and the next song.", m.MiniTip);
        Assert.Equal("Up next: {0}", m.UpNextFmt);   // [AC-shift-select-mini-mode-10]
        // Dances & VFX (CueQueueTests, CuePanelTests).   [AC-dances-vfx-16]
        var c = Strings.Cue;
        Assert.Equal("Edit dances & VFX…", LabelText(c.EditItem));
        Assert.Equal("Copy cue", LabelText(c.CopyCueItem));
        Assert.Equal("Paste cue", LabelText(c.PasteCueItem));
        Assert.Equal("Apply now", LabelText(c.ApplyNowButton));
        Assert.Equal("Nothing to change for this song.", c.NothingToApply);
        Assert.Equal("its mod is off", c.ProblemModOff);
        Assert.Equal("{0} · dance changes to {1}", c.UpNextDanceFmt);
        Assert.Equal("Close. /pickles opens it again.", m.CloseTip);   // [AC-shift-select-mini-mode-14]
        Assert.Equal("Close every folder. Changing a filter yourself opens the ones with matches again.", m.CollapseFoldersTip);   // [AC-shift-select-mini-mode-16][EDGE-shift-select-mini-mode-64]
        Assert.Equal("Sort the songs in Penumbra's order again (as the mod lists them).", m.PenumbraOrderTip);   // [AC-shift-select-mini-mode-17]
        Assert.Equal("Back to the full window.", m.MaximizeTip);
        Assert.Equal("Click to open or close. Drag into the queue to place every song shown in it. Right-click for more, including Queue at end.", m.FolderRowTip);
        // Transport (ShinyTransport_InvisibleButtonsWithTooltips_DrawListOnly).
        var n = Strings.NowPlaying;
        Assert.Equal(new[] { "Previous song", "Next song", "Stop", "Play" }, new[] { n.PrevTip, n.NextTip, n.StopTip, n.PlayTip });
        // Cog, filter Clear, song count (MainWindow_MarksEveryTourTarget, Marks_SongsAndQueue_SpanRowAndEnergyLine).
        Assert.Equal("Settings", m.Settings);
        Assert.Equal("Clear", m.ClearFilters);
        Assert.Equal("Clear", LabelText(m.ClearFiltersButton));
        Assert.Equal("{0} of {1} songs", m.SongCountFmt);
        // Tour buttons (DrawTour_ButtonsWiredToViewModel, TourButtons_InsideTourChild, TourTests replay).
        Assert.Equal("Skip tour", Messages.TourSkip);
        Assert.Equal("Back", Messages.TourBack);
        Assert.Equal(Messages.TourSkip, LabelText(Strings.Tour.SkipButton));
        Assert.Equal(Messages.TourBack, LabelText(Strings.Tour.BackButton));
        Assert.Equal("Show the tour again", LabelText(Strings.Tour.ReplayButton));
        // Queue title (CompatEnergyPlaytimeTests.QueueHeader_AlwaysDrawsTotal_ThenShortLeft).
        Assert.Equal("Queue ({0})", m.QueueTitleFmt);
        // Settings headings (CompatEnergyPlaytimeTests, EnergyRangeSettingTests, ExpressionEmoteTests, StopEmoteTests, PlayEmoteTests).
        var s = Strings.Settings;
        Assert.Equal(new[] { "Song switch", "On Play", "On Stop", "Expression", "Honorific title", "Filter compatible", "Song mods" },
                     new[] { s.HeadSongSwitch, s.HeadOnPlay, s.HeadOnStop, s.HeadExpression, s.HeadHonorific, s.HeadFilterCompatible, s.HeadSongMods });
        // Save logs (LogSaveButtonTests).   [AC-log-capture-1][AC-log-capture-4][AC-log-capture-9]
        Assert.Equal("Save the last hour of logs", LabelText(s.SaveLogsButton));
        Assert.Equal("Saves the last hour of Cue-cumber's lines from dalamud.log as Cue-cumber <date>.log, for a bug report. Folder paths are shortened, and nothing is sent anywhere. For detailed lines, set Dalamud's log level to Debug in /xldev.", s.SaveLogsHelp);
        // Settings tabs.   [AC-settings-tabs-1][AC-settings-tabs-8]
        Assert.Equal(new[] { "Mods", "Playback", "Character", "Advanced", "Help" },
                     new[] { LabelText(s.ModsTabItem), LabelText(s.PlaybackTabItem), LabelText(s.CharacterTabItem), LabelText(s.AdvancedTabItem), LabelText(Strings.Tour.HelpTabItem) });
        Assert.Equal("Choose a folder for the log", s.LogFolderTitle);
        Assert.Equal("Saving the log\u2026", s.SavingLogs);
        Assert.Equal("Saved {0} ({1} lines).", s.LogSavedFmt);
        Assert.Equal("Couldn't find dalamud.log, so no log was saved.", s.LogNotFound);
        Assert.Equal("Couldn't save the log: {0}", s.LogSaveFailedFmt);
        // Combo labels (ExpressionEmoteTests/StopEmoteTests picker ids).
        Assert.Equal("Emote###emote", s.EmoteCombo);
        Assert.Equal("Emote###stopemote", s.StopEmoteCombo);
        Assert.Equal("Expression###expressionemote", s.ExpressionCombo);
        // Checkbox and slider labels (CompatEnergyPlaytimeTests, EnergyRangeSettingTests, StopEmoteTests, ExpressionEmoteTests).
        Assert.Equal(Messages.AutoFilterCompatibleLabel, LabelText(s.AutoFilterCompatibleCheck));
        Assert.Equal(Messages.CompatibleEnergyRangeLabel, LabelText(s.EnergyRangeSlider));
        Assert.Equal(Messages.StopEmoteLabel, LabelText(s.StopEmoteCheck));
        Assert.Equal(Messages.ExpressionEmoteLabel, LabelText(s.ExpressionEmoteCheck));
        // Titles and command help, as before.
        Assert.Equal($"Cue-cumber (build {Plugin.BuildNumber})", m.TitleText);
        Assert.Equal("Cue-cumber settings", s.Title);
        Assert.Equal("/pickles: open or close the window \u00B7 /pickles play | next | prev | stop: control the queue \u00B7 /pickles effects: Effects \u00B7 /pickles config: settings", CommandParser.HelpText);
        Assert.Equal("Open Cue-cumber. '/pickles play|next|prev|stop' control the queue, '/pickles config' opens settings. '/pickles effects' opens Effects.", Strings.Command.XlHelp);
        Assert.Equal("Step 1 of 6", Strings.Tour.Counters[0]);
        // Format and the now-playing state texts.
        var t = TimeSpan.FromSeconds(65);
        Assert.Equal("Total 1:05", Format.Total(t, 0));
        Assert.Equal("Total 1:05 + 2 unknown", Format.Total(t, 2));
        Assert.Equal("1:05 left", Format.Left(t));
        Assert.Equal("1:05+ left", Format.Left(t, more: true));
        Assert.Equal("?:?? left", Format.Left(null));
        Assert.Null(Format.TotalTooltip(0));
        Assert.Equal("1 song has no length in its name, so it isn't counted.", Format.TotalTooltip(1));
        Assert.Equal("3 songs have no length in their names, so they aren't counted.", Format.TotalTooltip(3));
        var p = Playback.PlaybackSnapshot.Initial;
        Assert.Equal("Playing", new NowPlayingViewModel(p with { State = Playback.PlaybackState.Playing, Length = t }).StateText);
        Assert.Equal("Playing (length unknown, use Next)", new NowPlayingViewModel(p with { State = Playback.PlaybackState.Playing }).StateText);
        Assert.Equal("Interrupted", new NowPlayingViewModel(p with { State = Playback.PlaybackState.Interrupted }).StateText);
        Assert.Equal("Switching, redraw in 3 s", new NowPlayingViewModel(p with { State = Playback.PlaybackState.Switching, RedrawIn = TimeSpan.FromSeconds(2.2) }).StateText);
        var stopping = new NowPlayingViewModel(p with { State = Playback.PlaybackState.Switching, Stopping = true, RedrawIn = TimeSpan.FromSeconds(1) });
        Assert.Equal("Stopping, redraw in 1 s", stopping.StateText);
        Assert.Equal("Stopping", stopping.Title);
    }
}

/// <summary>A small C# string-literal reader for the source scans: regular, verbatim and interpolated literals, holes scanned recursively.</summary>
internal static class CsLiterals
{
    internal sealed record Lit(int Offset, int Line, string Text);

    public static List<Lit> Scan(string src)
    {
        var list = new List<Lit>();
        int i = 0;
        Code(src, ref i, list, hole: false);
        return list.Select(l => l with { Line = src[..l.Offset].Count(c => c == '\n') + 1 }).OrderBy(l => l.Offset).ToList();
    }

    // Reads code; inside an interpolation hole, returns just after the hole's closing brace.
    private static void Code(string s, ref int i, List<Lit> list, bool hole)
    {
        int depth = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*') { int e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); i = e < 0 ? s.Length : e + 2; continue; }
            if (c == '\'') { i++; while (i < s.Length && s[i] != '\'') { if (s[i] == '\\') i++; i++; } i++; continue; }
            int p = i;
            bool interp = false, verbatim = false;
            while (p < s.Length && (s[p] == '$' || s[p] == '@')) { if (s[p] == '$') interp = true; else verbatim = true; p++; }
            if (p < s.Length && s[p] == '"')
            {
                int start = i;
                i = p + 1;
                var text = new StringBuilder();
                while (i < s.Length)
                {
                    char d = s[i];
                    if (d == '"')
                    {
                        if (verbatim && i + 1 < s.Length && s[i + 1] == '"') { text.Append('"'); i += 2; continue; }
                        i++;
                        break;
                    }
                    if (!verbatim && d == '\\') { text.Append(Escape(s, ref i)); continue; }
                    if (interp && d == '{')
                    {
                        if (i + 1 < s.Length && s[i + 1] == '{') { text.Append('{'); i += 2; continue; }
                        i++;
                        Code(s, ref i, list, hole: true);
                        text.Append('\u0001');
                        continue;
                    }
                    if (interp && d == '}' && i + 1 < s.Length && s[i + 1] == '}') { text.Append('}'); i += 2; continue; }
                    text.Append(d);
                    i++;
                }
                list.Add(new Lit(start, 0, text.ToString()));
                continue;
            }
            if (hole)
            {
                if (c == '{') depth++;
                else if (c == '}') { if (depth == 0) { i++; return; } depth--; }
            }
            i = p == i ? i + 1 : p;
        }
    }

    private static string Escape(string s, ref int i)
    {
        char e = i + 1 < s.Length ? s[i + 1] : '\\';
        i += 2;
        switch (e)
        {
            case 'n': return "\n";
            case 'r': return "\r";
            case 't': return "\t";
            case '0': return "\0";
            case 'a': return "\a";
            case 'b': return "\b";
            case 'f': return "\f";
            case 'v': return "\v";
            case 'u':
            {
                string hex = s.Substring(i, 4);
                i += 4;
                return ((char)Convert.ToInt32(hex, 16)).ToString();
            }
            case 'U':
            {
                string hex = s.Substring(i, 8);
                i += 8;
                return char.ConvertFromUtf32(Convert.ToInt32(hex, 16));
            }
            case 'x':
            {
                int n = 0;
                while (n < 4 && i + n < s.Length && Uri.IsHexDigit(s[i + n])) n++;
                string hex = s.Substring(i, n);
                i += n;
                return ((char)Convert.ToInt32(hex, 16)).ToString();
            }
            default: return e.ToString();
        }
    }
}
