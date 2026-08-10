using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Sprites;

/// <summary>
/// Persistent two-tier uniform grid backed by cache-friendly open-addressed cell tables.
/// Cell metadata is stored in flat arrays; no managed object is allocated per occupied cell.
/// Membership removal is intrusive/O(memberships), and sprites covering too many coarse cells
/// are kept in a compact large-object tier instead of exploding grid occupancy.
/// </summary>
internal sealed class SpriteSpatialIndex2D
{
    private readonly CellTable _fineCells = new(256);
    private readonly CellTable _coarseCells = new(64);
    private readonly float _fineCellSize;
    private readonly float _coarseCellSize;
    private readonly int _maximumFineCellsPerSprite;
    private readonly int _maximumCoarseCellsPerSprite;

    private byte[] _tiers = new byte[256]; // 0 none, 1 fine, 2 coarse, 3 large
    private RectF2D[] _bounds = new RectF2D[256];
    private int[] _slotMembershipHead = CreateMinusOne(256);
    private int[] _largeIndexBySlot = CreateMinusOne(256);
    private int[] _visitStamps = new int[256];
    private int _visitStamp;

    private Membership[] _memberships = new Membership[512];
    private int _membershipCount;
    private int _freeMembership = -1;

    private int[] _largeSlots = new int[64];
    private int _largeCount;

    public SpriteSpatialIndex2D(
        float fineCellSize = 64f,
        float coarseCellSize = 512f,
        int maximumFineCellsPerSprite = 16,
        int maximumCoarseCellsPerSprite = 64)
    {
        if (!float.IsFinite(fineCellSize) || fineCellSize <= 1f) throw new ArgumentOutOfRangeException(nameof(fineCellSize));
        if (!float.IsFinite(coarseCellSize) || coarseCellSize <= fineCellSize) throw new ArgumentOutOfRangeException(nameof(coarseCellSize));
        if (maximumFineCellsPerSprite < 1 || maximumFineCellsPerSprite > 4096) throw new ArgumentOutOfRangeException(nameof(maximumFineCellsPerSprite));
        if (maximumCoarseCellsPerSprite < 1 || maximumCoarseCellsPerSprite > 16384) throw new ArgumentOutOfRangeException(nameof(maximumCoarseCellsPerSprite));
        _fineCellSize = fineCellSize;
        _coarseCellSize = coarseCellSize;
        _maximumFineCellsPerSprite = maximumFineCellsPerSprite;
        _maximumCoarseCellsPerSprite = maximumCoarseCellsPerSprite;
    }

    public int IndexedCount { get; private set; }
    public int FineCellCount => _fineCells.Count;
    public int CoarseCellCount => _coarseCells.Count;
    public int LargeObjectCount => _largeCount;

    public void Clear()
    {
        _fineCells.Clear();
        _coarseCells.Clear();
        Array.Clear(_tiers);
        Array.Clear(_bounds);
        Array.Fill(_slotMembershipHead, -1);
        Array.Fill(_largeIndexBySlot, -1);
        Array.Clear(_visitStamps);
        _visitStamp = 0;
        _membershipCount = 0;
        _freeMembership = -1;
        _largeCount = 0;
        IndexedCount = 0;
    }

    public void Update(int slot, in RectF2D bounds, bool shouldIndex)
    {
        EnsureSlotCapacity(slot + 1);
        if (!shouldIndex)
        {
            Remove(slot);
            return;
        }

        var tier = _tiers[slot];
        if (tier != 0)
        {
            if (_bounds[slot] == bounds) return;

            // Most animated sprites move inside the same spatial cell. Do not unlink/relink
            // intrusive membership unless the selected tier or covered cell range actually changes.
            // This keeps transform-only updates at O(1) spatial metadata work for the common case.
            var fineRange = ToCellRange(bounds, _fineCellSize);
            if (tier == 1 && fineRange.CellCount <= _maximumFineCellsPerSprite &&
                fineRange == ToCellRange(_bounds[slot], _fineCellSize))
            {
                _bounds[slot] = bounds;
                return;
            }

            if (tier == 2 && fineRange.CellCount > _maximumFineCellsPerSprite)
            {
                var coarseRange = ToCellRange(bounds, _coarseCellSize);
                if (coarseRange.CellCount <= _maximumCoarseCellsPerSprite &&
                    coarseRange == ToCellRange(_bounds[slot], _coarseCellSize))
                {
                    _bounds[slot] = bounds;
                    return;
                }
            }
            else if (tier == 3 && fineRange.CellCount > _maximumFineCellsPerSprite)
            {
                var coarseRange = ToCellRange(bounds, _coarseCellSize);
                if (coarseRange.CellCount > _maximumCoarseCellsPerSprite)
                {
                    _bounds[slot] = bounds;
                    return;
                }
            }
        }

        Remove(slot);
        var fine = ToCellRange(bounds, _fineCellSize);
        if (fine.CellCount <= _maximumFineCellsPerSprite)
        {
            AddToGrid(slot, fine, _fineCells, tier: 1);
        }
        else
        {
            var coarse = ToCellRange(bounds, _coarseCellSize);
            if (coarse.CellCount <= _maximumCoarseCellsPerSprite) AddToGrid(slot, coarse, _coarseCells, tier: 2);
            else AddLarge(slot);
        }
        _bounds[slot] = bounds;
        IndexedCount++;
    }

