using System.IO;
using System.Runtime.InteropServices;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LastWaveStreamDeck.Services;

public sealed record LastWavePlaybackState(
    bool IsRunning,
    bool IsPlaying,
    bool HasActiveMedia,
    string Title,
    string Artist,
    string? CoverDataUri,
    byte[]? CoverBytes,
    TimeSpan Elapsed,
    TimeSpan Duration,
    bool HasTimeline)
{
    public static LastWavePlaybackState Offline { get; } =
        new(false, false, false, string.Empty, string.Empty, null, null, TimeSpan.Zero, TimeSpan.Zero, false);
}

public sealed class LastWaveSmtcService
{
    private const string AppFilter = "lastwave";
    private const int MaxCachedCovers = 32;

    private sealed record CachedCover(string DataUri, byte[] Bytes);

    public static LastWaveSmtcService Instance { get; } = new();

    private readonly SemaphoreSlim _managerLock = new(1, 1);
    private readonly SemaphoreSlim _coverLock = new(1, 1);
    private readonly Dictionary<string, CachedCover> _coverCache = new(StringComparer.Ordinal);

    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;

    private LastWaveSmtcService()
    {
    }

    public async Task<bool> TogglePlayPauseAsync()
    {
        var session = await GetLastWaveSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        try
        {
            if (await session.TryTogglePlayPauseAsync())
            {
                return true;
            }

            var status = session.GetPlaybackInfo()?.PlaybackStatus;
            return status == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing
                ? await session.TryPauseAsync()
                : await session.TryPlayAsync();
        }
        catch (COMException)
        {
            ResetSessionManager();
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> NextAsync()
    {
        var session = await GetLastWaveSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipNextAsync();
        }
        catch (COMException)
        {
            ResetSessionManager();
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> PreviousAsync()
    {
        var session = await GetLastWaveSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipPreviousAsync();
        }
        catch (COMException)
        {
            ResetSessionManager();
            return false;
        }
        catch
        {
            return false;
        }
    }

    public async Task<LastWavePlaybackState> GetStateAsync()
    {
        var session = await GetLastWaveSessionAsync().ConfigureAwait(false);
        if (session is null)
        {
            return LastWavePlaybackState.Offline;
        }

        try
        {
            var playbackInfo = session.GetPlaybackInfo();
            var playbackStatus = playbackInfo?.PlaybackStatus ??
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed;

            var isPlaying = playbackStatus ==
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

            var isStoppedOrClosed = playbackStatus is
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed or
                GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped;

            var mediaProperties = await session.TryGetMediaPropertiesAsync();
            var title = mediaProperties?.Title?.Trim() ?? string.Empty;
            var artist = mediaProperties?.Artist?.Trim() ?? string.Empty;

            var cachedCover = isStoppedOrClosed
                ? null
                : await GetOrLoadCoverAsync(title, artist, mediaProperties?.Thumbnail).ConfigureAwait(false);

            var (elapsed, duration, hasTimeline) = isStoppedOrClosed
                ? (TimeSpan.Zero, TimeSpan.Zero, false)
                : ReadTimeline(session, isPlaying);

            var hasActiveMedia = !isStoppedOrClosed &&
                (isPlaying || !string.IsNullOrEmpty(title) || cachedCover is not null);

            return new LastWavePlaybackState(
                IsRunning: true,
                IsPlaying: isPlaying,
                HasActiveMedia: hasActiveMedia,
                Title: hasActiveMedia ? title : string.Empty,
                Artist: hasActiveMedia ? artist : string.Empty,
                CoverDataUri: hasActiveMedia ? cachedCover?.DataUri : null,
                CoverBytes: hasActiveMedia ? cachedCover?.Bytes : null,
                Elapsed: elapsed,
                Duration: duration,
                HasTimeline: hasTimeline);
        }
        catch (COMException)
        {
            ResetSessionManager();
            return LastWavePlaybackState.Offline;
        }
        catch
        {
            return LastWavePlaybackState.Offline;
        }
    }

    private static (TimeSpan Elapsed, TimeSpan Duration, bool HasTimeline) ReadTimeline(
        GlobalSystemMediaTransportControlsSession session,
        bool isPlaying)
    {
        try
        {
            var timeline = session.GetTimelineProperties();
            if (timeline is null)
            {
                return (TimeSpan.Zero, TimeSpan.Zero, false);
            }

            var startTime = timeline.StartTime;
            var endTime = timeline.EndTime;
            var duration = endTime - startTime;
            var hasTimeline = duration > TimeSpan.Zero;

            var position = timeline.Position;
            if (isPlaying && timeline.LastUpdatedTime.Year >= 2000)
            {
                var sinceUpdate = DateTimeOffset.UtcNow - timeline.LastUpdatedTime;
                if (sinceUpdate > TimeSpan.Zero && sinceUpdate < TimeSpan.FromHours(24))
                {
                    position += sinceUpdate;
                }
            }

            var elapsed = position - startTime;
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            if (hasTimeline && elapsed > duration)
            {
                elapsed = duration;
            }

            return (elapsed, hasTimeline ? duration : TimeSpan.Zero, hasTimeline);
        }
        catch
        {
            return (TimeSpan.Zero, TimeSpan.Zero, false);
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSession?> GetLastWaveSessionAsync()
    {
        var manager = await GetSessionManagerAsync().ConfigureAwait(false);
        if (manager is null)
        {
            return null;
        }

        try
        {
            var sessions = manager.GetSessions();
            GlobalSystemMediaTransportControlsSession? fallbackSession = null;

            foreach (var session in sessions)
            {
                var appId = session.SourceAppUserModelId;
                if (string.IsNullOrWhiteSpace(appId) ||
                    !appId.Contains(AppFilter, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var playbackInfo = session.GetPlaybackInfo();
                if (playbackInfo?.PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    return session;
                }

                fallbackSession ??= session;
            }

            return fallbackSession;
        }
        catch (COMException)
        {
            ResetSessionManager();
            return null;
        }
        catch
        {
            return null;
        }
    }

    private async Task<GlobalSystemMediaTransportControlsSessionManager?> GetSessionManagerAsync()
    {
        var existing = _sessionManager;
        if (existing is not null)
        {
            return existing;
        }

        await _managerLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_sessionManager is not null)
            {
                return _sessionManager;
            }

            _sessionManager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            return _sessionManager;
        }
        catch
        {
            return null;
        }
        finally
        {
            _managerLock.Release();
        }
    }

    private void ResetSessionManager()
    {
        _sessionManager = null;
    }

    private async Task<CachedCover?> GetOrLoadCoverAsync(
        string title,
        string artist,
        IRandomAccessStreamReference? thumbnail)
    {
        var cacheKey = $"{title}|{artist}";

        await _coverLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_coverCache.TryGetValue(cacheKey, out var cachedCover))
            {
                return cachedCover;
            }

            if (thumbnail is null)
            {
                return null;
            }

            var loaded = await ReadThumbnailAsync(thumbnail).ConfigureAwait(false);
            if (loaded is not null)
            {
                if (_coverCache.Count >= MaxCachedCovers)
                {
                    _coverCache.Clear();
                }

                _coverCache[cacheKey] = loaded;
            }

            return loaded;
        }
        finally
        {
            _coverLock.Release();
        }
    }

    private static async Task<CachedCover?> ReadThumbnailAsync(IRandomAccessStreamReference thumbnail)
    {
        try
        {
            using var winRtStream = await thumbnail.OpenReadAsync();
            if (winRtStream is null || winRtStream.Size == 0)
            {
                return null;
            }

            using var readStream = winRtStream.AsStreamForRead();
            using var memoryStream = new MemoryStream();
            await readStream.CopyToAsync(memoryStream).ConfigureAwait(false);

            var bytes = memoryStream.ToArray();
            if (bytes.Length == 0)
            {
                return null;
            }

            var contentType = ResolveImageContentType(winRtStream.ContentType, bytes);
            var dataUri = $"data:{contentType};base64,{Convert.ToBase64String(bytes)}";
            return new CachedCover(dataUri, bytes);
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveImageContentType(string? reportedContentType, byte[] bytes)
    {
        if (!string.IsNullOrWhiteSpace(reportedContentType) &&
            reportedContentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return reportedContentType;
        }

        if (bytes.Length >= 8 &&
            bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
        {
            return "image/png";
        }

        if (bytes.Length >= 3 &&
            bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (bytes.Length >= 6 &&
            bytes[0] == 0x47 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x38)
        {
            return "image/gif";
        }

        if (bytes.Length >= 12 &&
            bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
        {
            return "image/webp";
        }

        return "image/png";
    }
}
