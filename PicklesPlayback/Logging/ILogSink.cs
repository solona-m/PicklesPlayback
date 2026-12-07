using Dalamud.Plugin.Services;

namespace PicklesPlayback.Logging;

/// <summary>The plugin's logging seam, so pure code can log without Dalamud.</summary>
public interface ILogSink
{
    void Debug(string message);
    void Info(string message);
    void Warning(string message);
    void Error(string message);
}

internal sealed class DalamudLog(IPluginLog log) : ILogSink
{
    public void Debug(string message) => log.Debug(message);
    public void Info(string message) => log.Information(message);
    public void Warning(string message) => log.Warning(message);
    public void Error(string message) => log.Error(message);
}
