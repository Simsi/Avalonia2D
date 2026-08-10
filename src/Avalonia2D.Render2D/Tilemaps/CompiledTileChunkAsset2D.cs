using System.Buffers.Binary;
using System.Text;

namespace Avalonia2D.Render2D.Tilemaps;

/// <summary>
/// Compact runtime-ready chunk codec. A2DCHK3 stores RLE TileCell2D runs and an integrity hash;
/// source formats are expected to be converted offline so runtime streaming only parses this payload.
/// </summary>
public static class CompiledTileChunkAsset2D
{
    private static ReadOnlySpan<byte> Magic => "A2DCHK3\0"u8;
    private const int HeaderBytes = 24;
    private const int RunBytes = 12;

    public static byte[] Encode(ReadOnlySpan<TileCell2D> cells, int chunkSize)
    {
        if (chunkSize is not (16 or 32 or 64 or 128)) throw new ArgumentOutOfRangeException(nameof(chunkSize));
        var expected = checked(chunkSize * chunkSize);
        if (cells.Length != expected) throw new ArgumentException($"Compiled chunk must contain exactly {expected} cells.", nameof(cells));
        var runs = 0;
        for (var index = 0; index < cells.Length;)
        {
            var cell = cells[index];
            ValidateCell(cell);
            var end = index + 1;
            while (end < cells.Length && cells[end] == cell) end++;
            runs++;
            index = end;
        }
        var output = new byte[checked(HeaderBytes + runs * RunBytes)];
        Magic.CopyTo(output);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(8, 4), chunkSize);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(12, 4), expected);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16, 4), runs);
        var cursor = HeaderBytes;
        for (var index = 0; index < cells.Length;)
        {
            var cell = cells[index];
            var end = index + 1;
            while (end < cells.Length && cells[end] == cell) end++;
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor, 4), cell.TileId);
            BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(cursor + 4, 4), (uint)cell.Transform);
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(cursor + 8, 4), end - index);
            cursor += RunBytes;
            index = end;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(20, 4), Fnv1a(output.AsSpan(HeaderBytes)));
        return output;
    }

    public static TileCell2D[] Decode(ReadOnlySpan<byte> payload, int expectedChunkSize)
    {
        if (expectedChunkSize is not (16 or 32 or 64 or 128)) throw new ArgumentOutOfRangeException(nameof(expectedChunkSize));
        var cells = new TileCell2D[checked(expectedChunkSize * expectedChunkSize)];
        Decode(payload, cells, expectedChunkSize);
        return cells;
    }

    public static void Decode(ReadOnlySpan<byte> payload, Span<TileCell2D> destination, int expectedChunkSize)
    {
        if (expectedChunkSize is not (16 or 32 or 64 or 128)) throw new ArgumentOutOfRangeException(nameof(expectedChunkSize));
        if (payload.Length < HeaderBytes || !payload[..8].SequenceEqual(Magic)) throw new InvalidDataException("Compiled tile chunk has an invalid A2DCHK3 header.");
        var chunkSize = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(8, 4));
        var cellCount = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(12, 4));
        var runCount = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(16, 4));
        var hash = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(20, 4));
        if (chunkSize != expectedChunkSize) throw new InvalidDataException($"Compiled chunk size {chunkSize} does not match tilemap chunk size {expectedChunkSize}.");
        if (cellCount != checked(chunkSize * chunkSize) || destination.Length != cellCount) throw new InvalidDataException("Compiled tile chunk cell count is inconsistent.");
        if (runCount <= 0 || payload.Length != checked(HeaderBytes + runCount * RunBytes)) throw new InvalidDataException("Compiled tile chunk run table length is invalid.");
        if (Fnv1a(payload[HeaderBytes..]) != hash) throw new InvalidDataException("Compiled tile chunk integrity hash mismatch.");
        var written = 0;
        var cursor = HeaderBytes;
        for (var run = 0; run < runCount; run++, cursor += RunBytes)
        {
            var tileId = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(cursor, 4));
            var transformRaw = BinaryPrimitives.ReadUInt32LittleEndian(payload.Slice(cursor + 4, 4));
            var count = BinaryPrimitives.ReadInt32LittleEndian(payload.Slice(cursor + 8, 4));
            if (tileId < 0 || transformRaw > byte.MaxValue || count <= 0 || count > cellCount - written)
                throw new InvalidDataException("Compiled tile chunk contains an invalid run.");
            var cell = new TileCell2D(tileId, (TileTransformFlags2D)transformRaw);
            ValidateCell(cell);
            destination.Slice(written, count).Fill(cell);
            written += count;
        }
        if (written != cellCount) throw new InvalidDataException("Compiled tile chunk runs do not cover the declared cell count.");
    }

    private static void ValidateCell(in TileCell2D cell)
    {
        if (cell.TileId < 0) throw new ArgumentOutOfRangeException(nameof(cell), "TileId cannot be negative.");
        const TileTransformFlags2D all = TileTransformFlags2D.FlipX | TileTransformFlags2D.FlipY | TileTransformFlags2D.FlipDiagonal;
        if ((cell.Transform & ~all) != 0) throw new ArgumentOutOfRangeException(nameof(cell), "Unknown tile transform flags are not serializable.");
    }

    private static uint Fnv1a(ReadOnlySpan<byte> bytes)
    {
        var hash = 2166136261u;
        for (var index = 0; index < bytes.Length; index++) hash = unchecked((hash ^ bytes[index]) * 16777619u);
        return hash;
    }
}

