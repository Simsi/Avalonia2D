namespace Avalonia2D.Render2D.Rendering;

[Flags]
internal enum RetainedSceneChangeKind2D : byte
{
    None = 0,
    Created = 1 << 0,
    Updated = 1 << 1,
    Destroyed = 1 << 2
}

internal readonly record struct RetainedSceneChange2D<THandle>(
    long PublicationVersion,
    THandle Handle,
    RetainedSceneChangeKind2D Kind)
    where THandle : struct;

internal readonly record struct RetainedSceneChangeReadResult2D(
    int Count,
    long LatestPublicationVersion,
    bool HasGap,
    bool Truncated);

/// <summary>
/// Fixed-capacity publication journal used by retained scene stores. Mutations are deduplicated by
/// the scene before append, so the normal cost is proportional to changed slots rather than scene size.
/// A lagging reader receives HasGap=true and performs one authoritative retained resynchronization.
/// </summary>
internal sealed class RetainedSceneChangeJournal2D<THandle> where THandle : struct
{
    private readonly RetainedSceneChange2D<THandle>[] _entries;
    private int _start;
    private int _count;
    private long _overwrittenPublicationVersion;

    public RetainedSceneChangeJournal2D(int capacity = 16_384)
    {
        if (capacity < 64) throw new ArgumentOutOfRangeException(nameof(capacity));
        _entries = new RetainedSceneChange2D<THandle>[capacity];
    }

    public int Capacity => _entries.Length;
    public long OldestPublicationVersion => _count == 0 ? 0 : _entries[_start].PublicationVersion;
    public long LatestPublicationVersion => _count == 0 ? 0 : _entries[(_start + _count - 1) % _entries.Length].PublicationVersion;

    public void Append(in RetainedSceneChange2D<THandle> change)
    {
        if (change.PublicationVersion <= 0) throw new ArgumentOutOfRangeException(nameof(change));
        if (_count < _entries.Length)
        {
            _entries[(_start + _count) % _entries.Length] = change;
            _count++;
            return;
        }

        _overwrittenPublicationVersion = Math.Max(_overwrittenPublicationVersion, _entries[_start].PublicationVersion);
        _entries[_start] = change;
        _start = (_start + 1) % _entries.Length;
    }

    public RetainedSceneChangeReadResult2D ReadSince(long afterPublicationVersion, Span<RetainedSceneChange2D<THandle>> destination)
    {
        if (afterPublicationVersion < 0) throw new ArgumentOutOfRangeException(nameof(afterPublicationVersion));
        var latest = LatestPublicationVersion;
        if (_count == 0 || afterPublicationVersion >= latest)
            return new RetainedSceneChangeReadResult2D(0, latest, false, false);

        var hasGap = afterPublicationVersion < _overwrittenPublicationVersion;
        var written = 0;
        var truncated = false;
        for (var index = 0; index < _count; index++)
        {
            var entry = _entries[(_start + index) % _entries.Length];
            if (entry.PublicationVersion <= afterPublicationVersion) continue;
            if (written >= destination.Length)
            {
                truncated = true;
                break;
            }
            destination[written++] = entry;
        }
        return new RetainedSceneChangeReadResult2D(written, latest, hasGap, truncated);
    }
}
