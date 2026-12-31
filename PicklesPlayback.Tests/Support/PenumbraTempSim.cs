using PicklesPlayback.Logging;
using PicklesPlayback.Penumbra;

namespace PicklesPlayback.Tests.Support;

/// <summary>
/// A small model of Penumbra's saved and temporary mod settings behind GateRecorder.Respond, following Penumbra's
/// source. A read honours its ignoreTemporary and ignoreInheritance flags, and returns a temporary setting when its Lock
/// is at most 0 or equals the caller's key, else the saved one. A temporary write is refused (19) over another caller's
/// positive lock and stores the map as given. RemoveAll drops only entries whose Lock equals the key. Saved settings
/// change only through Save and SaveIn, so any change to them is a bug.
/// </summary>
internal sealed class PenumbraTempSim
{
    internal sealed record Settings(bool Enabled, int Priority, Dictionary<string, List<string>> Options)
    {
        public string Describe() => $"{Enabled}/{Priority}/" + string.Join(";", Options.OrderBy(o => o.Key, StringComparer.Ordinal)
                                                                                      .Select(o => o.Key + "=" + string.Join(",", o.Value)));
    }

    internal sealed record Temp(Settings Settings, int Lock, string Source);

    public static readonly Guid C1 = new("11111111-2222-3333-4444-555555555555");
    public static readonly Guid C2 = new("66666666-7777-8888-9999-aaaaaaaaaaaa");

    public GateRecorder Gate { get; } = new();
    public FakeLog Log { get; } = new();
    public Guid PlayerCollection { get; set; } = C1;
    public bool CharacterValid { get; set; } = true;
    public HashSet<string> Mods { get; } = new(StringComparer.Ordinal);
    public Dictionary<(Guid, string), Settings> Saved { get; } = new();
    public Dictionary<(Guid, string), Temp> Temps { get; } = new();
    /// <summary>Saved settings that come from a parent collection: hidden when the read ignores inheritance.</summary>
    public HashSet<(Guid, string)> Inherited { get; } = new();
    /// <summary>A label answered with this code instead of the model.</summary>
    public Dictionary<string, int> Codes { get; } = new();
    /// <summary>Labels that throw.</summary>
    public HashSet<string> Throws { get; } = new(StringComparer.Ordinal);
    public int Redraws { get; private set; }
    /// <summary>Temporary mods by collection and tag: what each maps, and its priority.</summary>
    public Dictionary<(Guid, string), (Dictionary<string, string> Files, int Priority)> TempMods { get; } = new();

    /// <summary>
    /// Opt-in: a mod's groups and their defaults. For a registered mod, a read fills every group a setting leaves out
    /// with its default (as Penumbra does); other mods read as stored.
    /// </summary>
    public Dictionary<string, Dictionary<string, List<string>>> Structure { get; } = new(StringComparer.Ordinal);

    public PenumbraTempSim() => Gate.Respond = Respond;

    public PenumbraIpc Ipc() => new(Gate.Create(), Log);

    public static Dictionary<string, List<string>> Map(params (string Group, string[] Options)[] groups) =>
        groups.ToDictionary(g => g.Group, g => g.Options.ToList(), StringComparer.Ordinal);

    public void Save(string mod, bool enabled, int priority, params (string Group, string Option)[] options) =>
        SaveIn(PlayerCollection, mod, enabled, priority, options);

    public void SaveIn(Guid c, string mod, bool enabled, int priority, params (string Group, string Option)[] options)
    {
        Mods.Add(mod);
        Saved[(c, mod)] = new Settings(enabled, priority, options.ToDictionary(o => o.Group, o => new List<string> { o.Option }, StringComparer.Ordinal));
    }

    public void TempOf(string mod, int lockKey, string source, bool enabled, params (string Group, string Option)[] options)
    {
        Mods.Add(mod);
        Temps[(PlayerCollection, mod)] = new Temp(new Settings(enabled, 0, options.ToDictionary(o => o.Group, o => new List<string> { o.Option }, StringComparer.Ordinal)), lockKey, source);
    }

    /// <summary>Penumbra's own UI editing a mod that shows a temporary setting: the entry changes in place, keeping Lock and Source.</summary>
    public void PlayerEdit(string mod, string group, string option)
    {
        var t = Temps[(PlayerCollection, mod)];
        var map = new Dictionary<string, List<string>>(t.Settings.Options, StringComparer.Ordinal) { [group] = new List<string> { option } };
        Temps[(PlayerCollection, mod)] = t with { Settings = t.Settings with { Options = map } };
    }

    /// <summary>Penumbra reloading the mod: every temporary setting on it goes.</summary>
    public void DropTemporary(string mod)
    {
        foreach (var k in Temps.Keys.Where(k => k.Item2 == mod).ToList()) Temps.Remove(k);
    }

    public string SavedState() => string.Join(" | ", Saved.OrderBy(s => s.Key.Item2, StringComparer.Ordinal).ThenBy(s => s.Key.Item1)
                                                         .Select(s => $"{s.Key.Item1}/{s.Key.Item2}:{s.Value.Describe()}"));

    public IEnumerable<(string Label, object?[] Args)> Calls(string label) => Gate.Invocations.Where(i => i.Label == label);

    public IEnumerable<(Guid Collection, string Mod, (bool Inherit, bool Enabled, int Priority, IReadOnlyDictionary<string, IReadOnlyList<string>> Options) Wire, string Source, int Key)> Writes() =>
        Calls(PenumbraIpc.LabelSetTemporaryModSettings).Select(i =>
            ((Guid)i.Args[0]!, (string)i.Args[1]!, ((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>))i.Args[3]!, (string)i.Args[4]!, (int)i.Args[5]!));

