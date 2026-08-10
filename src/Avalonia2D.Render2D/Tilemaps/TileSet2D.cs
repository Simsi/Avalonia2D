namespace Avalonia2D.Render2D.Tilemaps;

internal enum TileSetChangeKind2D : byte { Set = 1, Remove = 2 }
internal readonly record struct TileSetChange2D(long Version, int TileId, TileSetChangeKind2D Kind);
internal readonly record struct TileSetChangeRead2D(int Count, int RequiredCount, long CurrentVersion, bool HistoryGap);

public sealed class TileSet2D
{
    private const int ChangeHistoryCapacity = 4096;
    private readonly object _gate = new();
    private readonly Dictionary<int, TileDefinition2D> _definitions = new();
    private readonly TileSetChange2D[] _changes = new TileSetChange2D[ChangeHistoryCapacity];
    private long _version;

    public event EventHandler? Changed;
    public long Version { get { lock (_gate) return _version; } }
    public int Count { get { lock (_gate) return _definitions.Count; } }

    public void Set(TileDefinition2D definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        definition.Validate();
        lock (_gate)
        {
            _definitions[definition.TileId] = definition;
            AppendChangeLocked(definition.TileId, TileSetChangeKind2D.Set);
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public bool Remove(int tileId)
    {
        bool removed;
        lock (_gate)
        {
            removed = _definitions.Remove(tileId);
            if (removed) AppendChangeLocked(tileId, TileSetChangeKind2D.Remove);
        }
        if (removed) Changed?.Invoke(this, EventArgs.Empty);
        return removed;
    }

    public TileDefinition2D Get(int tileId)
    {
        lock (_gate)
            return _definitions.TryGetValue(tileId, out var definition) ? definition : throw new KeyNotFoundException($"Tile id {tileId} is not defined.");
    }

    public bool TryGet(int tileId, out TileDefinition2D? definition)
    {
        lock (_gate) return _definitions.TryGetValue(tileId, out definition);
    }

    public TileDefinition2D[] CaptureDefinitions()
    {
        lock (_gate) return _definitions.Values.OrderBy(static item => item.TileId).ToArray();
    }

    internal TileDefinition2D[] CaptureDefinitions(out long version)
    {
        lock (_gate)
        {
            version = _version;
            return _definitions.Values.OrderBy(static item => item.TileId).ToArray();
        }
    }

    internal TileSetChangeRead2D ReadChanges(long sinceVersion, Span<TileSetChange2D> destination)
    {
        lock (_gate)
        {
            if (sinceVersion < -1 || sinceVersion > _version) return new TileSetChangeRead2D(0, 0, _version, true);
            if (sinceVersion == _version) return new TileSetChangeRead2D(0, 0, _version, false);
            var firstRetainedVersion = Math.Max(1L, _version - ChangeHistoryCapacity + 1L);
            if (sinceVersion + 1 < firstRetainedVersion)
                return new TileSetChangeRead2D(0, checked((int)Math.Min(int.MaxValue, _version - sinceVersion)), _version, true);
            var required = checked((int)(_version - sinceVersion));
            if (destination.Length < required) return new TileSetChangeRead2D(0, required, _version, false);
            for (var offset = 0; offset < required; offset++)
            {
                var version = sinceVersion + offset + 1;
                var item = _changes[(int)(version % ChangeHistoryCapacity)];
                if (item.Version != version) return new TileSetChangeRead2D(0, required, _version, true);
                destination[offset] = item;
            }
            return new TileSetChangeRead2D(required, required, _version, false);
        }
    }

    private void AppendChangeLocked(int tileId, TileSetChangeKind2D kind)
    {
        var version = checked(++_version);
        _changes[(int)(version % ChangeHistoryCapacity)] = new TileSetChange2D(version, tileId, kind);
    }
}
