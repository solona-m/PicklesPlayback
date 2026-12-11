using Dalamud.Plugin.Services;

namespace PicklesPlayback.Playback;

/// <summary>The local player from Dalamud. Framework thread only.</summary>
internal sealed class DalamudGameState(IClientState clientState, IObjectTable objects) : IGameState
{
    public bool PlayerPresent => clientState.IsLoggedIn && objects.LocalPlayer != null;

    public bool LoggedIn => clientState.IsLoggedIn;
}
