using PicklesPlayback.Library;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Tests.Support;

/// <summary>Cue catalogs built in memory, shaped like the user's mods.</summary>
internal static class CueFixtures
{
    public const string DancePap = "chara/human/c0101/animation/a0001/bt_common/emote/dance_male_loop.pap";
    public const string OtherPap = "chara/human/c0101/animation/a0001/bt_common/emote/other.pap";

    public static CueOption Dance(string name, string pap = DancePap) => new(name, new[] { pap }, true, Refreshable: true);
    public static CueOption Vfx(string name) => new(name, Array.Empty<string>(), true, Refreshable: true);
    public static CueOption Empty(string name) => new(name, Array.Empty<string>(), false, Refreshable: true);

    public static CueGroup Group(string mod, string name, CueRole role, GroupType type, params CueOption[] options)
    {
        var off = CueModCatalog.OffOf(type, options);
        var defaults = type == GroupType.Single ? new[] { options[0].Name } : Array.Empty<string>();
        return new CueGroup(mod, name, type, role, false, true, options, off, defaults, role);
    }

    /// <summary>Pickles: Dances (Single, no Off), Flamethrower and Snow (Single, Off first).</summary>
    public static CueMod Pickles(string dir = "Pickles") => new(dir, "DJ Pickles Base Mod Pack", false, new[]
    {
        Group(dir, "Dances", CueRole.Dance, GroupType.Single, Dance("NoiraXIV: Maitake"), Dance("PA: Run It Down"), Dance("[Nyameru] Shuffle Slow")),
        Group(dir, "Flamethrower", CueRole.Vfx, GroupType.Single, Empty("Off"), Vfx("Red"), Vfx("Blue")),
        Group(dir, "Snow", CueRole.Vfx, GroupType.Single, Empty("Off"), Vfx("Light"), Vfx("Heavy")),
    });

    /// <summary>A mixed song mod's Multi Dance Animations and VFX Options (on by default: Hips).</summary>
    public static CueMod Mixed(bool isSongMod = true, string dir = "Mixed")
    {
        var anim = Group(dir, "Dance Animations", CueRole.Dance, GroupType.Multi, Dance("Hips"), Dance("Spin", OtherPap));
        return new(dir, "other dj mod", isSongMod, new[]
        {
            anim with { DefaultOptions = new[] { "Hips" } },
            Group(dir, "VFX Options", CueRole.Vfx, GroupType.Multi, Vfx("Lasers"), Vfx("Smoke"), new CueOption("Glow", Array.Empty<string>(), true, Refreshable: true)),
        });
    }

    public static CueModCatalog Catalog(params CueMod[] mods) => new(mods, mods.Select(m => m.Directory).ToList());

    public static CueChange Set(string mod, string group, params string[] options) => new(mod, group, options);

    public static Cue C(params CueChange[] changes) => new(changes);

    /// <summary>Initial values: each mod's state as given (null = no settings = disabled, defaults).</summary>
    public static CueValues Initial(CueModCatalog catalog, params (string Mod, ModState? State)[] states)
    {
        var map = states.ToDictionary(s => s.Mod, s => s.State);
        return CueValues.Of(catalog.Mods.Select(m =>
        {
            var (values, enabled) = CueValues.Resolve(map.GetValueOrDefault(m.Directory), m);
            return (values, enabled, m.Directory);
        }));
    }

    public static ModState On(params (string Group, string[] Options)[] sel) =>
        new(true, sel.ToDictionary(s => s.Group, s => (IReadOnlyList<string>)s.Options));
}