public readonly record struct CompiledTileChunkEntry2D(
    int LayerId,
    TileChunkCoordinate2D Coordinate,
    string AssetKey,
    string VersionToken = "");

/// <summary>Async byte source suitable for HTTP/package/cache backed compiled-world storage.</summary>
public interface ICompiledTileChunkSource2D
{
    ValueTask<ReadOnlyMemory<byte>> ReadAsync(string assetKey, CancellationToken cancellationToken = default);
}

public sealed class MemoryCompiledTileChunkSource2D : ICompiledTileChunkSource2D
{
    private readonly Dictionary<string, byte[]> _assets = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public void Set(string assetKey, ReadOnlySpan<byte> payload)
    {
        if (string.IsNullOrWhiteSpace(assetKey)) throw new ArgumentException("Asset key is required.", nameof(assetKey));
        lock (_gate) _assets[assetKey] = payload.ToArray();
    }

    public ValueTask<ReadOnlyMemory<byte>> ReadAsync(string assetKey, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (!_assets.TryGetValue(assetKey, out var payload)) throw new FileNotFoundException($"Compiled tile chunk '{assetKey}' was not found.", assetKey);
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(payload);
        }
    }
}

/// <summary>
/// Sparse compiled-world provider. The manifest is indexed by row/column, and only matching A2DCHK3
/// payloads are read/decoded for each query; no dense coordinate enumeration or source-format parsing occurs.
/// </summary>
public sealed class CompiledTileChunkProvider2D : ITileChunkResidencyProvider2D
{
    private readonly int _chunkSize;
    private readonly ICompiledTileChunkSource2D _source;
    private readonly Dictionary<int, LayerIndex> _layers = new();

    public CompiledTileChunkProvider2D(int chunkSize, IEnumerable<CompiledTileChunkEntry2D> entries, ICompiledTileChunkSource2D source)
    {
        if (chunkSize is not (16 or 32 or 64 or 128)) throw new ArgumentOutOfRangeException(nameof(chunkSize));
        ArgumentNullException.ThrowIfNull(entries);
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _chunkSize = chunkSize;
        foreach (var entry in entries)
        {
            if (entry.LayerId <= 0) throw new ArgumentOutOfRangeException(nameof(entries), "Compiled chunk layer IDs must be positive.");
            if (string.IsNullOrWhiteSpace(entry.AssetKey)) throw new ArgumentException("Compiled chunk asset key is required.", nameof(entries));
            if (!_layers.TryGetValue(entry.LayerId, out var layer)) _layers.Add(entry.LayerId, layer = new LayerIndex());
            layer.Add(entry);
        }
    }

    public ValueTask<TileChunkDescriptorQueryResult2D> QueryChunkDescriptorsAsync(int layerId, TileChunkRange2D range, int maximumResults, CancellationToken cancellationToken = default)
    {
        if (maximumResults < 1) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        cancellationToken.ThrowIfCancellationRequested();
        if (!_layers.TryGetValue(layerId, out var layer)) return ValueTask.FromResult(new TileChunkDescriptorQueryResult2D(Array.Empty<TileChunkDescriptor2D>(), false));
        var entries = layer.Query(range, maximumResults, out var truncated);
        var descriptors = new TileChunkDescriptor2D[entries.Count];
        for (var index = 0; index < entries.Count; index++) descriptors[index] = new TileChunkDescriptor2D(entries[index].Coordinate, entries[index].VersionToken);
        return ValueTask.FromResult(new TileChunkDescriptorQueryResult2D(descriptors, truncated));
    }

