using System.Buffers;
using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Spatial;

public readonly record struct SpatialProxyHandle2D(int Index, uint Generation)
{
    public bool IsValid => Index >= 0 && Generation != 0;
    public static SpatialProxyHandle2D Invalid => default;
}

public readonly record struct SpatialProxyHit2D<T>(SpatialProxyHandle2D Handle, T Value, RectF2D Bounds, float Distance);

/// <summary>
/// Owner-thread dynamic AABB tree for sprites, editor handles, physics-adjacent queries and arbitrary world objects.
/// Updates use fat bounds to avoid reinsertion under small movements; queries rent only a traversal stack when the
/// tree exceeds the inline stack size. It contains no render fallback and is independent from GPU residency.
/// </summary>
public sealed class DynamicAabbTree2D<T>
{
    private const int Null = -1;
    private const int InlineTraversalCapacity = 128;
    private Node[] _nodes = new Node[64];
    private int _root = Null;
    private int _freeList;
    private int _nodeCount;
    private uint _generation = 1;

    public DynamicAabbTree2D(float fatMargin = 2f)
    {
        if (!float.IsFinite(fatMargin) || fatMargin < 0f) throw new ArgumentOutOfRangeException(nameof(fatMargin));
        FatMargin = fatMargin;
        InitializeFreeList(0);
    }

    public float FatMargin { get; }
    public int Count { get; private set; }
    public long CapacityBytes => (long)_nodes.Length * (64L + IntPtr.Size);

    public SpatialProxyHandle2D Insert(RectF2D bounds, T value)
    {
        ValidateBounds(bounds);
        var leaf = AllocateNode(); var generation = NextGeneration();
        _nodes[leaf].Bounds = Expand(bounds, FatMargin); _nodes[leaf].TightBounds = bounds; _nodes[leaf].Value = value;
        _nodes[leaf].Height = 0; _nodes[leaf].Generation = generation; _nodes[leaf].Leaf = true;
        InsertLeaf(leaf); Count++;
        return new SpatialProxyHandle2D(leaf, generation);
    }

    public bool Remove(SpatialProxyHandle2D handle)
    {
        if (!TryGetLeaf(handle, out var leaf)) return false;
        RemoveLeaf(leaf); FreeNode(leaf); Count--; return true;
    }

    /// <summary>Updates tight bounds. Reinsertion occurs only when the object leaves its fat AABB.</summary>
    public bool Update(SpatialProxyHandle2D handle, RectF2D bounds)
    {
        ValidateBounds(bounds); var leaf = RequireLeaf(handle); _nodes[leaf].TightBounds = bounds;
        if (Contains(_nodes[leaf].Bounds, bounds)) return false;
        RemoveLeaf(leaf); _nodes[leaf].Bounds = Expand(bounds, FatMargin); InsertLeaf(leaf); return true;
    }

    public void SetValue(SpatialProxyHandle2D handle, T value) => _nodes[RequireLeaf(handle)].Value = value;
    public bool TryGet(SpatialProxyHandle2D handle, out T value, out RectF2D bounds)
    {
        if (!TryGetLeaf(handle, out var leaf)) { value = default!; bounds = default; return false; }
        value = _nodes[leaf].Value!; bounds = _nodes[leaf].TightBounds; return true;
    }

