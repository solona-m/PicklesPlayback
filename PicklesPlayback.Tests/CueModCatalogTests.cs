using PicklesPlayback.Library;
using PicklesPlayback.Tests.Support;
using Xunit;
using static PicklesPlayback.Tests.Support.ModFixtures;

namespace PicklesPlayback.Tests;

public class CueModCatalogTests : IDisposable
{
    private readonly ModFixtures mods = new();

    public void Dispose() => mods.Dispose();

    private ModReadResult Read(string dir) => ModReader.Read(mods.Root, dir, CancellationToken.None);

    /// <summary>The Pickles pack's shape: a Dances group with no Off, VFX groups with Off first, one-option groups.</summary>
    internal static void WritePickles(ModFixtures m, string dir = "Pickles") =>
        m.V4(dir, "DJ Pickles Base Mod Pack",
            Group("Required to Play Music", PlainOption("On")),
            Group("Dances", DanceOption("NoiraXIV: Maitake"), DanceOption("PA: Run It Down"), DanceOption("[Nyameru] Shuffle Slow")),
            Group("Flamethrower", Off(), VfxOption("Red"), VfxOption("Blue")),
            Group("Snow", Off(), VfxOption("Light"), VfxOption("Heavy")),
            Group("Idle", PlainOption("A"), PlainOption("B")));

    /// <summary>A mixed song mod: songs in a Single group, dances and VFX in Multi groups.</summary>
    internal static void WriteMixed(ModFixtures m, string dir = "Mixed") =>
        m.V4(dir, "other dj mod",
            Group("Songs", Off(), SongOption("Song A (00:01:00)", "a.scd")),
            DefaultsGroup("Dance Animations", "Multi", "1", DanceOption("Hips"), DanceOption("Spin", "chara/human/c0101/animation/a0001/bt_common/emote/other.pap")),
            TypedGroup("VFX Options", "Multi", VfxOption("Lasers"), VfxOption("Smoke")));

    private static CueModData Tick(string dir, params (string Group, CueRole Role)[] roles) =>
        new() { ModDirectory = dir, Roles = roles.Select(r => new CueRoleData { GroupName = r.Group, Role = r.Role }).ToList() };

    private CueModCatalog Build(Func<string, bool> isSongMod, params CueModData[] ticked) =>
        CueModCatalog.Build(ticked.Select(t => t.ModDirectory).Distinct().Where(d => Directory.Exists(Path.Combine(mods.Root, d)))
                                  .ToDictionary(d => d, Read), ticked, isSongMod);

    [Fact] // [AC-dances-vfx-2]
    public void CueModCatalog_GuessesRoles_Locked_DefaultOptions_DanceMods_IsSongMod()
    {
        WritePickles(mods);
        WriteMixed(mods);
        var c = Build(d => d == "Mixed", Tick("Pickles"), Tick("Mixed"));
        var p = c.Mod("Pickles")!;
        Assert.False(p.IsSongMod);
        Assert.Equal(new[] { CueRole.LeaveAlone, CueRole.Dance, CueRole.Vfx, CueRole.Vfx, CueRole.LeaveAlone }, p.Groups.Select(g => g.Role));
        Assert.Equal(new[] { true, false, false, false, false }, p.Groups.Select(g => g.Locked));
        var dances = p.Group("Dances")!;
        Assert.Null(dances.OffOption);   // every option has files: no Off
        Assert.False(dances.HasOff);
        Assert.Equal(new[] { "NoiraXIV: Maitake" }, dances.DefaultOptions);
        Assert.Equal("Off", p.Group("Flamethrower")!.OffOption);
        var mixed = c.Mod("Mixed")!;
        Assert.True(mixed.IsSongMod);
        Assert.True(mixed.Group("Songs")!.Locked);
        Assert.Equal(CueRole.LeaveAlone, mixed.Group("Songs")!.Role);
        var anim = mixed.Group("Dance Animations")!;
        Assert.Equal((CueRole.Dance, GroupType.Multi), (anim.Role, anim.Type));
        Assert.True(anim.HasOff);   // Multi: choosing nothing is Off
        Assert.Equal(new[] { "Hips" }, anim.DefaultOptions);
        Assert.Equal(new[] { "Pickles", "Mixed" }, c.DanceMods.Select(m => m.Directory));
        Assert.Equal(2, c.DanceGroups.Count);
        Assert.Equal(3, c.VfxGroups.Count);
        Assert.All(p.Groups.Where(g => !g.Locked), g => Assert.True(g.Guessed));
    }

    [Fact] // [AC-dances-vfx-2]
    public void CueModCatalog_OverridesPerModAndGroup()
    {
        WritePickles(mods);
        WritePickles(mods, "Pickles2");
        var c = Build(_ => false,
            Tick("Pickles", ("Idle", CueRole.Dance), ("Required to Play Music", CueRole.Vfx), ("Snow", CueRole.LeaveAlone)),
            Tick("Pickles2"));
        var p = c.Mod("Pickles")!;
        Assert.Equal(CueRole.Dance, p.Group("Idle")!.Role);
        Assert.False(p.Group("Idle")!.Guessed);
        Assert.Equal(CueRole.LeaveAlone, p.Group("Idle")!.Guess);
        Assert.Equal(CueRole.LeaveAlone, p.Group("Required to Play Music")!.Role);   // locked: override ignored
        Assert.Equal(CueRole.LeaveAlone, p.Group("Snow")!.Role);
        Assert.Equal(CueRole.LeaveAlone, c.Mod("Pickles2")!.Group("Idle")!.Role);   // per mod
        Assert.Equal(CueRole.Vfx, c.Mod("Pickles2")!.Group("Snow")!.Role);
        // A mod that isn't installed is left out of the catalog but stays ticked.
        var missing = Build(_ => false, Tick("Pickles"), Tick("Gone"));
        Assert.Equal(new[] { "Pickles" }, missing.Mods.Select(m => m.Directory));
        Assert.True(missing.IsTicked("Gone"));
    }

