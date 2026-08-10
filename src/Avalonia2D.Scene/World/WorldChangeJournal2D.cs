namespace Avalonia2D.Scene.World;

public enum WorldChangeKind2D : byte
{
    NodeCreated = 1,
    NodeDestroyed = 2,
    TransformChanged = 3,
    ParentChanged = 4,
    EnabledChanged = 5,
    NameChanged = 6
}

public readonly record struct WorldChange2D(long Version, WorldChangeKind2D Kind, NodeHandle2D Node, NodeHandle2D RelatedNode);

public readonly record struct WorldChangeReadResult2D(int Count, bool HasGap, long LatestVersion);

public sealed class WorldChangeJournal2D
{
    private readonly WorldChange2D[] _entries;
    private long _latestVersion;
    private int _count;
    private int _next;

    public WorldChangeJournal2D(int capacity = 4096)
    {
        if (capacity < 64 || capacity > 1_048_576) throw new ArgumentOutOfRangeException(nameof(capacity));
        _entries = new WorldChange2D[capacity];
    }

    public int Capacity => _entries.Length;
    public long LatestVersion => _latestVersion;

    internal long Append(WorldChangeKind2D kind, NodeHandle2D node, NodeHandle2D relatedNode = default)
    {
        var version = ++_latestVersion;
        _entries[_next] = new WorldChange2D(version, kind, node, relatedNode);
        _next = (_next + 1) % _entries.Length;
        if (_count < _entries.Length) _count++;
        return version;
    }

    public WorldChangeReadResult2D ReadAfter(long version, Span<WorldChange2D> destination)
    {
        if (version < 0) throw new ArgumentOutOfRangeException(nameof(version));
        var latest = _latestVersion;
        if (_count == 0 || version >= latest || destination.IsEmpty)
            return new WorldChangeReadResult2D(0, false, latest);

        var oldestIndex = (_next - _count + _entries.Length) % _entries.Length;
        var oldestVersion = _entries[oldestIndex].Version;
        var hasGap = version < oldestVersion - 1;
        var written = 0;
        for (var offset = 0; offset < _count && written < destination.Length; offset++)
        {
            var entry = _entries[(oldestIndex + offset) % _entries.Length];
            if (entry.Version > version) destination[written++] = entry;
        }
        return new WorldChangeReadResult2D(written, hasGap, latest);
    }
}
