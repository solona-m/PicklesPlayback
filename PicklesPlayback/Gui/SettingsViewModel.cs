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
}
