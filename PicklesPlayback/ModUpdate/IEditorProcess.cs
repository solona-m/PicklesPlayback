using System;
using System.Diagnostics;
using System.Linq;

namespace PicklesPlayback.ModUpdate;

/// <summary>Is the Pickles Playlist Editor open? It rewrites meta.json from memory, so updates wait for it to close.</summary>
public interface IEditorProcess
{
    bool Running();
}

internal sealed class EditorProcess : IEditorProcess
{
    private static readonly string[] Names = ["Pickles Playlist Editor", "PicklesPlaylistEditor", "Pickles-Playlist-Editor"];

    public bool Running()
    {
        foreach (var name in Names)
        {
            var found = Process.GetProcessesByName(name);
            bool any = found.Length > 0;
            foreach (var p in found) p.Dispose();
            if (any) return true;
        }
        return false;
    }
}
