using NAudio.CoreAudioApi;

namespace PicklesPlayback.Qa;

/// <summary>
/// Reads the peak level of the game's Windows audio sessions, on every active output, 20 times a second. It hears what the
/// game process sends to Windows, whichever sound it is; not whether speakers are on.
/// </summary>
internal sealed class AudioMeter(int pid) : IAudioMeter
{
    private static readonly TimeSpan Every = TimeSpan.FromMilliseconds(50);

    public async Task<Listening> ListenAsync(TimeSpan time)
    {
        using var devices = new MMDeviceEnumerator();
        var sessions = new List<AudioSessionControl>();
        var opened = new List<MMDevice>();
        try
        {
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                opened.Add(device);
                var list = device.AudioSessionManager.Sessions;
                for (int i = 0; i < list.Count; i++)
                    if (list[i].GetProcessID == pid) sessions.Add(list[i]);
            }
            var peaks = new List<float>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.Elapsed < time)
            {
                peaks.Add(sessions.Count == 0 ? 0 : sessions.Max(s => s.AudioMeterInformation.MasterPeakValue));
                await Task.Delay(Every);
            }
            return new Listening(peaks, sessions.Count, sessions.Count > 0 && sessions.All(s => s.SimpleAudioVolume.Mute),
                                 sessions.Count == 0 ? 0 : sessions.Max(s => s.SimpleAudioVolume.Volume));
        }
        finally
        {
            foreach (var s in sessions) s.Dispose();
            foreach (var d in opened) d.Dispose();
        }
    }
}
