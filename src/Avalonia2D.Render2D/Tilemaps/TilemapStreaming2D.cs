using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Tilemaps;

public readonly record struct TileChunkRange2D
{
    public TileChunkRange2D(long minimumX, long minimumY, long maximumX, long maximumY)
    {
        if (maximumX < minimumX) throw new ArgumentOutOfRangeException(nameof(maximumX));
        if (maximumY < minimumY) throw new ArgumentOutOfRangeException(nameof(maximumY));
        MinimumX = minimumX;
        MinimumY = minimumY;
        MaximumX = maximumX;
        MaximumY = maximumY;
    }

    public long MinimumX { get; }
    public long MinimumY { get; }
    public long MaximumX { get; }
    public long MaximumY { get; }

    public bool Contains(TileChunkCoordinate2D coordinate)
        => coordinate.X >= MinimumX && coordinate.X <= MaximumX && coordinate.Y >= MinimumY && coordinate.Y <= MaximumY;
}

/// <summary>Immutable chunk payload returned by a streaming provider. Cells must contain exactly map.ChunkSize² entries.</summary>
public readonly record struct TileChunkPayload2D(TileChunkCoordinate2D Coordinate, ReadOnlyMemory<TileCell2D> Cells, string VersionToken = "");

public readonly record struct TileChunkQueryResult2D(IReadOnlyList<TileChunkPayload2D> Chunks, bool Truncated);

public readonly record struct TileChunkDescriptor2D(TileChunkCoordinate2D Coordinate, string VersionToken = "");
public readonly record struct TileChunkDescriptorQueryResult2D(IReadOnlyList<TileChunkDescriptor2D> Chunks, bool Truncated);

/// <summary>
/// Sparse chunk source contract. Providers query a range instead of receiving every coordinate in it, allowing huge/mostly-empty worlds
/// to stream without a dense coordinate walk. Implementations must cap returned items at maximumResults and report Truncated when more exist.
/// </summary>
public interface ITileChunkProvider2D
{
    ValueTask<TileChunkQueryResult2D> QueryChunksAsync(int layerId, TileChunkRange2D range, int maximumResults, CancellationToken cancellationToken = default);
}

/// <summary>
/// Optional two-phase residency contract for I/O-backed worlds. The streamer can inspect sparse coordinate/version metadata first and load
/// payload bytes only for missing or changed chunks that fit the current load budget. This avoids decoding visible resident chunks every update.
/// </summary>
public interface ITileChunkResidencyProvider2D : ITileChunkProvider2D
{
    ValueTask<TileChunkDescriptorQueryResult2D> QueryChunkDescriptorsAsync(int layerId, TileChunkRange2D range, int maximumResults, CancellationToken cancellationToken = default);
    ValueTask<TileChunkPayload2D> LoadChunkAsync(int layerId, TileChunkDescriptor2D descriptor, CancellationToken cancellationToken = default);
}

public readonly record struct TilemapStreamingStatistics2D(
    long UpdateNumber,
    int ProviderChunks,
    int LoadedChunks,
    int EvictedChunks,
    int ResidentChunks,
    int PublishedChunks,
    bool ProviderQueryTruncated);

/// <summary>
/// Bounded sparse tile streaming controller. It owns the streamed content of one Tilemap2D layer and never performs GPU work;
/// TilemapRenderer2D independently uploads only newly-published visible chunks on the RHI owner thread.
/// </summary>
public sealed class TilemapChunkStreamer2D
{
    private readonly Tilemap2D _tilemap;
    private readonly int _layerId;
    private readonly ITileChunkProvider2D _provider;
    private readonly Dictionary<TileChunkCoordinate2D, ResidentChunk> _resident = new();
    private readonly HashSet<TileChunkCoordinate2D> _desiredScratch = new();
    private readonly List<TileChunkCoordinate2D> _staleScratch = new();
    // Lazy priority queue: touches append a new age entry; stale queue entries are discarded during eviction.
    // This removes the previous O(resident) scan for every over-budget eviction.
    private readonly PriorityQueue<TileChunkCoordinate2D, long> _evictionQueue = new();
    private long _updateNumber;

    public TilemapChunkStreamer2D(Tilemap2D tilemap, int layerId, ITileChunkProvider2D provider)
    {
        _tilemap = tilemap ?? throw new ArgumentNullException(nameof(tilemap));
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        _layerId = layerId;
        // Resolve eagerly so a bad layer ID fails at construction rather than after async I/O.
        _ = _tilemap.GetTile(layerId, 0, 0);
    }

