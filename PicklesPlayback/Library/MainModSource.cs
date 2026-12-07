using System;
using System.IO;
using System.Security;
using Microsoft.Win32;
using PicklesPlayback.Logging;

namespace PicklesPlayback.Library;

/// <summary>Where the main DJ mod's folder name comes from.</summary>
internal interface IMainModSource
{
    /// <summary>The folder name, trimmed, or null when there's none.</summary>
    string? ReadModName();
}

internal sealed class NullMainModSource : IMainModSource
{
    public string? ReadModName() => null;
}

/// <summary>
/// The Pickles Playlist Editor's chosen DJ mod. The editor's key holds other values (an OAuth token among them):
/// only <see cref="ValueName"/> is ever requested, read-only, and nothing but the mod name is logged.
/// </summary>
internal sealed class RegistryMainModSource(ILogSink log, Func<bool>? isWindows = null, Func<string, string, object?>? readValue = null)
    : IMainModSource
{
    internal const string KeyPath = @"SOFTWARE\ScdConverter";
    internal const string ValueName = "ModName";

    private readonly Func<bool> isWindows = isWindows ?? OperatingSystem.IsWindows;
    private readonly Func<string, string, object?> readValue = readValue ?? ReadFromRegistry;
    private string? lastOutcome;

    public string? ReadModName()
    {
        if (!isWindows()) return Note("not available here", null);
        try
        {
            string? name = (readValue(KeyPath, ValueName) as string)?.Trim();
            return string.IsNullOrEmpty(name) ? Note("not set", null) : Note($"found '{name}'", name);
        }
        catch (Exception e) when (e is SecurityException or UnauthorizedAccessException or IOException or ObjectDisposedException)
        {
            return Note($"unreadable ({e.GetType().Name})", null);
        }
    }

    private string? Note(string outcome, string? name)
    {
        if (outcome != lastOutcome) log.Debug("[Pickles] Pickles Playlist Editor mod setting: " + outcome);
        lastOutcome = outcome;
        return name;
    }

    private static object? ReadFromRegistry(string keyPath, string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
        return key?.GetValue(valueName);
    }
}