    public void Remove(int slot)
    {
        if ((uint)slot >= (uint)_tiers.Length || _tiers[slot] == 0) return;
        switch (_tiers[slot])
        {
            case 1: RemoveGridMemberships(slot, _fineCells); break;
            case 2: RemoveGridMemberships(slot, _coarseCells); break;
            case 3: RemoveLarge(slot); break;
        }
        _tiers[slot] = 0;
        _bounds[slot] = default;
        _slotMembershipHead[slot] = -1;
        IndexedCount--;
    }

    public int Query(in RectF2D bounds, ref int[] destination)
    {
        var stamp = NextVisitStamp();
        var count = 0;
        QueryGrid(bounds, _fineCellSize, _fineCells, stamp, ref destination, ref count);
        QueryGrid(bounds, _coarseCellSize, _coarseCells, stamp, ref destination, ref count);
        for (var index = 0; index < _largeCount; index++) AddUnique(_largeSlots[index], stamp, ref destination, ref count);
        return count;
    }

    private void QueryGrid(in RectF2D bounds, float cellSize, CellTable cells, int stamp, ref int[] destination, ref int count)
    {
        if (cells.Count == 0) return;
        var range = ToCellRange(bounds, cellSize);
        var requestedCells = range.CellCount;
        if (requestedCells <= Math.Max(4096L, cells.Count * 4L))
        {
            for (long y = range.MinY; y <= range.MaxY; y++)
            for (long x = range.MinX; x <= range.MaxX; x++)
            {
                if (!cells.TryGetBucket(Key((int)x, (int)y), out var bucket)) continue;
                AddCell(cells.GetHead(bucket), stamp, ref destination, ref count);
            }
            return;
        }

        // Extremely zoomed-out cameras scan the compact hash table instead of every logical
        // coordinate in the camera rectangle. Table load is bounded, so this is O(occupied cells).
        for (var bucket = 0; bucket < cells.Capacity; bucket++)
        {
            if (!cells.IsOccupied(bucket)) continue;
            var key = cells.GetKey(bucket);
            var x = (int)(key >> 32);
            var y = (int)key;
            if (x < range.MinX || x > range.MaxX || y < range.MinY || y > range.MaxY) continue;
            AddCell(cells.GetHead(bucket), stamp, ref destination, ref count);
        }
    }

    private void AddCell(int head, int stamp, ref int[] destination, ref int count)
    {
        for (var membership = head; membership >= 0; membership = _memberships[membership].NextCell)
            AddUnique(_memberships[membership].Slot, stamp, ref destination, ref count);
    }

    private void AddUnique(int slot, int stamp, ref int[] destination, ref int count)
    {
        if (_visitStamps[slot] == stamp) return;
        _visitStamps[slot] = stamp;
        EnsureDestination(ref destination, count + 1);
        destination[count++] = slot;
    }

    private void AddToGrid(int slot, in CellRange range, CellTable cells, byte tier)
    {
        _tiers[slot] = tier;
        for (long y = range.MinY; y <= range.MaxY; y++)
        for (long x = range.MinX; x <= range.MaxX; x++)
        {
            var key = Key((int)x, (int)y);
            var bucket = cells.GetOrAddBucket(key);
            var node = AllocateMembership();
            ref var membership = ref _memberships[node];
            membership.Slot = slot;
            membership.CellKey = key;
            membership.NextCell = cells.GetHead(bucket);
            membership.PreviousCell = -1;
            membership.NextSlot = _slotMembershipHead[slot];
            if (membership.NextCell >= 0) _memberships[membership.NextCell].PreviousCell = node;
            cells.SetHead(bucket, node);
            cells.IncrementCount(bucket);
            _slotMembershipHead[slot] = node;
        }
    }