    public int MaximumProviderResults { get; set; } = 1024;
    public int MaximumLoadsPerUpdate { get; set; } = 64;
    public int MaximumResidentChunks { get; set; } = 1024;
    public int KeepAliveUpdates { get; set; } = 2;
    public TilemapStreamingStatistics2D Statistics { get; private set; }

    public async ValueTask<TilemapStreamingStatistics2D> UpdateAsync(RectF2D localWorldBounds, int preloadMarginChunks = 1, CancellationToken cancellationToken = default)
    {
        if (preloadMarginChunks < 0 || preloadMarginChunks > 1024) throw new ArgumentOutOfRangeException(nameof(preloadMarginChunks));
        if (MaximumProviderResults < 1 || MaximumLoadsPerUpdate < 1 || MaximumResidentChunks < 1 || KeepAliveUpdates < 0)
            throw new InvalidOperationException("Tilemap streaming budgets must be positive (KeepAliveUpdates may be zero).");
        ValidateBounds(localWorldBounds);

        var update = checked(++_updateNumber);
        var range = ComputeChunkRange(localWorldBounds, preloadMarginChunks);
        _desiredScratch.Clear();
        var loaded = 0;
        var changed = false;
        var providerChunks = 0;
        var providerTruncated = false;

        if (_provider is ITileChunkResidencyProvider2D residencyProvider)
        {
            var descriptors = await residencyProvider.QueryChunkDescriptorsAsync(_layerId, range, MaximumProviderResults, cancellationToken).ConfigureAwait(false);
            if (descriptors.Chunks is null) throw new InvalidOperationException("Tile chunk residency provider returned a null descriptor collection.");
            if (descriptors.Chunks.Count > MaximumProviderResults) throw new InvalidOperationException("Tile chunk residency provider exceeded maximumResults.");
            providerChunks = descriptors.Chunks.Count;
            providerTruncated = descriptors.Truncated;
            for (var i = 0; i < descriptors.Chunks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var descriptor = descriptors.Chunks[i];
                ValidateProviderCoordinate(descriptor.Coordinate, range);
                _desiredScratch.Add(descriptor.Coordinate);
                if (_resident.TryGetValue(descriptor.Coordinate, out var existing))
                {
                    _resident[descriptor.Coordinate] = existing with { LastDesiredUpdate = update };
                    _evictionQueue.Enqueue(descriptor.Coordinate, update);
                    if (string.Equals(existing.VersionToken, descriptor.VersionToken, StringComparison.Ordinal)) continue;
                }
                if (loaded >= MaximumLoadsPerUpdate) continue;
                var payload = await residencyProvider.LoadChunkAsync(_layerId, descriptor, cancellationToken).ConfigureAwait(false);
                if (payload.Coordinate != descriptor.Coordinate)
                    throw new InvalidOperationException($"Tile chunk residency provider loaded {payload.Coordinate} for requested descriptor {descriptor.Coordinate}.");
                if (!string.Equals(payload.VersionToken, descriptor.VersionToken, StringComparison.Ordinal))
                    throw new InvalidOperationException($"Tile chunk residency provider version mismatch for {descriptor.Coordinate}.");
                ValidatePayload(payload, range);
                ApplyResidentPayload(payload, update, ref changed);
                loaded++;
            }
        }
        else
        {
            var query = await _provider.QueryChunksAsync(_layerId, range, MaximumProviderResults, cancellationToken).ConfigureAwait(false);
            if (query.Chunks is null) throw new InvalidOperationException("Tile chunk provider returned a null chunk collection.");
            if (query.Chunks.Count > MaximumProviderResults) throw new InvalidOperationException("Tile chunk provider exceeded maximumResults.");
            providerChunks = query.Chunks.Count;
            providerTruncated = query.Truncated;
            for (var i = 0; i < query.Chunks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var payload = query.Chunks[i];
                ValidatePayload(payload, range);
                _desiredScratch.Add(payload.Coordinate);
                if (_resident.TryGetValue(payload.Coordinate, out var existing))
                {
                    _resident[payload.Coordinate] = existing with { LastDesiredUpdate = update };
                    _evictionQueue.Enqueue(payload.Coordinate, update);
                    if (string.Equals(existing.VersionToken, payload.VersionToken, StringComparison.Ordinal)) continue;
                }
                if (loaded >= MaximumLoadsPerUpdate) continue;
                ApplyResidentPayload(payload, update, ref changed);
                loaded++;
            }
        }

        var evicted = 0;
        // A truncated provider result is not a complete desired set. Avoid treating omitted chunks as invisible,
        // but still enforce the hard resident budget using oldest-access eviction below.
        if (!providerTruncated)
        {
            _staleScratch.Clear();
            foreach (var pair in _resident)
            {
                if (_desiredScratch.Contains(pair.Key)) continue;
                if (update - pair.Value.LastDesiredUpdate <= KeepAliveUpdates) continue;
                _staleScratch.Add(pair.Key);
            }
            foreach (var coordinate in _staleScratch)
            {
                if (_tilemap.ClearChunkForStreaming(_layerId, coordinate)) changed = true;
                _resident.Remove(coordinate);
                evicted++;
            }
        }

        while (_resident.Count > MaximumResidentChunks)
        {
            var found = false;
            var oldestCoordinate = default(TileChunkCoordinate2D);
            while (_evictionQueue.TryDequeue(out var candidate, out var touchedAt))
            {
                if (!_resident.TryGetValue(candidate, out var resident)) continue;
                if (resident.LastDesiredUpdate != touchedAt) continue; // stale lazy-queue entry
                oldestCoordinate = candidate;
                found = true;
                break;
            }
            if (!found) break;
            if (_tilemap.ClearChunkForStreaming(_layerId, oldestCoordinate)) changed = true;
            _resident.Remove(oldestCoordinate);
            evicted++;
        }

        var published = changed ? _tilemap.PublishChanges() : 0;
        Statistics = new TilemapStreamingStatistics2D(update, providerChunks, loaded, evicted, _resident.Count, published, providerTruncated);
        return Statistics;
    }

