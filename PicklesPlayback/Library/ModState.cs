using System.Collections.Generic;

namespace PicklesPlayback.Library;

/// <summary>
/// A mod's settings in one collection: enabled, and group name -> selected option names. <see cref="Temporary"/>: the
/// settings in effect are a temporary setting (anyone's). <see cref="Priority"/>: the mod's priority there.
/// </summary>
public sealed record ModState(bool Enabled, IReadOnlyDictionary<string, IReadOnlyList<string>> Selected, bool Temporary = false, int Priority = 0)
{
    public string? SelectedIn(string group) =>
        Selected.TryGetValue(group, out var list) && list.Count > 0 ? list[0] : null;
}
