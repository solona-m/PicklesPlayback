using System.Collections.Generic;
using PicklesPlayback.Library;
using System;
using System.Linq;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

/// <summary>Settings window state. The delay slider posts once, when the drag ends, so a drag doesn't save every frame.</summary>
internal sealed class SettingsViewModel(Action<EditCommand> post)
{
    private bool editing;

    public float Delay { get; private set; } = Configuration.DefaultDelaySeconds;

    /// <summary>Follows the saved value while the slider isn't being dragged.</summary>
    public void Sync(ControllerSnapshot s)
    {
        if (!editing) Delay = s.DelaySeconds;
    }

    public void DelayChanged(float value)
    {
        editing = true;
        Delay = Configuration.ClampDelay(value);
    }

    public void DelayDeactivated(ControllerSnapshot s)
    {
        if (!editing) return;
        editing = false;
        if (Delay != s.DelaySeconds) post(new EditCommand.SetDelay(Delay));
    }

    public void ToggleSongMod(ControllerSnapshot s, string directory)
    {
        var chosen = s.SongMods.Where(m => m.Selected).Select(m => m.Directory).ToList();
        if (!chosen.Remove(directory)) chosen.Add(directory);
        post(new EditCommand.SetSongMods(chosen));
    }

    public void Rescan(bool full) => post(new EditCommand.Rescan(full));

    /// <summary>Which song mod is followed for changes, and why; Warn lines are drawn in the warning colour.</summary>
    public static IReadOnlyList<(string Text, bool Warn)> FollowingText(ControllerSnapshot s)
    {
        var lines = new List<(string, bool)>
        {
            s.Following switch
            {
                { Origin: MainModOrigin.Registry } f => ($"Following changes to: {f.Name} (from Pickles Playlist Editor)", false),
                { } f => ($"Following changes to: {f.Name} (your song mod with the most songs)", false),
                null when s.SongMods.Any(m => m.Selected) => ("Not following changes: none of your song mods has songs right now.", false),
                null => ("Not following changes: no song mod chosen yet.", false),
            },
        };
        if (s.Following != null && s.SongMods.Count(m => m.Selected) > 1)
            lines.Add(("Other song mods are re-read along with it, or when you press Look for song mods again.", false));
        if (s.EditorNote != null) lines.Add((s.EditorNote, true));
        return lines;
    }
}
