using PicklesPlayback.Tests.Support;
using PicklesPlayback.TitleVfx;
using Xunit;

namespace PicklesPlayback.Tests;

/// <summary>The scroller's files in the Penumbra mod folder: names, atomic writes, the folder guards, cleanup and the sweep.</summary>
public class TitleVfxFileStoreTests : IDisposable
{
    private const string Id1 = "0000000000000001", Id2 = "0000000000000002", Old = "abcdef0123456789";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pp-title-" + Guid.NewGuid().ToString("N"));
    private readonly FakeLog log = new();
    private string Folder => Path.Combine(root, TitleVfxFileStore.FolderName);

    public TitleVfxFileStoreTests() => Directory.CreateDirectory(root);

    public void Dispose()
    {
        try { Directory.Delete(root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string[] Names() => Directory.Exists(Folder) ? Directory.GetFiles(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToArray()! : [];

    [Fact] // [EDGE-title-scroller-17]
    public void Sweep_ReadOnlyLeftoverDeleted()
    {
        Directory.CreateDirectory(Folder);
        string f = Path.Combine(Folder, $"title-{Old}.atex");
        File.WriteAllBytes(f, [1]);
        File.SetAttributes(f, FileAttributes.ReadOnly);
        new TitleVfxFileStore(log).SweepLeftovers(root);
        Assert.Empty(Names());
    }

    [Fact] // [EDGE-title-scroller-17]
    public void Sweep_FolderUnusableAtFirst_SweptOnceUsable()
    {
        File.WriteAllBytes(Path.Combine(root, TitleVfxFileStore.FolderName), [0]);   // a file where the folder goes
        var store = new TitleVfxFileStore(log);
        store.SweepLeftovers(root);
        File.Delete(Path.Combine(root, TitleVfxFileStore.FolderName));
        Directory.CreateDirectory(Folder);
        File.WriteAllBytes(Path.Combine(Folder, $"scroller-{Old}.avfx"), [1]);
        store.SweepLeftovers(root);
        Assert.Empty(Names());
    }

    [Fact] // [AC-title-scroller-2][EDGE-title-scroller-24][EDGE-title-scroller-28]
    public void FileStore_PartThenRename()
    {
        var store = new TitleVfxFileStore(log);
        var r = store.Write(root, Id1, [1, 2], [3]);
        Assert.True(r.Ok);
        Assert.Equal(new[] { $"scroller-{Id1}.avfx", $"title-{Id1}.atex" }, Names());   // no .part left
        Assert.Equal(Path.Combine(root, "Cue-cumber title", $"scroller-{Id1}.avfx"), r.Map["vfx/pickles20.avfx"]);
        Assert.Equal(new byte[] { 3 }, File.ReadAllBytes(r.Map[$"vfx/cuecumber/title-{Id1}.atex"]));
        var again = store.Write(root, Id1, [9], [9]);   // a final name that exists is never overwritten
        Assert.Equal(TitleWriteFailure.WriteRefused, again.Failure);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(r.Map["vfx/pickles20.avfx"]));
    }

    [Fact] // [AC-title-scroller-5]
    public void FileStore_KeepOnly_Discard_DeleteAll_FolderRemovedOnceEmpty()
    {
        var store = new TitleVfxFileStore(log);
        store.Write(root, Id1, [1], [1]);
        store.Write(root, Id2, [1], [1]);
        store.KeepOnly(Id2);
        Assert.Equal(new[] { $"scroller-{Id2}.avfx", $"title-{Id2}.atex" }, Names());
        store.Discard(Id2);
        Assert.False(Directory.Exists(Folder));
        store.Write(root, Id1, [1], [1]);
        store.DeleteAll();
        Assert.False(Directory.Exists(Folder));
    }

    [Fact] // [EDGE-title-scroller-16]
    public void FileStore_Sweep_OncePerRoot_OwnPatternsOnly()
    {
        Directory.CreateDirectory(Folder);
        foreach (var n in new[] { $"scroller-{Old}.avfx", $"title-{Old}.atex", $"title-{Old}.atex.part", "notes.txt", "scroller.avfx.bak" })
            File.WriteAllBytes(Path.Combine(Folder, n), [1]);
        var store = new TitleVfxFileStore(log);
        store.Write(root, Id1, [1], [1]);
        store.SweepLeftovers(root);
        Assert.Equal(new[] { "notes.txt", $"scroller-{Id1}.avfx", "scroller.avfx.bak", $"title-{Id1}.atex" }, Names());
        File.WriteAllBytes(Path.Combine(Folder, $"title-{Old}.atex"), [1]);
        store.SweepLeftovers(root + Path.DirectorySeparatorChar);   // the same root: once only
        Assert.Contains($"title-{Old}.atex", Names());
    }

    [Fact] // [EDGE-title-scroller-17]
    public void FileStore_JunctionMetaOrFile_Refused()
    {
        var store = new TitleVfxFileStore(log);
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "meta.json"), "{}");
        Assert.Equal(TitleWriteFailure.FolderUnusable, store.Write(root, Id1, [1], [1]).Failure);
        Directory.Delete(Folder, recursive: true);

        File.WriteAllText(Folder, "a file where the folder goes");
        Assert.Equal(TitleWriteFailure.FolderUnusable, store.Write(root, Id1, [1], [1]).Failure);
        File.Delete(Folder);

        string target = Path.Combine(root, "elsewhere");
        Directory.CreateDirectory(target);
        bool linked;
        try { Directory.CreateSymbolicLink(Folder, target); linked = true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { linked = false; }   // no right to make links here
        if (linked)
        {
            Assert.Equal(TitleWriteFailure.FolderUnusable, store.Write(root, Id1, [1], [1]).Failure);
            Assert.Empty(Directory.GetFiles(target));
        }
        Assert.Contains(log.Lines, l => l.Level == "Warning" && l.Text == "[Pickles] Title scroller: the folder in the Penumbra mod folder can't be used.");
        Assert.DoesNotContain(log.Lines, l => l.Text.Contains(root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact] // [EDGE-title-scroller-18][EDGE-title-scroller-31]
    public void FileStore_NoRoot_Or_PathTooLong_NothingWritten()
    {
        var store = new TitleVfxFileStore(log);
        Assert.Equal(TitleWriteFailure.FolderUnusable, store.Write(null, Id1, [1], [1]).Failure);
        Assert.Equal(TitleWriteFailure.FolderUnusable, store.Write("relative/root", Id1, [1], [1]).Failure);
        var tight = new TitleVfxFileStore(log, maxPathBytes: Path.Combine(Folder, $"scroller-{Id1}.avfx.part").Length);
        Assert.Equal(TitleWriteFailure.PathTooLong, tight.Write(root, Id1, [1], [1]).Failure);
        Assert.False(Directory.Exists(Folder));
        Assert.Equal(2048, TitleVfxFileStore.MaxPathBytes);   // Penumbra's Utf8GamePath.MaxGamePathLength
    }

    [Fact] // [EDGE-title-scroller-37]
    public void FileStore_OwnEffectId_OnlyOurFolderAndPattern()
    {
        var store = new TitleVfxFileStore(log);
        Assert.Equal(Old, store.OwnEffectId(root, Path.Combine(Folder, $"scroller-{Old}.avfx")));
        Assert.Null(store.OwnEffectId(root, Path.Combine(Folder, "somebody.avfx")));
        Assert.Null(store.OwnEffectId(root, Path.Combine(Folder, $"title-{Old}.atex")));
        Assert.Null(store.OwnEffectId(root, Path.Combine(root, "Other", $"scroller-{Old}.avfx")));
        Assert.Null(store.OwnEffectId(root, "vfx/pickles20.avfx"));
        Assert.Null(store.OwnEffectId(root, null));
        Assert.Null(store.OwnEffectId(root, Path.Combine(Folder, "scroller-NOTANID00000000.avfx")));
    }
}
