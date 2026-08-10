using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Physics.Dynamics;

internal readonly record struct PhysicsProxyHandle2D(int Index, uint Generation)
{
    public bool IsValid => Index >= 0 && Generation != 0;
}

/// <summary>Allocation-stable owner-thread dynamic AABB tree used by the physics broad phase and all spatial queries.</summary>
internal sealed class PhysicsBroadPhaseTree2D
{
    private const int Null = -1;
    private Node[] _nodes = new Node[128];
    // PhysicsWorld2D and this tree are simulation-owner-thread only. Retaining the traversal stack avoids
    // ArrayPool synchronization on every overlap/ray query while preserving allocation-free steady state.
    private int[] _traversalStack = new int[128];
    private int _root = Null;
    private int _freeList;
    private uint _generation = 1;

    public PhysicsBroadPhaseTree2D(float fatMargin)
    {
        if (!float.IsFinite(fatMargin) || fatMargin < 0f) throw new ArgumentOutOfRangeException(nameof(fatMargin));
        FatMargin = fatMargin;
        InitializeFreeList(0);
    }

    public float FatMargin { get; }
    public int Count { get; private set; }
    public long CapacityBytes => (long)_nodes.Length * 64L + (long)_traversalStack.Length * sizeof(int);

    public PhysicsProxyHandle2D Insert(RectF2D tightBounds, int fixtureIndex)
    {
        Validate(tightBounds);
        var leaf = AllocateNode();
        var generation = NextGeneration();
        _nodes[leaf].Bounds = Expand(tightBounds, FatMargin);
        _nodes[leaf].TightBounds = tightBounds;
        _nodes[leaf].FixtureIndex = fixtureIndex;
        _nodes[leaf].Height = 0;
        _nodes[leaf].Generation = generation;
        _nodes[leaf].Leaf = true;
        InsertLeaf(leaf);
        Count++;
        return new PhysicsProxyHandle2D(leaf, generation);
    }

    public bool Remove(PhysicsProxyHandle2D handle)
    {
        if (!TryLeaf(handle, out var leaf)) return false;
        RemoveLeaf(leaf);
        FreeNode(leaf);
        Count--;
        return true;
    }

    /// <summary>Updates tight bounds and only reinserts if the new bounds leave the retained fat proxy.</summary>
    public bool Update(PhysicsProxyHandle2D handle, RectF2D tightBounds, Vector2 displacement)
    {
        Validate(tightBounds);
        if (!float.IsFinite(displacement.X) || !float.IsFinite(displacement.Y)) throw new ArgumentOutOfRangeException(nameof(displacement));
        var leaf = RequireLeaf(handle);
        _nodes[leaf].TightBounds = tightBounds;
        if (Contains(_nodes[leaf].Bounds, tightBounds)) return false;
        RemoveLeaf(leaf);
        var fat = Expand(tightBounds, FatMargin);
        // Predictive extension keeps fast moving bodies in the same proxy for more than one step without hiding real tight bounds.
        var extension = displacement * 2f;
        if (extension.X < 0f) { fat = new RectF2D(fat.X + extension.X, fat.Y, fat.Width - extension.X, fat.Height); }
        else fat = new RectF2D(fat.X, fat.Y, fat.Width + extension.X, fat.Height);
        if (extension.Y < 0f) { fat = new RectF2D(fat.X, fat.Y + extension.Y, fat.Width, fat.Height - extension.Y); }
        else fat = new RectF2D(fat.X, fat.Y, fat.Width, fat.Height + extension.Y);
        _nodes[leaf].Bounds = fat;
        InsertLeaf(leaf);
        return true;
    }

    public int Query(RectF2D bounds, Span<int> destination, int excludeFixture = -1)
    {
        Validate(bounds);
        if (_root == Null) return 0;
        var count = 1;
        var written = 0;
        _traversalStack[0] = _root;
        while (count > 0)
        {
            var index = _traversalStack[--count];
            ref var node = ref _nodes[index];
            if (!Intersects(node.Bounds, bounds)) continue;
            if (node.Leaf)
            {
                if (node.FixtureIndex == excludeFixture || !Intersects(node.TightBounds, bounds)) continue;
                if (written < destination.Length) destination[written] = node.FixtureIndex;
                written++;
                continue;
            }
            EnsureTraversalCapacity(count + 2);
            _traversalStack[count++] = node.Left;
            _traversalStack[count++] = node.Right;
        }
        return written;
    }

