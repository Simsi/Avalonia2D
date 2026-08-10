namespace Avalonia2D.Physics.Dynamics;

/// <summary>
/// Retained broad-phase pair topology. Potential fixture pairs survive across steps and the deterministic
/// sorted key view is rebuilt only when topology changes, never as a mandatory per-step HashSet/sort pass.
/// Touching state uses a step epoch for deterministic began/persisted/ended events without a per-step O(P) reset scan.
/// </summary>
internal sealed class PhysicsPairManager2D
{
    private struct Entry
    {
        public ulong Key;
        public long LastTouchEpoch;
    }

    private Entry[] _entries = new Entry[128];
    private readonly Dictionary<ulong, int> _indices = new(128);
    private ulong[] _orderedKeys = new ulong[128];
    private int _count;
    private bool _orderDirty;
    private long _topologyRevision;
    private long _stepEpoch;

    public int Count => _count;
    public long TopologyRevision => _topologyRevision;

    public void BeginStep()
    {
        if (_stepEpoch == long.MaxValue)
        {
            for (var index = 0; index < _count; index++) _entries[index].LastTouchEpoch = 0;
            _stepEpoch = 1;
            return;
        }
        _stepEpoch++;
        if (_stepEpoch == 0) _stepEpoch = 1;
    }

    public bool Add(ulong key)
    {
        if (_indices.ContainsKey(key)) return false;
        EnsureCapacity(_count + 1);
        _entries[_count] = new Entry { Key = key };
        _indices.Add(key, _count);
        _count++;
        TopologyChanged();
        return true;
    }

    public bool Remove(ulong key)
    {
        if (!_indices.TryGetValue(key, out var index)) return false;
        var last = _count - 1;
        _indices.Remove(key);
        if (index != last)
        {
            var moved = _entries[last];
            _entries[index] = moved;
            _indices[moved.Key] = index;
        }
        _entries[last] = default;
        _count = last;
        TopologyChanged();
        return true;
    }

    public void MarkTouching(ulong key)
    {
        if (!_indices.TryGetValue(key, out var index)) throw new InvalidOperationException($"Physics pair {key} is not retained.");
        _entries[index].LastTouchEpoch = _stepEpoch;
    }

    public bool WasTouching(ulong key)
        => _indices.TryGetValue(key, out var index) && _stepEpoch > 1 && _entries[index].LastTouchEpoch == _stepEpoch - 1;

    public bool IsTouching(ulong key)
        => _indices.TryGetValue(key, out var index) && _entries[index].LastTouchEpoch == _stepEpoch;

    public ReadOnlySpan<ulong> OrderedKeys
    {
        get
        {
            if (_orderDirty)
            {
                EnsureOrderedCapacity(_count);
                for (var index = 0; index < _count; index++) _orderedKeys[index] = _entries[index].Key;
                Array.Sort(_orderedKeys, 0, _count);
                _orderDirty = false;
            }
            return _orderedKeys.AsSpan(0, _count);
        }
    }

    public void Clear()
    {
        Array.Clear(_entries);
        _indices.Clear();
        _count = 0;
        _orderDirty = false;
        _topologyRevision = 0;
        _stepEpoch = 0;
    }

    private void TopologyChanged()
    {
        _orderDirty = true;
        _topologyRevision++;
        if (_topologyRevision == 0) _topologyRevision++;
    }

    private void EnsureCapacity(int required)
    {
        if (required <= _entries.Length) return;
        var capacity = _entries.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _entries, capacity);
    }

    private void EnsureOrderedCapacity(int required)
    {
        if (required <= _orderedKeys.Length) return;
        var capacity = _orderedKeys.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _orderedKeys, capacity);
    }
}
