using System;
using System.Collections.Generic;
using PicklesPlayback.Library;

namespace PicklesPlayback.Playback;

/// <summary>Queue, saved-queue and settings edits from the UI, applied by the controller on the framework thread.</summary>
public abstract record EditCommand
{
    public sealed record AddToQueue(IReadOnlyList<SongKey> Keys) : EditCommand;
    public sealed record MoveEntry(Guid EntryId, int Delta) : EditCommand;
    public sealed record MoveEntryTo(Guid EntryId, int Index) : EditCommand;
    public sealed record SortQueue(SongSort By, bool Descending) : EditCommand;
    /// <summary>Auto mix: reorders the songs still to play by key, BPM and the chosen energy shape.</summary>
    public sealed record AutoMixQueue : EditCommand;
    /// <summary>How the energy moves through an Auto mix. Only the setting: it never mixes by itself.</summary>
    public sealed record SetAutoMixShape(MixShape Shape) : EditCommand;
    public sealed record QueueNext(IReadOnlyList<SongKey> Keys) : EditCommand;
    /// <summary>Inserts the songs as a block before this entry, or at the end when null or gone.</summary>
    public sealed record InsertBefore(IReadOnlyList<SongKey> Keys, Guid? Before) : EditCommand;
    public sealed record RemoveEntry(Guid EntryId) : EditCommand;
    public sealed record ClearQueue : EditCommand;
    public sealed record SaveQueueAs(string Name, bool Overwrite) : EditCommand;
    public sealed record LoadQueue(string Name) : EditCommand;
    public sealed record AppendQueue(string Name) : EditCommand;
    public sealed record DeleteSavedQueue(string Name) : EditCommand;
    public sealed record SetDelay(float Seconds) : EditCommand;
    public sealed record SetPlayEmoteEnabled(bool Enabled) : EditCommand;
    public sealed record SetPlayEmoteId(int EmoteId) : EditCommand;
    public sealed record SetStopEmoteEnabled(bool Enabled) : EditCommand;
    public sealed record SetStopEmoteId(int EmoteId) : EditCommand;
    public sealed record SetExpressionEmoteEnabled(bool Enabled) : EditCommand;
    public sealed record SetExpressionEmoteId(int EmoteId) : EditCommand;
    public sealed record SetAutoFilterCompatible(bool Enabled) : EditCommand;
    /// <summary>Show the playing song as the DJ's Honorific title.</summary>
    public sealed record SetHonorificTitle(bool Enabled) : EditCommand;
    /// <summary>Show that title above the name (Honorific's prefix) instead of below it.</summary>
    public sealed record SetHonorificTitleAbove(bool Above) : EditCommand;
    /// <summary>Scroll the playing song's title above the DJ's head (docs/design/title-scroller.md).</summary>
    public sealed record SetTitleVfx(bool Enabled) : EditCommand;
    /// <summary>Settings: the experimental song swap (docs/design/song-swap.md).</summary>
    public sealed record SetSongSwap(bool Enabled) : EditCommand;
    /// <summary>Settings: renew Player Sync's token when the main window opens (docs/design/player-sync-token-refresh.md).</summary>
    public sealed record SetRenewPlayerSyncToken(bool Enabled) : EditCommand;
    /// <summary>Settings: dances and VFX without a redraw, its mode and chosen emote (docs/design/dance-vfx-swap.md).</summary>
    public sealed record SetCueSwap(bool Enabled) : EditCommand;
    public sealed record SetCueSwapMode(DanceRerunMode Mode) : EditCommand;
    public sealed record SetCueSwapEmoteId(int EmoteId) : EditCommand;
    public sealed record SetCompatibleEnergyRange(int Range) : EditCommand;
    /// <summary>Headphone mode's volume, 0..100 %. Only the setting: the preview itself never goes through the controller.</summary>
    public sealed record SetPreviewVolume(int Percent) : EditCommand;
    public sealed record SetSongMods(IReadOnlyList<string> ModDirectories) : EditCommand;
    /// <summary>Full = look through every installed mod for song mods; otherwise re-read the chosen ones.</summary>
    public sealed record Rescan(bool Full) : EditCommand;
    /// <summary>Sets the DJ's energy (1..10) for these songs, or clears it when null.</summary>
    public sealed record SetEnergyOverride(IReadOnlyList<SongKey> Keys, int? Energy) : EditCommand;
    /// <summary>
    /// The dance &amp; VFX mods ticked in Settings, in order (the hand-ticked set): a mod added from the panel and not listed
    /// stays, a listed one becomes ticked, and an un-ticked one queued songs still use for a dance stays as panel-added.
    /// </summary>
    public sealed record SetCueMods(IReadOnlyList<string> ModDirectories) : EditCommand;
    /// <summary>The DJ's role for a group of a ticked dance &amp; VFX mod; null goes back to the guess.</summary>
    public sealed record SetCueRole(string ModDirectory, string GroupName, CueRole? Role) : EditCommand;
    public sealed record SetCueRerunEmote(bool Enabled) : EditCommand;
    /// <summary>Edits the dances &amp; VFX cue of these queue entries.</summary>
    internal sealed record EditCue(IReadOnlyList<Guid> EntryIds, CueEdit Edit) : EditCommand;
    /// <summary>
    /// A dance picked or dropped in the panel for these songs: its mod is added from the panel when needed, the dances
    /// it replaces go (<paramref name="Replace"/>, Single groups), and it counts as recently used once set.
    /// </summary>
    internal sealed record PickDance(IReadOnlyList<Guid> EntryIds, CueChange Change, bool Replace, bool AddToCurrent = false) : EditCommand;
    /// <summary>A Multi dance group's checkbox, per song; <paramref name="Used"/> is the dance ticked on (recently used once set).</summary>
    internal sealed record ToggleDance(IReadOnlyList<(Guid EntryId, CueChange Change)> Edits, DanceKey? Used) : EditCommand;
    /// <summary>The panel's refresh button: read every installed mod's dances again.</summary>
    public sealed record RescanDances : EditCommand;
    /// <summary>The panel opened: the list of installed dances is wanted from now on.</summary>
    public sealed record WantDanceIndex : EditCommand;
    /// <summary>Writes the playing entry's dances &amp; VFX now and redraws (the song restarts).</summary>
    public sealed record ApplyCueNow(Guid EntryId) : EditCommand;
    /// <summary>The feature tour was finished or skipped.</summary>
    public sealed record MarkTourSeen : EditCommand;

    /// <summary>The Dances &amp; VFX notice was closed, or Settings was opened: it never shows again.</summary>
    public sealed record MarkCueNoticeSeen : EditCommand;
}
