using System.Collections.Generic;

namespace PicklesPlayback.Library;

/// <summary>A mod's settings in one collection: enabled, and group name -> selected option names.</summary>
public sealed record ModState(bool Enabled, IReadOnlyDictionary<string, IReadOnlyList<string>> Selected)
{
    public string? SelectedIn(string group) =>
        Selected.TryGetValue(group, out var list) && list.Count > 0 ? list[0] : null;
}
