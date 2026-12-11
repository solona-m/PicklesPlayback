using PicklesPlayback.Audio;
using PicklesPlayback.Gui;
using PicklesPlayback.Library;
using PicklesPlayback.Playback;
using Xunit;
using static PicklesPlayback.Tests.Support.WaveformFixtures;

namespace PicklesPlayback.Tests.Gui;

public class WaveformViewModelTests
{
    private sealed class FakeSource : IWaveformSource
    {
        public List<(Song? Song, string? Root)> Calls { get; } = new();
        public Func<Song?, WaveformLookup> Answer { get; set; } = _ => default;
        public WaveformLookup Get(Song? song, string? modRoot)
        {
            Calls.Add((song, modRoot));
            return Answer(song);
        }
    }

    private static readonly WaveformEnvelope Env = Of(120, 64, i => i * 3);
    private static readonly Guid Entry = Guid.NewGuid();

    private static SongLibrary Lib(params (string Option, string Source)[] opts)
    {
        var options = opts.Select(o => new OptionInfo(o.Option, new[] { "sound/a.scd" }, FileKinds.Song, null, true,
                                                      new Dictionary<string, string> { ["sound/a.scd"] = o.Source }))
                          .Prepend(new OptionInfo("Off", Array.Empty<string>())).ToList();
        var g = new SongGroup("M", "G", options, "Off");
        return new SongLibrary(new[] { new ModReadResult("M", "M", true, new[] { g }, Array.Empty<string>()) });
    }

    private static ControllerSnapshot Snap(SongLibrary lib, Song? playing, PlaybackState state = PlaybackState.Playing,
                                           TimeSpan? length = null, Guid? entry = null, string? root = "R") =>
        ControllerSnapshot.Initial with
        {
            Library = lib,
            ModRoot = root,
            Playback = PlaybackSnapshot.Initial with
            {
                State = state, CurrentEntryId = playing == null ? null : entry ?? Entry, Song = playing,
                Length = length ?? TimeSpan.FromSeconds(120),
            },
        };

    private static float Begin(WaveformViewModel vm, ControllerSnapshot s)
    {
        var nv = new NowPlayingViewModel(s.Playback, true);
        return vm.Begin(s, nv.ShowBar, nv.Indeterminate);
    }