    private object? Respond(string label, object?[] a)
    {
        if (Throws.Contains(label)) throw new InvalidOperationException($"IPC not ready: {label} {(a.Length > 0 ? a[0] : null)}");
        bool coded = Codes.TryGetValue(label, out int code);
        switch (label)
        {
            case PenumbraIpc.LabelGetCollectionForObject:
                return (CharacterValid, true, (PlayerCollection, "Collection"));
            case PenumbraIpc.LabelGetCurrentModSettingsWithTemp:
            {
                var (c, mod, ignoreInheritance, ignoreTemporary, key) = ((Guid)a[0]!, (string)a[1]!, (bool)a[3]!, (bool)a[4]!, (int)a[5]!);
                if (coded) return (code, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)null);
                if (!Mods.Contains(mod)) return (3, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)null);
                if (!ignoreTemporary && Temps.TryGetValue((c, mod), out var t) && (t.Lock <= 0 || t.Lock == key))
                    return (0, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)(t.Settings.Enabled, t.Settings.Priority, Filled(mod, t.Settings.Options), false, true));
                bool inherited = Inherited.Contains((c, mod));
                if (Saved.TryGetValue((c, mod), out var s) && !(inherited && ignoreInheritance))
                    return (0, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)(s.Enabled, s.Priority, Filled(mod, s.Options), inherited, false));
                return (0, ((bool, int, Dictionary<string, List<string>>, bool, bool)?)null);
            }
            case PenumbraIpc.LabelSetTemporaryModSettings:
            {
                var (c, mod, wire, source, key) = ((Guid)a[0]!, (string)a[1]!, ((bool, bool, int, IReadOnlyDictionary<string, IReadOnlyList<string>>))a[3]!, (string)a[4]!, (int)a[5]!);
                if (coded) return code;
                if (!Mods.Contains(mod)) return 3;
                if (Temps.TryGetValue((c, mod), out var t) && t.Lock > 0 && t.Lock != key) return 19;
                var map = wire.Item4.ToDictionary(o => o.Key, o => o.Value.ToList(), StringComparer.Ordinal);
                Temps[(c, mod)] = new Temp(new Settings(wire.Item2, wire.Item3, map), key, source);
                return 0;
            }
            case PenumbraIpc.LabelRemoveAllTemporaryModSettings:
            {
                var (c, key) = ((Guid)a[0]!, (int)a[1]!);
                if (coded) return code;
                var mine = Temps.Keys.Where(k => k.Item1 == c && Temps[k].Lock == key).ToList();
                foreach (var k in mine) Temps.Remove(k);
                return mine.Count > 0 ? 0 : 1;
            }
            case PenumbraIpc.LabelQueryTemporaryModSettings:
            {
                var (c, mod, key) = ((Guid)a[0]!, (string)a[1]!, (int)a[3]!);
                if (coded) return (code, ((bool, bool, int, Dictionary<string, List<string>>)?)null, "");
                if (!Mods.Contains(mod)) return (3, ((bool, bool, int, Dictionary<string, List<string>>)?)null, "");
                if (!Temps.TryGetValue((c, mod), out var t)) return (0, ((bool, bool, int, Dictionary<string, List<string>>)?)null, "");
                if (t.Lock > 0 && t.Lock != key) return (19, ((bool, bool, int, Dictionary<string, List<string>>)?)null, "");
                return (0, ((bool, bool, int, Dictionary<string, List<string>>)?)(false, t.Settings.Enabled, t.Settings.Priority, Copy(t.Settings.Options)), t.Source);
            }
            case PenumbraIpc.LabelRemoveTemporaryModSettings:
            {
                // Penumbra's lock rule: an entry locked by another key stays; an unlocked one goes, whoever set it.
                var (c, mod, key) = ((Guid)a[0]!, (string)a[1]!, (int)a[3]!);
                if (coded) return code;
                if (!Mods.Contains(mod)) return 3;
                if (!Temps.TryGetValue((c, mod), out var t)) return 1;
                if (t.Lock > 0 && t.Lock != key) return 19;
                Temps.Remove((c, mod));
                return 0;
            }
            case PenumbraIpc.LabelAddTemporaryMod:
                if (coded) return code;
                TempMods[((Guid)a[1]!, (string)a[0]!)] = ((Dictionary<string, string>)a[2]!, (int)a[4]!);
                return 0;
            case PenumbraIpc.LabelRemoveTemporaryMod:
                if (coded) return code;
                return TempMods.TryGetValue(((Guid)a[1]!, (string)a[0]!), out var tm) && tm.Priority == (int)a[2]! && TempMods.Remove(((Guid)a[1]!, (string)a[0]!)) ? 0 : 1;
            case PenumbraIpc.LabelRedrawObject:
                Redraws++;
                return null;
            case PenumbraIpc.LabelRemoveTemporaryModAll:   // an effect try's mod: none here
                return coded ? code : 1;
            default:
                throw new NotSupportedException("unexpected gate in the sim: " + label);
        }
    }

    private Dictionary<string, List<string>> Filled(string mod, Dictionary<string, List<string>> map)
    {
        var copy = Copy(map);
        if (Structure.TryGetValue(mod, out var groups))
            foreach (var (g, d) in groups)
                if (!copy.Keys.Any(k => string.Equals(k, g, StringComparison.OrdinalIgnoreCase))) copy[g] = d.ToList();
        return copy;
    }

    private static Dictionary<string, List<string>> Copy(Dictionary<string, List<string>> map) =>
        map.ToDictionary(o => o.Key, o => o.Value.ToList(), StringComparer.Ordinal);
}