    public int RayQuery(Vector2 origin, Vector2 direction, float maximumDistance, Span<int> destination)
    {
        if (!Finite(origin) || !Finite(direction) || direction.LengthSquared() <= 1e-12f) throw new ArgumentOutOfRangeException(nameof(direction));
        if (!float.IsFinite(maximumDistance) || maximumDistance <= 0f) throw new ArgumentOutOfRangeException(nameof(maximumDistance));
        direction = Vector2.Normalize(direction);
        if (_root == Null) return 0;
        var count = 1;
        var written = 0;
        _traversalStack[0] = _root;
        while (count > 0)
        {
            var index = _traversalStack[--count];
            ref var node = ref _nodes[index];
            if (!RayAabb(origin, direction, node.Bounds, maximumDistance)) continue;
            if (node.Leaf)
            {
                if (RayAabb(origin, direction, node.TightBounds, maximumDistance))
                {
                    if (written < destination.Length) destination[written] = node.FixtureIndex;
                    written++;
                }
                continue;
            }
            EnsureTraversalCapacity(count + 2);
            _traversalStack[count++] = node.Left;
            _traversalStack[count++] = node.Right;
        }
        return written;
    }

    public RectF2D GetTightBounds(PhysicsProxyHandle2D handle) => _nodes[RequireLeaf(handle)].TightBounds;

    public void Clear()
    {
        Array.Clear(_nodes);
        _root = Null;
        Count = 0;
        _freeList = 0;
        InitializeFreeList(0);
    }

    private void InsertLeaf(int leaf)
    {
        if (_root == Null)
        {
            _root = leaf;
            _nodes[leaf].Parent = Null;
            return;
        }
        var bounds = _nodes[leaf].Bounds;
        var sibling = _root;
        while (!_nodes[sibling].Leaf)
        {
            ref var node = ref _nodes[sibling];
            var area = Perimeter(node.Bounds);
            var combined = Union(node.Bounds, bounds);
            var combinedArea = Perimeter(combined);
            var inheritance = 2f * (combinedArea - area);
            var leftCost = ChildCost(node.Left, bounds, inheritance);
            var rightCost = ChildCost(node.Right, bounds, inheritance);
            if (2f * combinedArea < leftCost && 2f * combinedArea < rightCost) break;
            sibling = leftCost < rightCost ? node.Left : node.Right;
        }
        var oldParent = _nodes[sibling].Parent;
        var parent = AllocateNode();
        _nodes[parent].Parent = oldParent;
        _nodes[parent].Bounds = Union(bounds, _nodes[sibling].Bounds);
        _nodes[parent].Height = _nodes[sibling].Height + 1;
        _nodes[parent].Left = sibling;
        _nodes[parent].Right = leaf;
        _nodes[parent].Leaf = false;
        _nodes[parent].Generation = NextGeneration();
        _nodes[sibling].Parent = parent;
        _nodes[leaf].Parent = parent;
        if (oldParent == Null) _root = parent;
        else if (_nodes[oldParent].Left == sibling) _nodes[oldParent].Left = parent;
        else _nodes[oldParent].Right = parent;
        FixUpwards(parent);
    }

    private void RemoveLeaf(int leaf)
    {
        if (leaf == _root) { _root = Null; return; }
        var parent = _nodes[leaf].Parent;
        var grand = _nodes[parent].Parent;
        var sibling = _nodes[parent].Left == leaf ? _nodes[parent].Right : _nodes[parent].Left;
        if (grand != Null)
        {
            if (_nodes[grand].Left == parent) _nodes[grand].Left = sibling; else _nodes[grand].Right = sibling;
            _nodes[sibling].Parent = grand;
            FreeNode(parent);
            FixUpwards(grand);
        }
        else
        {
            _root = sibling;
            _nodes[sibling].Parent = Null;
            FreeNode(parent);
        }
        _nodes[leaf].Parent = Null;
    }

