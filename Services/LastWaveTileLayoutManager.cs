using System.Security.Cryptography;
using BarRaider.SdTools;
using SkiaSharp;

namespace LastWaveStreamDeck.Services;

public enum LastWaveActionKind
{
    PlayPause,
    Previous,
    Next,
    VolumeUp,
    VolumeDown,
    Mute
}

public sealed class TileRegistration
{
    public required string ContextId { get; init; }
    public required string DeviceId { get; init; }
    public required int Column { get; init; }
    public required int Row { get; init; }
    public required bool HasCoordinates { get; init; }
    public required LastWaveActionKind Kind { get; init; }
    public required ISDConnection Connection { get; init; }

    public string? TransientLabel { get; set; }
    public DateTime? TransientExpiresUtc { get; set; }
    public string? LastImageHash { get; set; }
    public bool TitleCleared { get; set; }
}

public sealed class LastWaveTileLayoutManager
{
    private static readonly TimeSpan MinTickInterval = TimeSpan.FromMilliseconds(450);

    public static LastWaveTileLayoutManager Instance { get; } = new();

    private readonly LastWaveSmtcService _smtc = LastWaveSmtcService.Instance;
    private readonly LastWaveWasapiService _wasapi = LastWaveWasapiService.Instance;

    private readonly object _tilesLock = new();
    private readonly Dictionary<string, TileRegistration> _tiles = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private DateTime _lastTickRefreshUtc = DateTime.MinValue;
    private int _pendingRefresh;

    private LastWaveTileLayoutManager()
    {
    }

    public void Register(TileRegistration tile)
    {
        lock (_tilesLock)
        {
            _tiles[tile.ContextId] = tile;
        }

        _ = RequestRefreshAsync(force: true);
    }

    public void Unregister(string contextId)
    {
        bool removed;
        lock (_tilesLock)
        {
            removed = _tiles.Remove(contextId);
        }

        if (removed)
        {
            _ = RequestRefreshAsync(force: true);
        }
    }

    public void SetTransientLabel(string contextId, string label, TimeSpan duration)
    {
        lock (_tilesLock)
        {
            if (_tiles.TryGetValue(contextId, out var tile))
            {
                tile.TransientLabel = label;
                tile.TransientExpiresUtc = DateTime.UtcNow.Add(duration);
            }
        }

        _ = RequestRefreshAsync(force: true);
    }

    public Task NotifyTickAsync()
    {
        var now = DateTime.UtcNow;
        lock (_tilesLock)
        {
            if (now - _lastTickRefreshUtc < MinTickInterval)
            {
                return Task.CompletedTask;
            }

            _lastTickRefreshUtc = now;
        }

        return RequestRefreshAsync(force: false);
    }

