using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace PicklesPlayback.Qa;

/// <summary>What <c>deploy</c> put in the dev plugin folder. Written before the first copy, so a half-done copy is still known as ours.</summary>
internal sealed record QaDeployed(string Folder, string Owner, IReadOnlyDictionary<string, string> Files, IReadOnlyList<string> Added, bool Copying);

internal enum RestoreOutcome { Restored, NothingToDo, ForeignBuild, NoBackup }

/// <summary>
/// Swaps a harness build into the folder the game loads the plugin from, and the original build back. Shared by the CLI
/// and the harness itself, which puts the original back when its agent is gone. Only files the plugin loads are touched
/// (never the packaged zip's folder), and the plugin's DLL is written last: that write makes Dalamud reload it.
/// </summary>
internal sealed class QaInstall(string directory)
{
    public const string MainDll = "PicklesPlayback.dll";
    private const string Marker = "QaHarness";

    private string DeployedPath => Path.Combine(directory, "deployed.json");
    private string OriginalPath => Path.Combine(directory, "original");

    public bool HasBackup => File.Exists(Path.Combine(OriginalPath, MainDll));

    /// <summary>The DLL is a harness build: a class with this name is always in its metadata.</summary>
    public static bool IsHarness(string dll) => File.Exists(dll) && ReadShared(dll).AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(Marker)) >= 0;

    public QaDeployed? Deployed()
    {
        try { return File.Exists(DeployedPath) ? JsonSerializer.Deserialize<QaDeployed>(File.ReadAllText(DeployedPath)) : null; }
        catch (JsonException) { return null; }
    }

    public static IReadOnlyList<string> PluginFiles(string folder) =>
        Directory.GetFiles(folder, "*.dll").Select(f => Path.GetFileName(f)!)
            .Concat(new[] { "PicklesPlayback.json", "PicklesPlayback.deps.json" }.Where(f => File.Exists(Path.Combine(folder, f))))
            .OrderBy(f => IsMain(f) ? 1 : 0).ThenBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Copies a harness build in. <paramref name="stillMine"/> is asked right before the first copy.</summary>
    public void Install(string source, string folder, string owner, Func<bool> stillMine)
    {
        string installed = Path.Combine(folder, MainDll);
        if (!IsHarness(Path.Combine(source, MainDll))) throw new QaException(QaError.Failed, "the build has no harness in it");
        var earlier = Deployed();
        if (earlier != null && !SameFolder(earlier.Folder, folder) && OursInstalled(earlier))
            throw new QaException(QaError.Failed, "another plugin folder still holds a harness build: release that one first");
        // After a copy that died halfway the DLL may be neither build: the backup taken before it is still the original.
        bool halfCopied = earlier is { Copying: true } && HasBackup;
        if (!IsHarness(installed) && !halfCopied && !(HasBackup && Hash(installed) == Hash(Path.Combine(OriginalPath, MainDll)))) Backup(folder);
        if (!HasBackup) throw new QaException(QaError.Failed, "the installed build is a harness build and there is no backup of the original; rebuild the original first");

        var files = PluginFiles(source);
        // Files an earlier deploy added stay on the list, so the release still removes them.
        var original = PluginFiles(OriginalPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added = files.Concat(earlier?.Added ?? []).Where(f => !original.Contains(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var record = new QaDeployed(Path.GetFullPath(folder), owner, files.ToDictionary(f => f, f => Hash(Path.Combine(source, f))), added, Copying: true);
        if (!stillMine()) throw new QaException(QaError.NoLease, "the lease was lost before the copy; nothing was changed");
        Save(record);
        Copy(source, folder, files);
        Save(record with { Copying = false });
    }

    /// <summary>The original build back. A build neither from here nor the original (someone rebuilt it) is left alone.</summary>
    public RestoreOutcome Restore()
    {
        if (Deployed() is not { } deployed) return RestoreOutcome.NothingToDo;
        string installed = Path.Combine(deployed.Folder, MainDll);
        if (!OursInstalled(deployed))
        {
            bool original = HasBackup && File.Exists(installed) && Hash(installed) == Hash(Path.Combine(OriginalPath, MainDll));
            Forget();
            return original ? RestoreOutcome.NothingToDo : RestoreOutcome.ForeignBuild;
        }
        if (!HasBackup) return RestoreOutcome.NoBackup;
        foreach (var f in deployed.Added.Where(f => !IsMain(f)))
        {
            string path = Path.Combine(deployed.Folder, Path.GetFileName(f));
            try { File.Delete(path); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* still loaded: an extra file does no harm */ }
        }
        Copy(OriginalPath, deployed.Folder, PluginFiles(OriginalPath));
        Forget();
        return RestoreOutcome.Restored;
    }

    /// <summary>The dev folder still holds what <c>deploy</c> put there (or was putting there).</summary>
    public bool OursInstalled() => Deployed() is { } d && OursInstalled(d);

    private static bool OursInstalled(QaDeployed d)
    {
        string dll = Path.Combine(d.Folder, MainDll);
        return d.Copying || (File.Exists(dll) && d.Files.TryGetValue(MainDll, out var hash) && Hash(dll) == hash);
    }

    public static bool SameFolder(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(a)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    private void Backup(string folder)
    {
        string temp = OriginalPath + ".new";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        foreach (var f in PluginFiles(folder)) File.Copy(Path.Combine(folder, f), Path.Combine(temp, f));
        if (!File.Exists(Path.Combine(temp, MainDll))) throw new QaException(QaError.Failed, "there is no " + MainDll + " in the dev plugin folder to back up");
        if (Directory.Exists(OriginalPath)) Directory.Delete(OriginalPath, true);
        Directory.Move(temp, OriginalPath);
    }

    // Unchanged files are skipped, except the plugin's own DLL: its write is what makes the game reload.
    private static void Copy(string from, string to, IReadOnlyList<string> files)
    {
        foreach (var f in files)
        {
            string source = Path.Combine(from, f), target = Path.Combine(to, f);
            if (!IsMain(f) && File.Exists(target) && Hash(source) == Hash(target)) continue;
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    File.Copy(source, target, overwrite: true);
                    if (IsMain(f)) File.SetLastWriteTimeUtc(target, DateTime.UtcNow);   // the copy keeps the source's time: the same build again must still count as new
                    break;
                }
                catch (IOException) when (attempt < 20) { System.Threading.Thread.Sleep(100); }   // Dalamud may be reading it
            }
        }
    }

    private void Save(QaDeployed record)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(DeployedPath + ".tmp", JsonSerializer.Serialize(record));
        File.Move(DeployedPath + ".tmp", DeployedPath, overwrite: true);
    }

    // The backup goes too: the next deploy takes a fresh one of whatever is installed by then.
    private void Forget()
    {
        File.Delete(DeployedPath);
        if (Directory.Exists(OriginalPath)) Directory.Delete(OriginalPath, true);
    }

    private static bool IsMain(string file) => string.Equals(file, MainDll, StringComparison.OrdinalIgnoreCase);

    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(ReadShared(path)));

    private static byte[] ReadShared(string path)
    {
        using var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}