    private void FixUpwards(int index)
    {
        while (index != Null)
        {
            index = Balance(index);
            ref var node = ref _nodes[index];
            var left = node.Left; var right = node.Right;
            node.Height = 1 + Math.Max(_nodes[left].Height, _nodes[right].Height);
            node.Bounds = Union(_nodes[left].Bounds, _nodes[right].Bounds);
            index = node.Parent;
        }
    }

    private int Balance(int a)
    {
        ref var nodeA = ref _nodes[a];
        if (nodeA.Leaf || nodeA.Height < 2) return a;
        var b = nodeA.Left; var c = nodeA.Right;
        var balance = _nodes[c].Height - _nodes[b].Height;
        if (balance > 1)
        {
            var f = _nodes[c].Left; var g = _nodes[c].Right;
            _nodes[c].Left = a; _nodes[c].Parent = nodeA.Parent; nodeA.Parent = c;
            if (_nodes[c].Parent != Null)
            {
                if (_nodes[_nodes[c].Parent].Left == a) _nodes[_nodes[c].Parent].Left = c;
                else _nodes[_nodes[c].Parent].Right = c;
            }
            else _root = c;
            if (_nodes[f].Height > _nodes[g].Height)
            {
                _nodes[c].Right = f; nodeA.Right = g; _nodes[g].Parent = a;
                nodeA.Bounds = Union(_nodes[b].Bounds, _nodes[g].Bounds);
                _nodes[c].Bounds = Union(nodeA.Bounds, _nodes[f].Bounds);
                nodeA.Height = 1 + Math.Max(_nodes[b].Height, _nodes[g].Height);
                _nodes[c].Height = 1 + Math.Max(nodeA.Height, _nodes[f].Height);
            }
            else
            {
                _nodes[c].Right = g; nodeA.Right = f; _nodes[f].Parent = a;
                nodeA.Bounds = Union(_nodes[b].Bounds, _nodes[f].Bounds);
                _nodes[c].Bounds = Union(nodeA.Bounds, _nodes[g].Bounds);
                nodeA.Height = 1 + Math.Max(_nodes[b].Height, _nodes[f].Height);
                _nodes[c].Height = 1 + Math.Max(nodeA.Height, _nodes[g].Height);
            }
            return c;
        }
        if (balance < -1)
        {
            var d = _nodes[b].Left; var e = _nodes[b].Right;
            _nodes[b].Left = a; _nodes[b].Parent = nodeA.Parent; nodeA.Parent = b;
            if (_nodes[b].Parent != Null)
            {
                if (_nodes[_nodes[b].Parent].Left == a) _nodes[_nodes[b].Parent].Left = b;
                else _nodes[_nodes[b].Parent].Right = b;
            }
            else _root = b;
            if (_nodes[d].Height > _nodes[e].Height)
            {
                _nodes[b].Right = d; nodeA.Left = e; _nodes[e].Parent = a;
                nodeA.Bounds = Union(_nodes[c].Bounds, _nodes[e].Bounds);
                _nodes[b].Bounds = Union(nodeA.Bounds, _nodes[d].Bounds);
                nodeA.Height = 1 + Math.Max(_nodes[c].Height, _nodes[e].Height);
                _nodes[b].Height = 1 + Math.Max(nodeA.Height, _nodes[d].Height);
            }
            else
            {
                _nodes[b].Right = e; nodeA.Left = d; _nodes[d].Parent = a;
                nodeA.Bounds = Union(_nodes[c].Bounds, _nodes[d].Bounds);
                _nodes[b].Bounds = Union(nodeA.Bounds, _nodes[e].Bounds);
                nodeA.Height = 1 + Math.Max(_nodes[c].Height, _nodes[d].Height);
                _nodes[b].Height = 1 + Math.Max(nodeA.Height, _nodes[e].Height);
            }
            return b;
        }
        return a;
    }

    private float ChildCost(int child, RectF2D leafBounds, float inheritance)
    {
        var combined = Union(_nodes[child].Bounds, leafBounds);
        return _nodes[child].Leaf
            ? Perimeter(combined) + inheritance
            : Perimeter(combined) - Perimeter(_nodes[child].Bounds) + inheritance;
    }