    public async ValueTask<TileChunkPayload2D> LoadChunkAsync(int layerId, TileChunkDescriptor2D descriptor, CancellationToken cancellationToken = default)
    {
        if (!_layers.TryGetValue(layerId, out var layer) || !layer.TryGet(descriptor.Coordinate, out var entry))
            throw new FileNotFoundException($"Compiled tile chunk {descriptor.Coordinate} in layer {layerId} is not present in the manifest.");
        if (!string.Equals(entry.VersionToken, descriptor.VersionToken, StringComparison.Ordinal))
            throw new InvalidOperationException($"Compiled tile chunk descriptor for {descriptor.Coordinate} is stale.");
        var bytes = await _source.ReadAsync(entry.AssetKey, cancellationToken).ConfigureAwait(false);
        var cells = CompiledTileChunkAsset2D.Decode(bytes.Span, _chunkSize);
        return new TileChunkPayload2D(entry.Coordinate, cells, entry.VersionToken);
    }

    public async ValueTask<TileChunkQueryResult2D> QueryChunksAsync(int layerId, TileChunkRange2D range, int maximumResults, CancellationToken cancellationToken = default)
    {
        if (maximumResults < 1) throw new ArgumentOutOfRangeException(nameof(maximumResults));
        if (!_layers.TryGetValue(layerId, out var layer)) return new TileChunkQueryResult2D(Array.Empty<TileChunkPayload2D>(), false);
        var entries = layer.Query(range, maximumResults, out var truncated);
        var output = new TileChunkPayload2D[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = entries[index];
            var bytes = await _source.ReadAsync(entry.AssetKey, cancellationToken).ConfigureAwait(false);
            var cells = CompiledTileChunkAsset2D.Decode(bytes.Span, _chunkSize);
            output[index] = new TileChunkPayload2D(entry.Coordinate, cells, entry.VersionToken);
        }
        return new TileChunkQueryResult2D(output, truncated);
    }

    private sealed class LayerIndex
    {
        private readonly List<long> _rows = new();
        private readonly Dictionary<long, List<long>> _columns = new();
        private readonly Dictionary<TileChunkCoordinate2D, CompiledTileChunkEntry2D> _entries = new();

        public void Add(in CompiledTileChunkEntry2D entry)
        {
            if (!_entries.TryAdd(entry.Coordinate, entry)) throw new ArgumentException($"Duplicate compiled chunk coordinate {entry.Coordinate} in layer {entry.LayerId}.");
            if (!_columns.TryGetValue(entry.Coordinate.Y, out var columns))
            {
                columns = new List<long>(8); _columns.Add(entry.Coordinate.Y, columns); _rows.Insert(LowerBound(_rows, entry.Coordinate.Y), entry.Coordinate.Y);
            }
            columns.Insert(LowerBound(columns, entry.Coordinate.X), entry.Coordinate.X);
        }

        public bool TryGet(in TileChunkCoordinate2D coordinate, out CompiledTileChunkEntry2D entry)
            => _entries.TryGetValue(coordinate, out entry);

        public List<CompiledTileChunkEntry2D> Query(TileChunkRange2D range, int maximumResults, out bool truncated)
        {
            var result = new List<CompiledTileChunkEntry2D>(Math.Min(maximumResults, 64));
            for (var rowIndex = LowerBound(_rows, range.MinimumY); rowIndex < _rows.Count; rowIndex++)
            {
                var y = _rows[rowIndex]; if (y > range.MaximumY) break;
                var columns = _columns[y];
                for (var columnIndex = LowerBound(columns, range.MinimumX); columnIndex < columns.Count; columnIndex++)
                {
                    var x = columns[columnIndex]; if (x > range.MaximumX) break;
                    if (result.Count == maximumResults) { truncated = true; return result; }
                    result.Add(_entries[new TileChunkCoordinate2D(x, y)]);
                }
            }
            truncated = false; return result;
        }

        private static int LowerBound(List<long> values, long target)
        {
            var low = 0; var high = values.Count;
            while (low < high) { var middle = low + ((high - low) >> 1); if (values[middle] < target) low = middle + 1; else high = middle; }
            return low;
        }
    }
}