    private void RemoveGridMemberships(int slot, CellTable cells)
    {
        var node = _slotMembershipHead[slot];
        while (node >= 0)
        {
            ref var membership = ref _memberships[node];
            var nextSlot = membership.NextSlot;
            if (cells.TryGetBucket(membership.CellKey, out var bucket))
            {
                if (membership.PreviousCell >= 0) _memberships[membership.PreviousCell].NextCell = membership.NextCell;
                else cells.SetHead(bucket, membership.NextCell);
                if (membership.NextCell >= 0) _memberships[membership.NextCell].PreviousCell = membership.PreviousCell;
                if (cells.DecrementCount(bucket) == 0) cells.Remove(membership.CellKey);
            }
            ReleaseMembership(node);
            node = nextSlot;
        }
    }

    private void AddLarge(int slot)
    {
        _tiers[slot] = 3;
        if (_largeCount == _largeSlots.Length) Array.Resize(ref _largeSlots, checked(_largeSlots.Length * 2));
        _largeIndexBySlot[slot] = _largeCount;
        _largeSlots[_largeCount++] = slot;
    }

    private void RemoveLarge(int slot)
    {
        var index = _largeIndexBySlot[slot];
        if (index < 0) return;
        var last = --_largeCount;
        if (index != last)
        {
            var moved = _largeSlots[last];
            _largeSlots[index] = moved;
            _largeIndexBySlot[moved] = index;
        }
        _largeIndexBySlot[slot] = -1;
    }

    private int AllocateMembership()
    {
        if (_freeMembership >= 0)
        {
            var node = _freeMembership;
            _freeMembership = _memberships[node].NextSlot;
            return node;
        }
        if (_membershipCount == _memberships.Length) Array.Resize(ref _memberships, checked(_memberships.Length * 2));
        return _membershipCount++;
    }

    private void ReleaseMembership(int node)
    {
        _memberships[node] = new Membership { NextSlot = _freeMembership, PreviousCell = -1, NextCell = -1 };
        _freeMembership = node;
    }

    private static CellRange ToCellRange(in RectF2D bounds, float cellSize)
    {
        var minX = (int)MathF.Floor(bounds.Left / cellSize);
        var minY = (int)MathF.Floor(bounds.Top / cellSize);
        var maxX = (int)MathF.Floor(bounds.Right / cellSize);
        var maxY = (int)MathF.Floor(bounds.Bottom / cellSize);
        return new CellRange(minX, minY, maxX, maxY);
    }

    private int NextVisitStamp()
    {
        if (_visitStamp == int.MaxValue)
        {
            Array.Clear(_visitStamps);
            _visitStamp = 1;
        }
        else _visitStamp++;
        return _visitStamp;
    }

    private void EnsureSlotCapacity(int required)
    {
        if (_tiers.Length >= required) return;
        var old = _tiers.Length;
        var capacity = RoundCapacity(required);
        Array.Resize(ref _tiers, capacity);
        Array.Resize(ref _bounds, capacity);
        Array.Resize(ref _slotMembershipHead, capacity);
        Array.Resize(ref _largeIndexBySlot, capacity);
        Array.Resize(ref _visitStamps, capacity);
        Array.Fill(_slotMembershipHead, -1, old, capacity - old);
        Array.Fill(_largeIndexBySlot, -1, old, capacity - old);
    }

    private static void EnsureDestination(ref int[] destination, int required)
    {
        if (destination.Length >= required) return;
        Array.Resize(ref destination, RoundCapacity(required));
    }

    private static int RoundCapacity(int required)
    {
        var capacity = 16;
        while (capacity < required) capacity = checked(capacity * 2);
        return capacity;
    }

    private static int[] CreateMinusOne(int count)
    {
        var result = new int[count];
        Array.Fill(result, -1);
        return result;
    }

    private static long Key(int x, int y) => ((long)x << 32) | (uint)y;

    private struct Membership
    {
        public int Slot;
        public long CellKey;
        public int PreviousCell;
        public int NextCell;
        public int NextSlot;
    }

    private readonly record struct CellRange(int MinX, int MinY, int MaxX, int MaxY)
    {
        public long CellCount
        {
            get
            {
                var width = (long)MaxX - MinX + 1L;
                var height = (long)MaxY - MinY + 1L;
                if (width <= 0L || height <= 0L) return 0L;
                return width > long.MaxValue / height ? long.MaxValue : width * height;
            }
        }
    }

