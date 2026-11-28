using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace LastWaveStreamDeck.Services;

public sealed record LastWaveAudioStatus(
    bool IsFound,
    float Volume,
    bool IsMuted)
{
    public int VolumePercent => (int)Math.Round(Math.Clamp(Volume, 0f, 1f) * 100f);

    public static LastWaveAudioStatus Offline { get; } = new(false, 0f, false);
}

public sealed class LastWaveWasapiService
{
    private const string ProcessFilter = "lastwave";

    public static LastWaveWasapiService Instance { get; } = new();

    private readonly object _syncRoot = new();

    private LastWaveWasapiService()
    {
    }

    public LastWaveAudioStatus GetStatus()
    {
        lock (_syncRoot)
        {
            return ExecuteWithMatchingSessions(sessions =>
            {
                var primary = SelectPrimarySession(sessions);
                if (primary is null)
                {
                    return LastWaveAudioStatus.Offline;
                }

                var volume = primary.SimpleAudioVolume.Volume;
                var isMuted = primary.SimpleAudioVolume.Mute;
                return new LastWaveAudioStatus(true, volume, isMuted);
            });
        }
    }

    public LastWaveAudioStatus ChangeVolume(float delta)
    {
        lock (_syncRoot)
        {
            return ExecuteWithMatchingSessions(sessions =>
            {
                var primary = SelectPrimarySession(sessions);
                if (primary is null)
                {
                    return LastWaveAudioStatus.Offline;
                }

                var targetVolume = Math.Clamp(primary.SimpleAudioVolume.Volume + delta, 0f, 1f);
                foreach (var session in sessions)
                {
                    try
                    {
                        session.SimpleAudioVolume.Volume = targetVolume;
                    }
                    catch
                    {
                        // Ignore sessions that disappeared between enumeration and mutation.
                    }
                }

                var isMuted = primary.SimpleAudioVolume.Mute;
                return new LastWaveAudioStatus(true, targetVolume, isMuted);
            });
        }
    }

    public LastWaveAudioStatus ToggleMute()
    {
        lock (_syncRoot)
        {
            return ExecuteWithMatchingSessions(sessions =>
            {
                var primary = SelectPrimarySession(sessions);
                if (primary is null)
                {
                    return LastWaveAudioStatus.Offline;
                }

                var targetMute = !primary.SimpleAudioVolume.Mute;
                foreach (var session in sessions)
                {
                    try
                    {
                        session.SimpleAudioVolume.Mute = targetMute;
                    }
                    catch
                    {
                        // Ignore sessions that disappeared between enumeration and mutation.
                    }
                }

                var volume = primary.SimpleAudioVolume.Volume;
                return new LastWaveAudioStatus(true, volume, targetMute);
            });
        }
    }

    private static LastWaveAudioStatus ExecuteWithMatchingSessions(
        Func<IReadOnlyList<AudioSessionControl>, LastWaveAudioStatus> action)
    {
        var ownedDevices = new List<MMDevice>();
        var matchingSessions = new List<AudioSessionControl>();

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

            foreach (var device in devices)
            {
                ownedDevices.Add(device);

                try
                {
                    var sessionCollection = device.AudioSessionManager.Sessions;
                    for (var i = 0; i < sessionCollection.Count; i++)
                    {
                        var session = sessionCollection[i];
                        var keepSession = false;

                        try
                        {
                            if (session.State != AudioSessionState.AudioSessionStateExpired &&
                                IsLastWaveProcess(session.GetProcessID))
                            {
                                matchingSessions.Add(session);
                                keepSession = true;
                            }
                        }
                        catch
                        {
                            // Ignore transient COM errors from individual audio sessions.
                        }
                        finally
                        {
                            if (!keepSession)
                            {
                                session.Dispose();
                            }
                        }
                    }
                }
                catch
                {
                    // Skip inaccessible or disconnecting audio endpoints and keep scanning others.
                }
            }

            if (matchingSessions.Count == 0)
            {
                return LastWaveAudioStatus.Offline;
            }

            return action(matchingSessions);
        }
        catch
        {
            return LastWaveAudioStatus.Offline;
        }
        finally
        {
            foreach (var session in matchingSessions)
            {
                try
                {
                    session.Dispose();
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }

            foreach (var device in ownedDevices)
            {
                try
                {
                    device.Dispose();
                }
                catch
                {
                    // Best-effort cleanup.
                }
            }
        }
    }

    private static AudioSessionControl? SelectPrimarySession(IReadOnlyList<AudioSessionControl> sessions)
    {
        foreach (var session in sessions)
        {
            try
            {
                if (session.State == AudioSessionState.AudioSessionStateActive)
                {
                    return session;
                }
            }
            catch
            {
                // Ignore transient errors while checking session state.
            }
        }

        return sessions.Count > 0 ? sessions[0] : null;
    }

    private static bool IsLastWaveProcess(uint processId)
    {
        if (processId == 0)
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return process.ProcessName.Contains(ProcessFilter, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }
}
