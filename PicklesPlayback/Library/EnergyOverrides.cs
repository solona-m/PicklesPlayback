using System.Collections.Generic;

namespace PicklesPlayback.Library;

/// <summary>
/// The DJ's energy overrides, looked up by (mod, group, parsed base), so a song keeps its override when the editor adds
/// or changes a tag. Songs sharing a base in one group share one. Built once per change; no parsing here.
/// </summary>
internal sealed class EnergyOverrides
{
    public static readonly EnergyOverrides Empty = new(new Dictionary<(string, string, string), int>());

    private readonly Dictionary<(string Mod, string Group, string Base), int> map;

    private EnergyOverrides(Dictionary<(string, string, string), int> map) => this.map = map;

    public static EnergyOverrides From(IEnumerable<EnergyOverrideData> list)
    {
        var map = new Dictionary<(string, string, string), int>();
        foreach (var o in list)
            if (o != null && o.IsValid) map[(o.ModDirectory, o.GroupName, o.BaseName)] = o.Energy;
        return new EnergyOverrides(map);
    }

    public int Count => map.Count;

    public int? OverrideOf(string mod, string group, string parsedBase) =>
        map.TryGetValue((mod, group, parsedBase), out int e) ? e : null;

    public int? OverrideOf(Song song) => OverrideOf(song.Key.ModDirectory, song.Key.GroupName, song.Parsed.Base);

    /// <summary>The override, else the name's tag.</summary>
    public int? EnergyOf(Song song) => OverrideOf(song) ?? song.Parsed.Energy;
}
