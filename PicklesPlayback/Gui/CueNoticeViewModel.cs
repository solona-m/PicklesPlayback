using System;
using PicklesPlayback.Playback;

namespace PicklesPlayback.Gui;

/// <summary>
/// The one-time Dances &amp; VFX notice at the top of the main window. The controller says whether it's due (no mod
/// ticked, not yet retired); the latch hides it in the click frame, before the controller's next update. Opening
/// Settings is a toggle, so the latch also makes a second click on the strip's button a no-op.
/// </summary>
internal sealed class CueNoticeViewModel(Action<EditCommand> post, Action openSettings)
{
    private bool dismissed;

    public bool Visible(ControllerSnapshot s) => !dismissed && s.ShowCueNotice;

    public void Close()
    {
        if (dismissed) return;
        dismissed = true;
        post(new EditCommand.MarkCueNoticeSeen());
    }

    public void OpenSettings()
    {
        if (dismissed) return;
        Close();
        openSettings();
    }
}