    [Fact] // [AC-cue-all-dances-13] [EDGE-cue-all-dances-42]
    public void Build_AutoTickedMod_OnlyDanceGroupsActive_OthersLockedLeaveAlone_OverridesIgnored_HandTickedUnchanged()
    {
        WritePickles(mods);
        WritePickles(mods, "Pickles2");
        var auto = Tick("Pickles", ("Snow", CueRole.Vfx), ("Idle", CueRole.Dance));
        auto.AutoTicked = true;
        var c = Build(_ => false, auto, Tick("Pickles2"));
        var p = c.Mod("Pickles")!;
        Assert.Equal(CueRole.Dance, p.Group("Dances")!.Role);
        Assert.All(p.Groups.Where(g => g.Name != "Dances"), g => Assert.Equal((CueRole.LeaveAlone, true), (g.Role, g.Locked)));
        Assert.Equal(new[] { "Dances" }, c.DanceGroups.Where(g => g.Mod == "Pickles").Select(g => g.Name));
        Assert.DoesNotContain(c.VfxGroups, g => g.Mod == "Pickles");
        Assert.Equal(2, c.VfxGroups.Count(g => g.Mod == "Pickles2"));   // hand-ticked: as before
        Assert.Equal(2, auto.Roles.Count);                              // overrides kept for a later tick
    }

    [Fact] // [AC-dances-vfx-1]
    public void CueModCatalog_Suggest_SongModsWith1Plus_ModsWith2Plus()
    {
        WritePickles(mods);
        WriteMixed(mods);
        mods.V4("OneDance", "One dance", Group("Dance", DanceOption("A"), DanceOption("B")));
        mods.V4("SongOneDance", "Song and dance", Group("Songs", Off(), SongOption("S", "s.scd")), Group("Dance", DanceOption("A"), DanceOption("B")));
        mods.V4("SongOnly", "Song only", Group("Songs", Off(), SongOption("S", "s.scd")));
        Assert.True(CueModCatalog.Suggested(Read("Pickles")));
        Assert.True(CueModCatalog.Suggested(Read("Mixed")));
        Assert.False(CueModCatalog.Suggested(Read("OneDance")));
        Assert.True(CueModCatalog.Suggested(Read("SongOneDance")));
        Assert.False(CueModCatalog.Suggested(Read("SongOnly")));
        // The scan lists every mod with a dance or VFX group as a candidate; none is ticked by it.
        var list = new Dictionary<string, string> { ["Pickles"] = "p", ["OneDance"] = "o", ["SongOnly"] = "s" };
        var scan = SongModScanner.Scan(mods.Root, list, null, CancellationToken.None);
        Assert.Equal(new[] { "OneDance", "Pickles" }, scan.Cues.Select(m => m.ModDirectory));
    }

    [Fact] // [EDGE-dances-vfx-73]
    public void CueModCatalog_OffRule_UsesHasFiles_SongFindOffUnchanged()
    {
        mods.V4("M", "M", Group("G", ManipOption("Glow"), EmptyOption("Nothing"), VfxOption("Fire")));
        var read = Read("M");
        var c = Build(_ => false, Tick("M"));
        Assert.Equal("Nothing", c.Find("M", "G")!.OffOption);   // the Manipulations-only option changes the game: not Off
        Assert.Equal("Glow", read.Groups[0].OffOption);         // the song rule: the first option without .scd, unchanged
        mods.V4("N", "N", Group("G", ManipOption("Glow"), VfxOption("Fire")));
        Assert.Null(Build(_ => false, Tick("N")).Find("N", "G")!.OffOption);
        // An option named Off (any case, trimmed) wins even when it has files; Multi groups have no Off option.
        var named = new[] { new CueOption("Glow", Array.Empty<string>(), false), new CueOption(" off ", Array.Empty<string>(), true) };
        Assert.Equal(" off ", CueModCatalog.OffOf(GroupType.Single, named));
        Assert.Null(CueModCatalog.OffOf(GroupType.Multi, named));
    }

    [Theory] // [AC-dances-vfx-5]
    [InlineData("PA: Run It Down", "PA", "Run It Down")]
    [InlineData("[Nyameru] Shuffle Slow", "Nyameru", "Shuffle Slow")]
    [InlineData("NoiraXIV: Maitake", "NoiraXIV", "Maitake")]
    [InlineData("Maitake", null, "Maitake")]
    [InlineData("Time: 10:30", "Time", "10:30")]
    [InlineData("A very long creator name that goes on: x", null, "A very long creator name that goes on: x")]
    [InlineData("[]x", null, "[]x")]
    [InlineData(": x", null, ": x")]
    public void CueNames_Split_CreatorPrefixes(string name, string? creator, string rest) =>
        Assert.Equal((creator, rest), CueNames.Split(name));
}