    private void ApplyResidentPayload(in TileChunkPayload2D payload, long update, ref bool changed)
    {
        var cellChanges = ApplyPayload(payload);
        _resident[payload.Coordinate] = new ResidentChunk(payload.VersionToken, update, update);
        _evictionQueue.Enqueue(payload.Coordinate, update);
        if (cellChanges > 0) changed = true;
    }

    private void ValidatePayload(in TileChunkPayload2D payload, in TileChunkRange2D range)
    {
        ValidateProviderCoordinate(payload.Coordinate, range);
        var expected = checked(_tilemap.Options.ChunkSize * _tilemap.Options.ChunkSize);
        if (payload.Cells.Length != expected)
            throw new InvalidDataException($"Streamed chunk {payload.Coordinate} contains {payload.Cells.Length} cells; expected {expected}.");
    }

    private static void ValidateProviderCoordinate(in TileChunkCoordinate2D coordinate, in TileChunkRange2D range)
    {
        if (!range.Contains(coordinate)) throw new InvalidOperationException($"Tile chunk provider returned {coordinate} outside requested range {range}.");
    }

    private int ApplyPayload(in TileChunkPayload2D payload)
        => _tilemap.SetChunkForStreaming(_layerId, payload.Coordinate, payload.Cells.Span);

    public void Clear(bool publish = true)
    {
        var changed = false;
        foreach (var coordinate in _resident.Keys)
            if (_tilemap.ClearChunkForStreaming(_layerId, coordinate)) changed = true;
        _resident.Clear();
        _desiredScratch.Clear();
        _staleScratch.Clear();
        _evictionQueue.Clear();
        if (publish && changed) _tilemap.PublishChanges();
    }

    private TileChunkRange2D ComputeChunkRange(RectF2D bounds, int margin)
    {
        var origin = _tilemap.RenderOrigin;
        var tileSize = _tilemap.Options.TileSize;
        var chunkSize = _tilemap.Options.ChunkSize;
        TilemapProjection2D.WorldBoundsToTileRange(bounds, origin, tileSize, _tilemap.Options.Projection, _tilemap.Options.ProjectionParameters, out var minTileX, out var minTileY, out var maxTileX, out var maxTileY);
        var minX = SaturatingSubtract(FloorDiv(minTileX, chunkSize), margin);
        var minY = SaturatingSubtract(FloorDiv(minTileY, chunkSize), margin);
        var maxX = SaturatingAdd(FloorDiv(maxTileX, chunkSize), margin);
        var maxY = SaturatingAdd(FloorDiv(maxTileY, chunkSize), margin);
        return new TileChunkRange2D(minX, minY, maxX, maxY);
    }

    private static void ValidateBounds(RectF2D bounds)
    {
        if (bounds.Width < 0f || bounds.Height < 0f || !float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y)
            || !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || !float.IsFinite(bounds.Right) || !float.IsFinite(bounds.Bottom))
            throw new ArgumentOutOfRangeException(nameof(bounds));
    }

    private static long FloorDiv(long value, int divisor) { var q = value / divisor; var r = value % divisor; return r < 0 ? q - 1 : q; }
    private static long SaturatingAdd(long value, int amount) => value > long.MaxValue - amount ? long.MaxValue : value + amount;
    private static long SaturatingSubtract(long value, int amount) => value < long.MinValue + amount ? long.MinValue : value - amount;

    private readonly record struct ResidentChunk(string VersionToken, long LoadedUpdate, long LastDesiredUpdate);
}

