using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using Avalonia2D.Render2D.Spatial;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Picking;

public enum RenderPickKind2D : byte { Custom = 0, Sprite = 1, Tile = 2, Shape = 3, Text = 4, Vector = 5 }

public readonly record struct RenderPickItem2D<T>(T Value, RenderPickKind2D Kind, int Layer, int OrderInLayer, ulong StableSequence);
public readonly record struct RenderPickHit2D<T>(SpatialProxyHandle2D Proxy, RenderPickItem2D<T> Item, RectF2D Bounds, Vector2 WorldPoint);

/// <summary>
/// Common retained broadphase for editor/runtime picking across render families. Bounds updates are O(log N),
/// point queries are O(log N + K), and topmost resolution uses the same layer/order/sequence semantics as rendering.
/// Precise alpha/path tests can be performed by the caller on the small broadphase result set.
/// </summary>
public sealed class RenderPickingIndex2D<T>
{
    private readonly DynamicAabbTree2D<RenderPickItem2D<T>> _tree;
    private ulong _sequence = 1;

    public RenderPickingIndex2D(float fatMargin = 1f) => _tree = new DynamicAabbTree2D<RenderPickItem2D<T>>(fatMargin);
    public int Count => _tree.Count;
    public long EstimatedCapacityBytes => _tree.CapacityBytes;

    public SpatialProxyHandle2D Insert(RectF2D bounds, T value, RenderPickKind2D kind, int layer, int orderInLayer)
        => _tree.Insert(bounds, new RenderPickItem2D<T>(value, kind, layer, orderInLayer, _sequence++));
    public bool Remove(SpatialProxyHandle2D handle) => _tree.Remove(handle);
    public bool UpdateBounds(SpatialProxyHandle2D handle, RectF2D bounds) => _tree.Update(handle, bounds);

    public void UpdateOrder(SpatialProxyHandle2D handle, int layer, int orderInLayer)
    {
        if (!_tree.TryGet(handle, out var item, out _)) throw new InvalidOperationException("Stale render-picking proxy handle.");
        _tree.SetValue(handle, item with { Layer = layer, OrderInLayer = orderInLayer });
    }

    public int QueryPoint(Vector2 worldPoint, Span<RenderPickHit2D<T>> destination)
    {
        if (Count == 0) return 0;
        var rented = ArrayPool<SpatialProxyHit2D<RenderPickItem2D<T>>>.Shared.Rent(Math.Max(1, Count));
        try
        {
            var matches = _tree.QueryPoint(worldPoint, rented.AsSpan(0, Count));
            var written = Math.Min(matches, destination.Length);
            for (var i = 0; i < written; i++) destination[i] = new RenderPickHit2D<T>(rented[i].Handle, rented[i].Value, rented[i].Bounds, worldPoint);
            return matches;
        }
        finally { ArrayPool<SpatialProxyHit2D<RenderPickItem2D<T>>>.Shared.Return(rented, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<SpatialProxyHit2D<RenderPickItem2D<T>>>()); }
    }

    public bool TryPickTop(Vector2 worldPoint, out RenderPickHit2D<T> hit)
    {
        hit = default; if (Count == 0) return false;
        var rented = ArrayPool<SpatialProxyHit2D<RenderPickItem2D<T>>>.Shared.Rent(Math.Max(1, Count));
        try
        {
            var count = Math.Min(_tree.QueryPoint(worldPoint, rented.AsSpan(0, Count)), Count); if (count == 0) return false;
            var best = 0;
            for (var i = 1; i < count; i++) if (Compare(rented[i].Value, rented[best].Value) > 0) best = i;
            var value = rented[best]; hit = new RenderPickHit2D<T>(value.Handle, value.Value, value.Bounds, worldPoint); return true;
        }
        finally { ArrayPool<SpatialProxyHit2D<RenderPickItem2D<T>>>.Shared.Return(rented, clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<SpatialProxyHit2D<RenderPickItem2D<T>>>()); }
    }

    private static int Compare(RenderPickItem2D<T> left, RenderPickItem2D<T> right)
    {
        var layer = left.Layer.CompareTo(right.Layer); if (layer != 0) return layer;
        var order = left.OrderInLayer.CompareTo(right.OrderInLayer); if (order != 0) return order;
        return left.StableSequence.CompareTo(right.StableSequence);
    }
}