    /// <summary>
    /// Flat open-addressed hash table using backward-shift deletion. No tombstones are retained,
    /// so long-running moving-sprite workloads do not trigger periodic tombstone rebuilds.
    /// </summary>
    private sealed class CellTable
    {
        private long[] _keys;
        private int[] _heads;
        private int[] _counts;
        private byte[] _occupied;
        private int _count;

        public CellTable(int initialCapacity)
        {
            var capacity = RoundHashCapacity(initialCapacity);
            _keys = new long[capacity];
            _heads = new int[capacity];
            _counts = new int[capacity];
            _occupied = new byte[capacity];
            Array.Fill(_heads, -1);
        }

        public int Count => _count;
        public int Capacity => _keys.Length;

        public bool IsOccupied(int bucket) => _occupied[bucket] != 0;
        public long GetKey(int bucket) => _keys[bucket];
        public int GetHead(int bucket) => _heads[bucket];
        public void SetHead(int bucket, int head) => _heads[bucket] = head;
        public void IncrementCount(int bucket) => _counts[bucket]++;
        public int DecrementCount(int bucket) => --_counts[bucket];

        public void Clear()
        {
            if (_count == 0) return;
            Array.Clear(_occupied);
            Array.Fill(_heads, -1);
            Array.Clear(_counts);
            _count = 0;
        }

        public bool TryGetBucket(long key, out int bucket)
        {
            var mask = _keys.Length - 1;
            var index = Hash(key) & mask;
            while (_occupied[index] != 0)
            {
                if (_keys[index] == key)
                {
                    bucket = index;
                    return true;
                }
                index = (index + 1) & mask;
            }
            bucket = -1;
            return false;
        }

        public int GetOrAddBucket(long key)
        {
            if ((_count + 1) * 10 >= _keys.Length * 7) Grow();
            var mask = _keys.Length - 1;
            var index = Hash(key) & mask;
            while (_occupied[index] != 0)
            {
                if (_keys[index] == key) return index;
                index = (index + 1) & mask;
            }
            _occupied[index] = 1;
            _keys[index] = key;
            _heads[index] = -1;
            _counts[index] = 0;
            _count++;
            return index;
        }

        public void Remove(long key)
        {
            if (!TryGetBucket(key, out var hole)) return;
            var mask = _keys.Length - 1;
            var scan = (hole + 1) & mask;
            while (_occupied[scan] != 0)
            {
                var home = Hash(_keys[scan]) & mask;
                if (ProbeDistance(home, hole, mask) < ProbeDistance(home, scan, mask))
                {
                    MoveBucket(scan, hole);
                    hole = scan;
                }
                scan = (scan + 1) & mask;
            }
            ClearBucket(hole);
            _count--;
        }

        private void Grow()
        {
            var oldKeys = _keys;
            var oldHeads = _heads;
            var oldCounts = _counts;
            var oldOccupied = _occupied;
            var next = checked(oldKeys.Length * 2);
            _keys = new long[next];
            _heads = new int[next];
            _counts = new int[next];
            _occupied = new byte[next];
            Array.Fill(_heads, -1);
            _count = 0;

            for (var index = 0; index < oldKeys.Length; index++)
            {
                if (oldOccupied[index] == 0) continue;
                var bucket = InsertRehashed(oldKeys[index]);
                _heads[bucket] = oldHeads[index];
                _counts[bucket] = oldCounts[index];
            }
        }

        private int InsertRehashed(long key)
        {
            var mask = _keys.Length - 1;
            var index = Hash(key) & mask;
            while (_occupied[index] != 0) index = (index + 1) & mask;
            _occupied[index] = 1;
            _keys[index] = key;
            _count++;
            return index;
        }

        private void MoveBucket(int source, int destination)
        {
            _occupied[destination] = 1;
            _keys[destination] = _keys[source];
            _heads[destination] = _heads[source];
            _counts[destination] = _counts[source];
        }

        private void ClearBucket(int bucket)
        {
            _occupied[bucket] = 0;
            _keys[bucket] = 0L;
            _heads[bucket] = -1;
            _counts[bucket] = 0;
        }

        private static int ProbeDistance(int home, int bucket, int mask) => (bucket - home) & mask;

        private static int Hash(long key)
        {
            var value = unchecked((ulong)key);
            value ^= value >> 33;
            value *= 0xff51afd7ed558ccdUL;
            value ^= value >> 33;
            value *= 0xc4ceb9fe1a85ec53UL;
            value ^= value >> 33;
            return unchecked((int)value);
        }

        private static int RoundHashCapacity(int required)
        {
            var capacity = 16;
            while (capacity < required) capacity = checked(capacity * 2);
            return capacity;
        }
    }
}
