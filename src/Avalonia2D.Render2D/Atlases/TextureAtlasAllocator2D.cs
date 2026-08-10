namespace Avalonia2D.Render2D.Atlases;

internal sealed class TextureAtlasPageAllocator2D
{
    private readonly int _width;
    private readonly int _height;
    private readonly List<AtlasRect2D> _free = new(32);
    private int _usedArea;

    public TextureAtlasPageAllocator2D(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        _width = width;
        _height = height;
        _free.Add(new AtlasRect2D(0, 0, width, height));
    }

    public int UsedArea => _usedArea;
    public int FreeArea => checked(_width * _height - _usedArea);
    public int LargestFreeRectArea
    {
        get
        {
            var largest = 0;
            foreach (var rect in _free) largest = Math.Max(largest, rect.Area);
            return largest;
        }
    }

    public float Fragmentation
        => FreeArea <= 0 ? 0f : 1f - Math.Clamp((float)LargestFreeRectArea / FreeArea, 0f, 1f);

    public bool CanAllocate(int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        for (var index = 0; index < _free.Count; index++)
        {
            var rect = _free[index];
            if (width <= rect.Width && height <= rect.Height) return true;
        }
        return false;
    }

    public bool TryAllocate(int width, int height, out AtlasRect2D allocation)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        var bestIndex = -1;
        var bestAreaWaste = int.MaxValue;
        var bestShortSide = int.MaxValue;
        var bestLongSide = int.MaxValue;
        for (var index = 0; index < _free.Count; index++)
        {
            var rect = _free[index];
            if (width > rect.Width || height > rect.Height) continue;
            var areaWaste = rect.Area - checked(width * height);
            var remainingWidth = rect.Width - width;
            var remainingHeight = rect.Height - height;
            var shortSide = Math.Min(remainingWidth, remainingHeight);
            var longSide = Math.Max(remainingWidth, remainingHeight);
            if (areaWaste > bestAreaWaste ||
                (areaWaste == bestAreaWaste && shortSide > bestShortSide) ||
                (areaWaste == bestAreaWaste && shortSide == bestShortSide && longSide >= bestLongSide))
                continue;
            bestIndex = index;
            bestAreaWaste = areaWaste;
            bestShortSide = shortSide;
            bestLongSide = longSide;
        }
        if (bestIndex < 0)
        {
            allocation = default;
            return false;
        }

        var selected = _free[bestIndex];
        _free.RemoveAt(bestIndex);
        allocation = new AtlasRect2D(selected.X, selected.Y, width, height);
        Split(selected, allocation);
        PruneContained();
        _usedArea = checked(_usedArea + allocation.Area);
        return true;
    }

    public void Free(in AtlasRect2D allocation)
    {
        if (allocation.IsEmpty || allocation.X < 0 || allocation.Y < 0 || allocation.Right > _width || allocation.Bottom > _height)
            throw new ArgumentOutOfRangeException(nameof(allocation));
        _usedArea = checked(_usedArea - allocation.Area);
        if (_usedArea < 0) throw new InvalidOperationException("Atlas allocator accounting underflow.");
        _free.Add(allocation);
        MergeAdjacent();
        PruneContained();
    }

    public AtlasRect2D[] CaptureFreeRectangles() => _free.ToArray();

    private void Split(in AtlasRect2D free, in AtlasRect2D used)
    {
        var remainingWidth = free.Width - used.Width;
        var remainingHeight = free.Height - used.Height;
        if (remainingWidth == 0 && remainingHeight == 0) return;

        if (remainingWidth > remainingHeight)
        {
            AddFree(new AtlasRect2D(used.Right, free.Y, remainingWidth, free.Height));
            AddFree(new AtlasRect2D(free.X, used.Bottom, used.Width, remainingHeight));
        }
        else
        {
            AddFree(new AtlasRect2D(used.Right, free.Y, remainingWidth, used.Height));
            AddFree(new AtlasRect2D(free.X, used.Bottom, free.Width, remainingHeight));
        }
    }

    private void AddFree(in AtlasRect2D rect)
    {
        if (!rect.IsEmpty) _free.Add(rect);
    }

    private void MergeAdjacent()
    {
        var merged = true;
        while (merged)
        {
            merged = false;
            for (var first = 0; first < _free.Count && !merged; first++)
            for (var second = first + 1; second < _free.Count; second++)
            {
                var a = _free[first];
                var b = _free[second];
                AtlasRect2D combined;
                if (a.Y == b.Y && a.Height == b.Height && (a.Right == b.X || b.Right == a.X))
                {
                    combined = new AtlasRect2D(Math.Min(a.X, b.X), a.Y, checked(a.Width + b.Width), a.Height);
                }
                else if (a.X == b.X && a.Width == b.Width && (a.Bottom == b.Y || b.Bottom == a.Y))
                {
                    combined = new AtlasRect2D(a.X, Math.Min(a.Y, b.Y), a.Width, checked(a.Height + b.Height));
                }
                else continue;
                _free[first] = combined;
                _free.RemoveAt(second);
                merged = true;
                break;
            }
        }
    }

    private void PruneContained()
    {
        for (var outer = 0; outer < _free.Count; outer++)
        {
            for (var inner = _free.Count - 1; inner >= 0; inner--)
            {
                if (outer == inner) continue;
                if (!_free[outer].Contains(_free[inner])) continue;
                _free.RemoveAt(inner);
                if (inner < outer) outer--;
            }
        }
    }
}
