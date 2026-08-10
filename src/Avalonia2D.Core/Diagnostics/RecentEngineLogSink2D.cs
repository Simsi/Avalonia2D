namespace Avalonia2D.Core.Diagnostics;

public sealed class RecentEngineLogSink2D : IEngineLogSink2D
{
    private readonly object _gate = new();
    private readonly EngineLogEntry2D[] _entries;
    private int _next;
    private int _count;

    public RecentEngineLogSink2D(int capacity = 512)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _entries = new EngineLogEntry2D[capacity];
    }

    public int Capacity => _entries.Length;

    public void Write(in EngineLogEntry2D entry)
    {
        lock (_gate)
        {
            _entries[_next] = entry;
            _next = (_next + 1) % _entries.Length;
            if (_count < _entries.Length) _count++;
        }
    }

    public EngineLogEntry2D[] Snapshot()
    {
        lock (_gate)
        {
            var result = new EngineLogEntry2D[_count];
            var start = (_next - _count + _entries.Length) % _entries.Length;
            for (var i = 0; i < _count; i++)
            {
                result[i] = _entries[(start + i) % _entries.Length];
            }
            return result;
        }
    }
}
