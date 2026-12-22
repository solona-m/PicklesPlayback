using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;

namespace PicklesPlayback.Qa;

/// <summary>Loads a worktree's harness build into the game, and the original build back.</summary>
internal sealed class Deployer(string directory, LeaseStore leases, IQaClient game, Func<string, Task<string>> build, Func<TimeSpan, Task>? delay = null)
{
    private static readonly TimeSpan LoadWait = TimeSpan.FromSeconds(60), Poll = TimeSpan.FromSeconds(0.5);

    private readonly QaInstall install = new(directory);
    private readonly Func<TimeSpan, Task> delay = delay ?? (t => Task.Delay(t));

    public async Task<JsonObject> DeployAsync(string owner, string worktree, string folder, bool userSaidOk)
    {
        Mine(owner);
        string project = Path.Combine(worktree, "PicklesPlayback", "PicklesPlayback.csproj");
        if (!File.Exists(project)) throw new QaException(QaError.BadRequest, "there is no PicklesPlayback project in " + worktree);
        if (!File.ReadAllText(project).Contains("QaHarness", StringComparison.Ordinal))
            throw new QaException(QaError.BadRequest, "this worktree has no harness support yet: merge test into it first");

        string output = await KeepAsync(owner, build(worktree));
        string module = ModuleOf(Path.Combine(output, QaInstall.MainDll));

        string? before = null;
        bool harness = QaInstall.IsHarness(Path.Combine(folder, QaInstall.MainDll));
        try
        {
            before = (string?)(await game.SendAsync("hello"))?["instance"];
            if ((bool?)(await game.SendAsync("state"))?["userPlaying"] == true && !userSaidOk)
                throw new QaException(QaError.UserPlaying, "the user is playing a song: a deploy would cut it off. Ask them, then add --user-said-ok");
        }
        catch (QaUnreachableException) when (!harness)
        {
            if (!userSaidOk)
                throw new QaException(QaError.UserPlaying, "the normal build is loaded, which can't say whether the user is playing: ask them, then add --user-said-ok");
        }
        catch (QaUnreachableException) { /* a harness build that never came up: this deploy replaces it */ }

        // Settings an earlier session left changed go back while the build that knows them is still loaded (its next load does it too).
        if (before != null) await game.SendAsync("restore");
        Mine(owner, clearSession: true);
        install.Install(output, folder, owner, () => leases.Renew(owner) != null);

        for (var waited = TimeSpan.Zero; waited < LoadWait; waited += Poll)
        {
            Mine(owner);
            await delay(Poll);
            try
            {
                var hello = await game.SendAsync("hello");
                if ((string?)hello?["module"] != module || (string?)hello["instance"] is not { } instance || instance == before) continue;
                if (leases.SetSession(owner, module, instance) == null) throw new QaException(QaError.NoLease, "the lease was lost during the deploy");
                return new JsonObject { ["deployed"] = true, ["build"] = hello["build"]?.DeepClone(), ["module"] = module, ["instance"] = instance, ["warning"] = QaProtocol.NoSaveWarning };
            }
            catch (QaUnreachableException) { /* reloading */ }
        }
        throw new QaException(QaError.Timeout, "the copied build never answered; look at dalamud.log, then run release to put the original back");
    }

    /// <summary>Ends a session: the owner's, or anyone's once its lease has run out.</summary>
    public async Task<JsonObject> ReleaseAsync(string owner)
    {
        if (leases.Live() is { } live && live.Owner != owner) throw new QaException(QaError.NoLease, $"{live.Owner} has the lease until {live.Expires:HH:mm:ss}");
        leases.Acquire(owner);   // taken for the duration, so nobody deploys in the middle
        var result = new JsonObject();
        bool answered = true;
        try { result["restore"] = await game.SendAsync("restore"); }
        catch (QaUnreachableException)
        {
            answered = false;
            result["restore"] = "the harness didn't answer; any changed game settings go back when a harness build next loads";
        }
        var outcome = install.Restore();
        result["originalBuild"] = outcome.ToString();
        if (outcome == RestoreOutcome.NoBackup)
        {
            leases.Drop(owner);
            throw new QaException(QaError.Failed, "there is no backup of the original build: rebuild it in the checkout the game loads from");
        }
        if (outcome == RestoreOutcome.Restored && answered)
        {
            bool gone = false;
            for (var waited = TimeSpan.Zero; waited < LoadWait && !gone; waited += Poll)
            {
                leases.Renew(owner);
                await delay(Poll);
                try { await game.SendAsync("hello"); }
                catch (QaUnreachableException) { gone = true; }
            }
            result["harnessGone"] = gone;
        }
        leases.Drop(owner);
        result["released"] = true;
        return result;
    }

    public JsonObject Status()
    {
        var last = leases.Read();
        var live = leases.Live();
        bool installed = install.OursInstalled();
        return new JsonObject
        {
            ["lease"] = live == null ? null : new JsonObject { ["owner"] = live.Owner, ["expires"] = live.Expires.ToString("o"), ["deployed"] = live.Instance != null },
            ["harnessInstalled"] = installed,
            ["note"] = installed && live == null ? $"harness build still installed, lease expired (last owner: {last?.Owner ?? "?"}): anyone may run release"
                     : installed ? QaProtocol.NoSaveWarning : null,
        };
    }

    private void Mine(string owner, bool clearSession = false)
    {
        if ((clearSession ? leases.SetSession(owner, null, null) : leases.Renew(owner)) != null) return;
        throw new QaException(QaError.NoLease, leases.Live() is { } l ? $"{l.Owner} has the lease until {l.Expires:HH:mm:ss}" : "no lease: run acquire first");
    }

    private async Task<T> KeepAsync<T>(string owner, Task<T> work)
    {
        while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(20))) != work) Mine(owner);
        return await work;
    }

    public static string ModuleOf(string dll)
    {
        using var pe = new PEReader(File.OpenRead(dll));
        var reader = pe.GetMetadataReader();
        return reader.GetGuid(reader.GetModuleDefinition().Mvid).ToString();
    }

    /// <summary>The folder the game loads Cue-cumber from: the one enabled dev plugin entry for its DLL.</summary>
    public static string DevFolder(string dalamudConfig)
    {
        var entries = JsonNode.Parse(dalamudConfig)?["DevPluginLoadLocations"] is { } n ? (n as JsonArray ?? n["$values"] as JsonArray) : null;
        var found = (entries ?? []).Where(e => (bool?)e?["IsEnabled"] == true).Select(e => (string?)e!["Path"])
            .Where(p => p != null && string.Equals(Path.GetFileName(p), QaInstall.MainDll, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count != 1) throw new QaException(QaError.BadRequest, $"Dalamud has {found.Count} enabled dev plugin entries for {QaInstall.MainDll}: say which folder with --plugin-dir");
        return Path.GetDirectoryName(found[0])!;
    }

    public static async Task<string> BuildAsync(string worktree)
    {
        var start = new ProcessStartInfo("dotnet") { WorkingDirectory = worktree, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in new[] { "build", Path.Combine("PicklesPlayback", "PicklesPlayback.csproj"), "-c", "Release", "-p:QaHarness=true", "-nologo", "-v", "q" }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        var output = p.StandardOutput.ReadToEndAsync();
        var errors = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync();
        if (p.ExitCode != 0) throw new QaException(QaError.Failed, "the harness build failed; nothing was copied:\n" + await output + await errors);
        return Path.Combine(worktree, "PicklesPlayback", "bin", "qa", "Release", "win-x64");
    }
}