    public int QueryPoint(Vector2 point, Span<SpatialProxyHit2D<T>> destination)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y)) throw new ArgumentOutOfRangeException(nameof(point));
        return QueryCore(new RectF2D(point.X, point.Y, 0f, 0f), point, pointQuery: true, destination);
    }

    public int QueryArea(RectF2D bounds, Span<SpatialProxyHit2D<T>> destination)
    {
        ValidateBounds(bounds); return QueryCore(bounds, default, pointQuery: false, destination);
    }

    public bool Raycast(Vector2 origin, Vector2 direction, float maximumDistance, out SpatialProxyHit2D<T> hit)
    {
        if (!float.IsFinite(origin.X) || !float.IsFinite(origin.Y)) throw new ArgumentOutOfRangeException(nameof(origin));
        if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || direction == Vector2.Zero) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!float.IsFinite(maximumDistance) || maximumDistance < 0f) throw new ArgumentOutOfRangeException(nameof(maximumDistance));
        direction = Vector2.Normalize(direction); hit = default; if (_root == Null) return false;
        var stack = ArrayPool<int>.Shared.Rent(Math.Max(InlineTraversalCapacity, Math.Min(_nodes.Length, 4096))); var count = 1; stack[0] = _root; var best = maximumDistance;
        try
        {
            while (count > 0)
            {
                var index = stack[--count]; ref var node = ref _nodes[index];
                if (!RayAabb(origin, direction, node.Bounds, best, out _)) continue;
                if (node.Leaf)
                {
                    if (!RayAabb(origin, direction, node.TightBounds, best, out var distance)) continue;
                    best = distance; hit = new SpatialProxyHit2D<T>(new SpatialProxyHandle2D(index, node.Generation), node.Value!, node.TightBounds, distance); continue;
                }
                EnsureStack(ref stack, count + 2); stack[count++] = node.Left; stack[count++] = node.Right;
            }
            return hit.Handle.IsValid;
        }
        finally { ArrayPool<int>.Shared.Return(stack); }
    }

    public void Clear()
    {
        Array.Clear(_nodes, 0, _nodes.Length); _root = Null; _nodeCount = 0; Count = 0; _freeList = 0; InitializeFreeList(0);
    }

    private int QueryCore(RectF2D bounds, Vector2 point, bool pointQuery, Span<SpatialProxyHit2D<T>> destination)
    {
        if (_root == Null) return 0;
        var written = 0; var stack = ArrayPool<int>.Shared.Rent(Math.Max(InlineTraversalCapacity, Math.Min(_nodes.Length, 4096))); var count = 1; stack[0] = _root;
        try
        {
            while (count > 0)
            {
                var index = stack[--count]; ref var node = ref _nodes[index];
                if (pointQuery ? !ContainsPoint(node.Bounds, point) : !Intersects(node.Bounds, bounds)) continue;
                if (node.Leaf)
                {
                    if (pointQuery ? !ContainsPoint(node.TightBounds, point) : !Intersects(node.TightBounds, bounds)) continue;
                    if (written < destination.Length) destination[written] = new SpatialProxyHit2D<T>(new SpatialProxyHandle2D(index, node.Generation), node.Value!, node.TightBounds, 0f);
                    written++; continue;
                }
                EnsureStack(ref stack, count + 2); stack[count++] = node.Left; stack[count++] = node.Right;
            }
            return written;
        }
        finally { ArrayPool<int>.Shared.Return(stack); }
    }

    private void InsertLeaf(int leaf)
    {
        if (_root == Null) { _root = leaf; _nodes[leaf].Parent = Null; return; }
        var leafBounds = _nodes[leaf].Bounds; var sibling = _root;
        while (!_nodes[sibling].Leaf)
        {
            ref var node = ref _nodes[sibling]; var area = Perimeter(node.Bounds); var combined = Union(node.Bounds, leafBounds); var combinedArea = Perimeter(combined);
            var inheritance = 2f * (combinedArea - area); var left = node.Left; var right = node.Right;
            var leftCost = CostForChild(left, leafBounds, inheritance); var rightCost = CostForChild(right, leafBounds, inheritance);
            if (2f * combinedArea < leftCost && 2f * combinedArea < rightCost) break;
            sibling = leftCost < rightCost ? left : right;
        }
        var oldParent = _nodes[sibling].Parent; var parent = AllocateNode();
        _nodes[parent].Parent = oldParent; _nodes[parent].Bounds = Union(leafBounds, _nodes[sibling].Bounds); _nodes[parent].Height = _nodes[sibling].Height + 1;
        _nodes[parent].Left = sibling; _nodes[parent].Right = leaf; _nodes[parent].Leaf = false; _nodes[parent].Generation = NextGeneration();
        _nodes[sibling].Parent = parent; _nodes[leaf].Parent = parent;
        if (oldParent == Null) _root = parent;
        else if (_nodes[oldParent].Left == sibling) _nodes[oldParent].Left = parent; else _nodes[oldParent].Right = parent;
        FixUpwards(parent);
    }

    private void RemoveLeaf(int leaf)
    {
        if (leaf == _root) { _root = Null; return; }
        var parent = _nodes[leaf].Parent; var grandParent = _nodes[parent].Parent; var sibling = _nodes[parent].Left == leaf ? _nodes[parent].Right : _nodes[parent].Left;
        if (grandParent != Null)
        {
            if (_nodes[grandParent].Left == parent) _nodes[grandParent].Left = sibling; else _nodes[grandParent].Right = sibling;
            _nodes[sibling].Parent = grandParent; FreeNode(parent); FixUpwards(grandParent);
        }
        else { _root = sibling; _nodes[sibling].Parent = Null; FreeNode(parent); }
        _nodes[leaf].Parent = Null;
    }

    private void FixUpwards(int index)
    {
        while (index != Null)
        {
            index = Balance(index); ref var node = ref _nodes[index]; var left = node.Left; var right = node.Right;
            node.Height = 1 + Math.Max(_nodes[left].Height, _nodes[right].Height); node.Bounds = Union(_nodes[left].Bounds, _nodes[right].Bounds); index = node.Parent;
        }
    }

    private int Balance(int a)
    {
        ref var nodeA = ref _nodes[a]; if (nodeA.Leaf || nodeA.Height < 2) return a;
        var b = nodeA.Left; var c = nodeA.Right; var balance = _nodes[c].Height - _nodes[b].Height;
        if (balance > 1)
        {
            var f = _nodes[c].Left; var g = _nodes[c].Right; _nodes[c].Left = a; _nodes[c].Parent = nodeA.Parent; nodeA.Parent = c;
            if (_nodes[c].Parent != Null) { if (_nodes[_nodes[c].Parent].Left == a) _nodes[_nodes[c].Parent].Left = c; else _nodes[_nodes[c].Parent].Right = c; } else _root = c;
            if (_nodes[f].Height > _nodes[g].Height) { _nodes[c].Right = f; nodeA.Right = g; _nodes[g].Parent = a; nodeA.Bounds = Union(_nodes[b].Bounds, _nodes[g].Bounds); _nodes[c].Bounds = Union(nodeA.Bounds, _nodes[f].Bounds); nodeA.Height = 1 + Math.Max(_nodes[b].Height, _nodes[g].Height); _nodes[c].Height = 1 + Math.Max(nodeA.Height, _nodes[f].Height); }
            else { _nodes[c].Right = g; nodeA.Right = f; _nodes[f].Parent = a; nodeA.Bounds = Union(_nodes[b].Bounds, _nodes[f].Bounds); _nodes[c].Bounds = Union(nodeA.Bounds, _nodes[g].Bounds); nodeA.Height = 1 + Math.Max(_nodes[b].Height, _nodes[f].Height); _nodes[c].Height = 1 + Math.Max(nodeA.Height, _nodes[g].Height); }
            return c;
        }
        if (balance < -1)
        {
            var d = _nodes[b].Left; var e = _nodes[b].Right; _nodes[b].Left = a; _nodes[b].Parent = nodeA.Parent; nodeA.Parent = b;
            if (_nodes[b].Parent != Null) { if (_nodes[_nodes[b].Parent].Left == a) _nodes[_nodes[b].Parent].Left = b; else _nodes[_nodes[b].Parent].Right = b; } else _root = b;
            if (_nodes[d].Height > _nodes[e].Height) { _nodes[b].Right = d; nodeA.Left = e; _nodes[e].Parent = a; nodeA.Bounds = Union(_nodes[c].Bounds, _nodes[e].Bounds); _nodes[b].Bounds = Union(nodeA.Bounds, _nodes[d].Bounds); nodeA.Height = 1 + Math.Max(_nodes[c].Height, _nodes[e].Height); _nodes[b].Height = 1 + Math.Max(nodeA.Height, _nodes[d].Height); }
            else { _nodes[b].Right = e; nodeA.Left = d; _nodes[d].Parent = a; nodeA.Bounds = Union(_nodes[c].Bounds, _nodes[d].Bounds); _nodes[b].Bounds = Union(nodeA.Bounds, _nodes[e].Bounds); nodeA.Height = 1 + Math.Max(_nodes[c].Height, _nodes[d].Height); _nodes[b].Height = 1 + Math.Max(nodeA.Height, _nodes[e].Height); }
            return b;
        }
        return a;
    }

    private float CostForChild(int child, RectF2D leafBounds, float inheritance)
    {
        var combined = Union(_nodes[child].Bounds, leafBounds); return _nodes[child].Leaf ? Perimeter(combined) + inheritance : Perimeter(combined) - Perimeter(_nodes[child].Bounds) + inheritance;
    }
    private int AllocateNode()
    {
        if (_freeList == Null) Grow(); var index = _freeList; _freeList = _nodes[index].NextFree; _nodes[index] = new Node { Parent = Null, Left = Null, Right = Null, Height = 0, NextFree = Null }; _nodeCount++; return index;
    }
    private void FreeNode(int index) { _nodes[index] = new Node { NextFree = _freeList, Height = -1 }; _freeList = index; _nodeCount--; }
    private void Grow() { var old = _nodes.Length; Array.Resize(ref _nodes, checked(old * 2)); InitializeFreeList(old); }
    private void InitializeFreeList(int start) { for (var i = start; i < _nodes.Length - 1; i++) { _nodes[i].NextFree = i + 1; _nodes[i].Height = -1; } _nodes[^1].NextFree = Null; _nodes[^1].Height = -1; _freeList = start; }
    private uint NextGeneration() { var value = _generation++; if (value == 0) value = _generation++; return value; }
    private int RequireLeaf(SpatialProxyHandle2D handle) => TryGetLeaf(handle, out var index) ? index : throw new InvalidOperationException("Stale spatial proxy handle.");
    private bool TryGetLeaf(SpatialProxyHandle2D handle, out int index) { index = handle.Index; return handle.IsValid && (uint)index < (uint)_nodes.Length && _nodes[index].Leaf && _nodes[index].Generation == handle.Generation; }
    private static RectF2D Expand(RectF2D a, float margin) => new(a.X - margin, a.Y - margin, a.Width + 2f * margin, a.Height + 2f * margin);
    private static RectF2D Union(RectF2D a, RectF2D b) { var x = MathF.Min(a.Left, b.Left); var y = MathF.Min(a.Top, b.Top); var r = MathF.Max(a.Right, b.Right); var bottom = MathF.Max(a.Bottom, b.Bottom); return new RectF2D(x, y, r - x, bottom - y); }
    private static bool Contains(RectF2D outer, RectF2D inner) => inner.Left >= outer.Left && inner.Top >= outer.Top && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;
    private static bool ContainsPoint(RectF2D a, Vector2 p) => p.X >= a.Left && p.X <= a.Right && p.Y >= a.Top && p.Y <= a.Bottom;
    private static bool Intersects(RectF2D a, RectF2D b) => a.Left <= b.Right && a.Right >= b.Left && a.Top <= b.Bottom && a.Bottom >= b.Top;
    private static float Perimeter(RectF2D a) => 2f * (a.Width + a.Height);
    private static void ValidateBounds(RectF2D bounds) { if (!float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y) || !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width < 0f || bounds.Height < 0f) throw new ArgumentOutOfRangeException(nameof(bounds)); }
    private static bool RayAabb(Vector2 origin, Vector2 direction, RectF2D bounds, float maxDistance, out float distance)
    {
        var tMin = 0f; var tMax = maxDistance;
        if (!Axis(origin.X, direction.X, bounds.Left, bounds.Right, ref tMin, ref tMax) || !Axis(origin.Y, direction.Y, bounds.Top, bounds.Bottom, ref tMin, ref tMax)) { distance = 0f; return false; }
        distance = tMin; return tMin <= maxDistance;
    }
    private static bool Axis(float origin, float direction, float min, float max, ref float tMin, ref float tMax)
    {
        if (MathF.Abs(direction) <= 1e-8f) return origin >= min && origin <= max;
        var inv = 1f / direction; var a = (min - origin) * inv; var b = (max - origin) * inv; if (a > b) (a, b) = (b, a); tMin = MathF.Max(tMin, a); tMax = MathF.Min(tMax, b); return tMin <= tMax;
    }
    private static void EnsureStack(ref int[] stack, int required) { if (required <= stack.Length) return; var grown = ArrayPool<int>.Shared.Rent(checked(stack.Length * 2)); Array.Copy(stack, grown, stack.Length); ArrayPool<int>.Shared.Return(stack); stack = grown; }

    private struct Node
    {
        public RectF2D Bounds, TightBounds; public T? Value; public int Parent, Left, Right, Height, NextFree; public uint Generation; public bool Leaf;
    }
}