    [Fact] // [AC-waveform-1]
    public void Begin_EnvelopeAndBarShown_Strip60()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var src = new FakeSource { Answer = _ => new WaveformLookup(Env, false) };
        var vm = new WaveformViewModel(src);
        Assert.Equal(WaveformViewModel.StripHeight, Begin(vm, Snap(lib, lib.Songs[0])));
        Assert.Equal(60f, WaveformViewModel.StripHeight);
        Assert.Equal("R", src.Calls[0].Root);
        Assert.NotNull(vm.Columns(400));
        Assert.Equal(200, vm.Columns(400)!.Count);
    }

    [Fact] // [AC-waveform-2]
    public void Begin_NoEnvelope_Zero_CardExtraZero()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var vm = new WaveformViewModel(new FakeSource());
        Assert.Equal(0f, Begin(vm, Snap(lib, lib.Songs[0])));
        Assert.Null(vm.Columns(400));
        Assert.Equal(0f, WaveformViewModel.CardExtra(0, 10));
        Assert.Equal(50f, WaveformViewModel.CardExtra(60, 10));   // replaces the 10 px bar
        Assert.Equal(0f, Begin(new WaveformViewModel(null), Snap(lib, lib.Songs[0])));   // no store at all
    }

    [Fact] // [EDGE-waveform-18]
    public void Begin_Indeterminate_Or_NoLength_Zero()
    {
        var lib = Lib(("S", "a.scd"));
        var src = new FakeSource { Answer = _ => new WaveformLookup(Env, false) };
        var vm = new WaveformViewModel(src);
        var unknown = Snap(lib, lib.Songs[0]) with { Playback = Snap(lib, lib.Songs[0]).Playback with { Length = null } };
        Assert.Equal(0f, Begin(vm, unknown));
        Assert.Equal(0f, Begin(vm, Snap(lib, lib.Songs[0], length: TimeSpan.Zero)));
    }

    [Fact] // [EDGE-waveform-19]
    public void Begin_Switching_Shows_StoppingIdleInterrupted_Zero()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var src = new FakeSource { Answer = _ => new WaveformLookup(Env, false) };
        Assert.Equal(60f, Begin(new WaveformViewModel(src), Snap(lib, lib.Songs[0], PlaybackState.Switching)));
        var stopping = Snap(lib, lib.Songs[0], PlaybackState.Switching);
        stopping = stopping with { Playback = stopping.Playback with { Stopping = true } };
        Assert.Equal(0f, Begin(new WaveformViewModel(src), stopping));
        Assert.Equal(0f, Begin(new WaveformViewModel(src), Snap(lib, lib.Songs[0], PlaybackState.Idle)));
        Assert.Equal(0f, Begin(new WaveformViewModel(src), Snap(lib, lib.Songs[0], PlaybackState.Interrupted)));
    }

    [Fact] // [EDGE-waveform-21]
    public void Begin_PendingAfterShown_Holds_ColumnsNull_ThenCollapses()
    {
        var lib = Lib(("A (00:02:00)", "a.scd"), ("B (00:02:00)", "b.scd"));
        var answers = new Dictionary<string, WaveformLookup> { ["a.scd"] = new(Env, false), ["b.scd"] = new(null, true) };
        var src = new FakeSource { Answer = s => answers[s!.SongFiles!["sound/a.scd"]] };
        var vm = new WaveformViewModel(src);
        Assert.Equal(60f, Begin(vm, Snap(lib, lib.Songs[0])));
        Assert.NotNull(vm.Columns(300));
        var b = Snap(lib, lib.Songs[1], entry: Guid.NewGuid());
        Assert.Equal(60f, Begin(vm, b));   // held while B is looked up
        Assert.Null(vm.Columns(300));     // blank: never A's waveform under B
        answers["b.scd"] = new(null, false);
        Assert.Equal(0f, Begin(vm, b));   // B has none: back to the card as before
    }

    [Fact] // [EDGE-waveform-21]
    public void PendingWithoutPrior_NoStrip()
    {
        var lib = Lib(("A", "a.scd"));
        var vm = new WaveformViewModel(new FakeSource { Answer = _ => new WaveformLookup(null, true) });
        Assert.Equal(0f, Begin(vm, Snap(lib, lib.Songs[0])));
    }

    [Fact] // [AC-waveform-3]
    public void Columns_Cached_RecomputedOnWidthEnvelopeOrLength()
    {
        var lib = Lib(("A", "a.scd"));
        var other = Of(120, 64, _ => 9);
        var current = Env;
        var vm = new WaveformViewModel(new FakeSource { Answer = _ => new WaveformLookup(current, false) });
        Begin(vm, Snap(lib, lib.Songs[0]));
        var c1 = vm.Columns(300);
        Assert.Same(c1, vm.Columns(300));
        Assert.NotSame(c1, vm.Columns(301 + WaveformShape.Pitch));
        var c2 = vm.Columns(300);
        current = other;
        Begin(vm, Snap(lib, lib.Songs[0]));
        Assert.NotSame(c2, vm.Columns(300));
        var c3 = vm.Columns(300);
        Begin(vm, Snap(lib, lib.Songs[0], length: TimeSpan.FromSeconds(60)));
        Assert.NotSame(c3, vm.Columns(300));
    }

    [Fact] // [EDGE-waveform-33]
    public void Begin_PassesLibraryResolvedSong_NotStaleCurrentSong()
    {
        var oldLib = Lib(("S (00:02:00)", "old.scd"));
        var newLib = Lib(("S (00:02:00)", "new.scd"));   // the editor renamed the file; a rescan applied
        var src = new FakeSource();
        var vm = new WaveformViewModel(src);
        var playing = oldLib.Songs[0];   // CurrentSong, captured at switch time
        Begin(vm, Snap(newLib, playing));
        Assert.Equal("new.scd", src.Calls[^1].Song!.SongFiles!["sound/a.scd"]);
        Assert.Same(newLib.Songs[0], src.Calls[^1].Song);
    }

    [Fact] // [EDGE-waveform-33]
    public void Begin_ResolvesOnlyWhenEntryValueOrSongOrLibraryReferenceChanges()
    {
        var lib = Lib(("S", "a.scd"));
        var src = new FakeSource();
        var vm = new WaveformViewModel(src);
        var s = Snap(lib, lib.Songs[0]);
        Begin(vm, s);
        var first = src.Calls[^1].Song;
        Begin(vm, s with { Playback = s.Playback with { Elapsed = TimeSpan.FromSeconds(3) } });   // new snapshot, same refs
        Assert.Same(first, src.Calls[^1].Song);
        Begin(vm, s with { Playback = s.Playback with { CurrentEntryId = new Guid(Entry.ToString()) } });   // equal value: same entry
        Assert.Same(first, src.Calls[^1].Song);
        var relib = Lib(("S", "a.scd"));
        Begin(vm, s with { Library = relib });
        Assert.Same(relib.Songs[0], src.Calls[^1].Song);
    }

    [Fact] // [EDGE-waveform-34][EDGE-waveform-40]
    public void Begin_LibraryReplacedWithNotLoaded_StripStays20_NoNewLookup()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var store = new FakeSource { Answer = _ => new WaveformLookup(Env, false) };
        var vm = new WaveformViewModel(store);
        Assert.Equal(60f, Begin(vm, Snap(lib, lib.Songs[0])));
        var notLoaded = Lib(("S (00:02:00)", "a.scd")).WithLoadedState(_ => new Dictionary<string, (string[], int)> { ["G"] = (new[] { "Off" }, 0) });
        Assert.True(notLoaded.Songs[0].Flags.HasFlag(SongFlag.NotLoaded));
        Assert.Equal(60f, Begin(vm, Snap(notLoaded, lib.Songs[0])));
        Assert.Same(notLoaded.Songs[0], store.Calls[^1].Song);   // passed despite the flag; same file → same key in the store
    }

    [Fact] // [EDGE-waveform-34]
    public void Begin_SongMissingFromNewLibrary_SameEntry_KeepsLastResolved()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var src = new FakeSource { Answer = s => new WaveformLookup(s == null ? null : Env, false) };
        var vm = new WaveformViewModel(src);
        var playing = lib.Songs[0];
        Assert.Equal(60f, Begin(vm, Snap(lib, playing)));
        Assert.Equal(60f, Begin(vm, Snap(SongLibrary.Empty, playing)));   // briefly missing while the same entry plays
        Assert.Same(lib.Songs[0], src.Calls[^1].Song);
    }

    [Fact] // [EDGE-waveform-34]
    public void Begin_NewEntryUnresolvable_PassesNull_NoStrip()
    {
        var lib = Lib(("S (00:02:00)", "a.scd"));
        var src = new FakeSource { Answer = s => new WaveformLookup(s == null ? null : Env, false) };
        var vm = new WaveformViewModel(src);
        Begin(vm, Snap(lib, lib.Songs[0]));
        var stranger = SongOf("Other", ("sound/a.scd", "x.scd"));
        Assert.Equal(0f, Begin(vm, Snap(lib, stranger, entry: Guid.NewGuid())));
        Assert.Null(src.Calls[^1].Song);
        Assert.Equal(0f, Begin(vm, Snap(lib, null, PlaybackState.Idle)));
        Assert.Null(src.Calls[^1].Song);
    }

    [Fact] // [EDGE-waveform-34]
    public void Begin_DuplicateNameFlag_StillResolved()
    {
        var lib = Lib(("S", "a.scd"), ("S", "b.scd"));
        Assert.True(lib.Songs[1].Flags.HasFlag(SongFlag.DuplicateName));
        var src = new FakeSource { Answer = _ => new WaveformLookup(Env, false) };
        var vm = new WaveformViewModel(src);
        Assert.Equal(60f, Begin(vm, Snap(lib, lib.Songs[0])));
        Assert.NotNull(src.Calls[^1].Song);
    }
}