    private int AllocateNode()
    {
        if (_freeList == Null) Grow();
        var index = _freeList;
        _freeList = _nodes[index].NextFree;
        _nodes[index] = new Node { Parent = Null, Left = Null, Right = Null, NextFree = Null };
        return index;
    }

    private void FreeNode(int index)
    {
        _nodes[index] = new Node { NextFree = _freeList, Height = -1 };
        _freeList = index;
    }

    private void Grow()
    {
        var oldLength = _nodes.Length;
        Array.Resize(ref _nodes, checked(oldLength * 2));
        InitializeFreeList(oldLength);
    }

    private void InitializeFreeList(int start)
    {
        for (var i = start; i < _nodes.Length - 1; i++) { _nodes[i].NextFree = i + 1; _nodes[i].Height = -1; }
        _nodes[^1].NextFree = Null;
        _nodes[^1].Height = -1;
        _freeList = start;
    }

    private uint NextGeneration()
    {
        var value = _generation++;
        if (value == 0) value = _generation++;
        return value;
    }

    private int RequireLeaf(PhysicsProxyHandle2D handle) => TryLeaf(handle, out var index) ? index : throw new InvalidOperationException("Stale physics broad-phase proxy.");
    private bool TryLeaf(PhysicsProxyHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.IsValid && (uint)index < (uint)_nodes.Length && _nodes[index].Leaf && _nodes[index].Generation == handle.Generation;
    }

    private void EnsureTraversalCapacity(int required)
    {
        if (required <= _traversalStack.Length) return;
        var capacity = _traversalStack.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _traversalStack, capacity);
    }

    private static RectF2D Expand(RectF2D a, float margin) => new(a.X - margin, a.Y - margin, a.Width + 2f * margin, a.Height + 2f * margin);
    private static RectF2D Union(RectF2D a, RectF2D b)
    {
        var x = MathF.Min(a.Left, b.Left); var y = MathF.Min(a.Top, b.Top);
        var r = MathF.Max(a.Right, b.Right); var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new RectF2D(x, y, r - x, bottom - y);
    }
    private static bool Contains(RectF2D outer, RectF2D inner) => inner.Left >= outer.Left && inner.Top >= outer.Top && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;
    private static bool Intersects(RectF2D a, RectF2D b) => a.Left <= b.Right && a.Right >= b.Left && a.Top <= b.Bottom && a.Bottom >= b.Top;
    private static float Perimeter(RectF2D a) => 2f * (a.Width + a.Height);
    private static bool RayAabb(Vector2 origin, Vector2 direction, RectF2D bounds, float maximumDistance)
    {
        var min = 0f; var max = maximumDistance;
        return Axis(origin.X, direction.X, bounds.Left, bounds.Right, ref min, ref max) && Axis(origin.Y, direction.Y, bounds.Top, bounds.Bottom, ref min, ref max);
    }
    private static bool Axis(float origin, float direction, float minValue, float maxValue, ref float min, ref float max)
    {
        if (MathF.Abs(direction) <= 1e-8f) return origin >= minValue && origin <= maxValue;
        var inverse = 1f / direction;
        var a = (minValue - origin) * inverse; var b = (maxValue - origin) * inverse;
        if (a > b) (a, b) = (b, a);
        min = MathF.Max(min, a); max = MathF.Min(max, b);
        return min <= max;
    }
    private static void Validate(RectF2D bounds)
    {
        if (!float.IsFinite(bounds.X) || !float.IsFinite(bounds.Y) || !float.IsFinite(bounds.Width) || !float.IsFinite(bounds.Height) || bounds.Width < 0f || bounds.Height < 0f)
            throw new ArgumentOutOfRangeException(nameof(bounds));
    }
    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);

    private struct Node
    {
        public RectF2D Bounds;
        public RectF2D TightBounds;
        public int FixtureIndex;
        public int Parent;
        public int Left;
        public int Right;
        public int Height;
        public int NextFree;
        public uint Generation;
        public bool Leaf;
    }
}