    public async Task RequestRefreshAsync(bool force)
    {
        if (force)
        {
            Interlocked.Exchange(ref _pendingRefresh, 1);
        }

        if (!await _refreshLock.WaitAsync(0).ConfigureAwait(false))
        {
            Interlocked.Exchange(ref _pendingRefresh, 1);
            return;
        }

        try
        {
            do
            {
                Interlocked.Exchange(ref _pendingRefresh, 0);
                await RefreshAllClustersAsync().ConfigureAwait(false);
            }
            while (Interlocked.Exchange(ref _pendingRefresh, 0) == 1);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"TileLayoutManager refresh failed: {ex}");
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task RefreshAllClustersAsync()
    {
        List<TileRegistration> snapshot;
        bool needsAudioStatus;
        var now = DateTime.UtcNow;

        lock (_tilesLock)
        {
            if (_tiles.Count == 0)
            {
                return;
            }

            snapshot = new List<TileRegistration>(_tiles.Count);
            needsAudioStatus = false;

            foreach (var tile in _tiles.Values)
            {
                if (tile.TransientExpiresUtc is not null && now >= tile.TransientExpiresUtc.Value)
                {
                    tile.TransientLabel = null;
                    tile.TransientExpiresUtc = null;
                }

                if (tile.Kind == LastWaveActionKind.Mute)
                {
                    needsAudioStatus = true;
                }

                snapshot.Add(tile);
            }
        }

        var playbackState = await _smtc.GetStateAsync().ConfigureAwait(false);
        var audioStatus = needsAudioStatus ? _wasapi.GetStatus() : LastWaveAudioStatus.Offline;

        var clusters = BuildConnectedClusters(snapshot);
        var sendTasks = new List<Task>(snapshot.Count);

        foreach (var cluster in clusters)
        {
            using var rendered = LastWaveTileRenderer.RenderCluster(cluster, playbackState, audioStatus);

            foreach (var tile in cluster)
            {
                var slice = rendered.ExtractTile(tile);
                var hash = ComputeBitmapHash(slice);

                var shouldSend = !string.Equals(tile.LastImageHash, hash, StringComparison.Ordinal);
                if (!shouldSend && tile.TitleCleared)
                {
                    slice.Dispose();
                    continue;
                }

                tile.LastImageHash = hash;
                var clearTitle = !tile.TitleCleared;
                tile.TitleCleared = true;

                sendTasks.Add(SendTileAsync(tile.Connection, slice, clearTitle));
            }
        }

        if (sendTasks.Count > 0)
        {
            await Task.WhenAll(sendTasks).ConfigureAwait(false);
        }
    }

    private static async Task SendTileAsync(ISDConnection connection, SKBitmap bitmap, bool clearTitle)
    {
        try
        {
            if (clearTitle)
            {
                await connection.SetTitleAsync(string.Empty).ConfigureAwait(false);
            }

            await connection.SetImageAsync(bitmap).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.Instance.LogMessage(TracingLevel.ERROR, $"Failed to update tile image: {ex}");
        }
        finally
        {
            bitmap.Dispose();
        }
    }

    private static List<List<TileRegistration>> BuildConnectedClusters(List<TileRegistration> tiles)
    {
        var clusters = new List<List<TileRegistration>>();
        var positionedByDevice = new Dictionary<string, List<TileRegistration>>(StringComparer.Ordinal);

        foreach (var tile in tiles)
        {
            if (!tile.HasCoordinates)
            {
                clusters.Add([tile]);
                continue;
            }

            if (!positionedByDevice.TryGetValue(tile.DeviceId, out var list))
            {
                list = [];
                positionedByDevice[tile.DeviceId] = list;
            }

            list.Add(tile);
        }

        foreach (var deviceTiles in positionedByDevice.Values)
        {
            var coordMap = new Dictionary<(int Col, int Row), TileRegistration>();
            foreach (var tile in deviceTiles)
            {
                coordMap[(tile.Column, tile.Row)] = tile;
            }

            var visited = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<TileRegistration>();

            foreach (var start in deviceTiles)
            {
                if (!visited.Add(start.ContextId))
                {
                    continue;
                }

                var cluster = new List<TileRegistration>();
                queue.Enqueue(start);

                while (queue.Count > 0)
                {
                    var current = queue.Dequeue();
                    cluster.Add(current);

                    ReadOnlySpan<(int Dc, int Dr)> neighbors = [(1, 0), (-1, 0), (0, 1), (0, -1)];
                    foreach (var (dc, dr) in neighbors)
                    {
                        if (coordMap.TryGetValue((current.Column + dc, current.Row + dr), out var neighbor) &&
                            visited.Add(neighbor.ContextId))
                        {
                            queue.Enqueue(neighbor);
                        }
                    }
                }

                clusters.Add(cluster);
            }
        }

        return clusters;
    }

    private static string ComputeBitmapHash(SKBitmap bitmap)
    {
        var pixelSpan = bitmap.GetPixelSpan();
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(pixelSpan, hash);
        return Convert.ToHexString(hash);
    }
}