/// <summary>Deterministic in-memory sparse provider useful for generated worlds, tests and applications that own chunk generation.</summary>
public sealed class MemoryTileChunkProvider2D : ITileChunkProvider2D
{
    private readonly object _gate = new();
    private readonly Dictionary<int, LayerStore> _layers = new();

    public void Set(int layerId, TileChunkCoordinate2D coordinate, ReadOnlySpan<TileCell2D> cells, string versionToken = "")
    {
        if (cells.IsEmpty) throw new ArgumentException("Chunk cells cannot be empty.", nameof(cells));
        var copy = cells.ToArray();
        lock (_gate)
        {
            if (!_layers.TryGetValue(layerId, out var layer)) _layers.Add(layerId, layer = new LayerStore());
            layer.Set(coordinate, new StoredChunk(copy, versionToken ?? string.Empty));
        }
    }

    public bool Remove(int layerId, TileChunkCoordinate2D coordinate)
    {
        lock (_gate) return _layers.TryGetValue(layerId, out var layer) && layer.Remove(coordinate);
    }

    public ValueTask<TileChunkQueryResult2D> QueryChunksAsync(int layerId, TileChunkRange2D range, int maximumResults, CancellationToken cancellationToken = default)
    {
        if (maximumResults < 1) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_layers.TryGetValue(layerId, out var layer)) return ValueTask.FromResult(new TileChunkQueryResult2D(Array.Empty<TileChunkPayload2D>(), false));
            return ValueTask.FromResult(layer.Query(range, maximumResults));
        }
    }

    private sealed class LayerStore
    {
        private readonly List<long> _rows = new();
        private readonly Dictionary<long, List<long>> _columns = new();
        private readonly Dictionary<TileChunkCoordinate2D, StoredChunk> _chunks = new();

        public void Set(TileChunkCoordinate2D coordinate, StoredChunk chunk)
        {
            if (_chunks.TryAdd(coordinate, chunk))
            {
                if (!_columns.TryGetValue(coordinate.Y, out var columns))
                {
                    columns = new List<long>(8);
                    _columns.Add(coordinate.Y, columns);
                    _rows.Insert(LowerBound(_rows, coordinate.Y), coordinate.Y);
                }
                columns.Insert(LowerBound(columns, coordinate.X), coordinate.X);
            }
            else _chunks[coordinate] = chunk;
        }

        public bool Remove(TileChunkCoordinate2D coordinate)
        {
            if (!_chunks.Remove(coordinate)) return false;
            var columns = _columns[coordinate.Y];
            var columnIndex = columns.BinarySearch(coordinate.X);
            if (columnIndex >= 0) columns.RemoveAt(columnIndex);
            if (columns.Count == 0)
            {
                _columns.Remove(coordinate.Y);
                var rowIndex = _rows.BinarySearch(coordinate.Y);
                if (rowIndex >= 0) _rows.RemoveAt(rowIndex);
            }
            return true;
        }

        public TileChunkQueryResult2D Query(TileChunkRange2D range, int maximumResults)
        {
            var output = new List<TileChunkPayload2D>(Math.Min(maximumResults, 64));
            var truncated = false;
            for (var rowIndex = LowerBound(_rows, range.MinimumY); rowIndex < _rows.Count; rowIndex++)
            {
                var y = _rows[rowIndex];
                if (y > range.MaximumY) break;
                var columns = _columns[y];
                for (var columnIndex = LowerBound(columns, range.MinimumX); columnIndex < columns.Count; columnIndex++)
                {
                    var x = columns[columnIndex];
                    if (x > range.MaximumX) break;
                    if (output.Count == maximumResults) { truncated = true; return new TileChunkQueryResult2D(output, truncated); }
                    var coordinate = new TileChunkCoordinate2D(x, y);
                    var chunk = _chunks[coordinate];
                    output.Add(new TileChunkPayload2D(coordinate, chunk.Cells, chunk.VersionToken));
                }
            }
            return new TileChunkQueryResult2D(output, truncated);
        }

        private static int LowerBound(List<long> values, long target)
        {
            var low = 0; var high = values.Count;
            while (low < high)
            {
                var middle = low + ((high - low) >> 1);
                if (values[middle] < target) low = middle + 1; else high = middle;
            }
            return low;
        }
    }

    private readonly record struct StoredChunk(TileCell2D[] Cells, string VersionToken);
}
