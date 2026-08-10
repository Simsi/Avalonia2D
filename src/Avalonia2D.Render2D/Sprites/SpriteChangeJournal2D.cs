namespace Avalonia2D.Render2D.Sprites;

internal sealed class SpriteChangeJournal2D
{
    public const int DefaultCapacity = 65_536;
    public const int MaximumCapacity = 262_144;

    private SpriteChangeRecord2D[] _entries;
    private int _start;
    private int _count;

    public SpriteChangeJournal2D(int capacity = DefaultCapacity)
    {
        if (capacity < 64 || capacity > MaximumCapacity) throw new ArgumentOutOfRangeException(nameof(capacity));
        _entries = new SpriteChangeRecord2D[capacity];
    }

    public int Capacity => _entries.Length;
    public long OldestVersion => _count == 0 ? 0 : _entries[_start].Version;
    public long LatestVersion => _count == 0 ? 0 : _entries[(_start + _count - 1) % _entries.Length].Version;

    public void Append(SpriteChangeRecord2D record)
    {
        if (record.Version <= 0) throw new ArgumentOutOfRangeException(nameof(record));
        if (_count == _entries.Length && _entries.Length < MaximumCapacity)
            Grow();

        if (_count < _entries.Length)
        {
            _entries[(_start + _count) % _entries.Length] = record;
            _count++;
            return;
        }

        _entries[_start] = record;
        _start = (_start + 1) % _entries.Length;
    }

    private void Grow()
    {
        var nextLength = Math.Min(MaximumCapacity, checked(_entries.Length * 2));
        var next = new SpriteChangeRecord2D[nextLength];
        for (var i = 0; i < _count; i++)
            next[i] = _entries[(_start + i) % _entries.Length];
        _entries = next;
        _start = 0;
    }

    public SpriteChangeReadResult2D ReadSince(long afterVersion, Span<SpriteChangeRecord2D> destination)
    {
        if (afterVersion < 0) throw new ArgumentOutOfRangeException(nameof(afterVersion));
        var latest = LatestVersion;
        if (_count == 0 || afterVersion >= latest) return new SpriteChangeReadResult2D(0, latest, false);

        var oldest = OldestVersion;
        var hasGap = afterVersion != 0 && afterVersion < oldest - 1;
        var written = 0;
        for (var i = 0; i < _count && written < destination.Length; i++)
        {
            var entry = _entries[(_start + i) % _entries.Length];
            if (entry.Version <= afterVersion) continue;
            destination[written++] = entry;
        }
        return new SpriteChangeReadResult2D(written, latest, hasGap);
    }
}
