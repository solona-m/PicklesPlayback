using System;

namespace PicklesPlayback.Interop;

/// <summary>The pure filters the cue-play hook applies before it records an emitter (docs/design/song-swap.md).</summary>
internal static class SongEmitterRules
{
    /// <summary>The file name (after the last '/') is bpm*.scd, ASCII case-insensitive: at least "bpm.scd".</summary>
    public static bool IsBpmScd(ReadOnlySpan<byte> path)
    {
        var name = path[(path.LastIndexOf((byte)'/') + 1)..];
        return name.Length >= 7
            && System.Text.Ascii.EqualsIgnoreCase(name[..3], "bpm"u8)
            && System.Text.Ascii.EqualsIgnoreCase(name[^4..], ".scd"u8);
    }

    /// <summary>The sound's caster is the local player: the listener's caster when it has one, else its draw object
    /// against the player's current DrawObject, or the previous one while its window is open (0 once closed).</summary>
    public static bool IsLocalCaster(nint caster, nint listenerDrawObject, nint player, nint playerDrawObject, nint previousDrawObject)
    {
        if (caster != 0) return player != 0 && caster == player;
        if (player == 0 || listenerDrawObject == 0) return false;
        return listenerDrawObject == playerDrawObject || (previousDrawObject != 0 && listenerDrawObject == previousDrawObject);
    }
}

/// <summary>
/// How long the local player's previous DrawObject still counts as the player's after a redraw replaced it: until
/// <see cref="Window"/> has passed, or the first capture through the new one, whichever comes first. After that the
/// game may reuse the freed address for someone else's draw object.
/// </summary>
internal sealed class DrawObjectWindow
{
    public static readonly TimeSpan Window = TimeSpan.FromSeconds(2);

    private nint previous;
    private TimeSpan changedAt;

    public void Changed(nint old, TimeSpan now)
    {
        previous = old;
        changedAt = now;
    }

    public void CapturedOnCurrent() => previous = 0;

    public nint Previous(TimeSpan now)
    {
        if (previous != 0 && now - changedAt >= Window) previous = 0;
        return previous;
    }
}
