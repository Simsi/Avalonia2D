using Avalonia2D.Render2D.Rendering;

namespace Avalonia2D.Render2D.Shapes;

/// <summary>Retained vector store with O(K) value publication and deterministic ordering revisions.</summary>
public sealed class VectorScene2D
{
    private static int s_nextId;
    private readonly object _gate = new();
    private Entry[] _entries = new Entry[32];
    private int[] _publishedOrder = Array.Empty<int>();
    private readonly RetainedSceneChangeJournal2D<VectorMeshHandle2D> _changes = new();
    private RetainedSceneChangeKind2D[] _pendingKinds = new RetainedSceneChangeKind2D[32];
    private uint[] _pendingGenerations = new uint[32];
    private int[] _pendingSlots = new int[32];
    private int _pendingCount;
    private uint _generation = 1;
    private ulong _sequence = 1;
    private int _count;
    private long _mutationVersion;
    private long _publicationVersion;
    private long _publishedMutationVersion;
    private long _orderingMutationVersion;
    private long _publishedOrderingVersion;

    public VectorScene2D() { SceneId = unchecked((uint)Interlocked.Increment(ref s_nextId)); if (SceneId == 0) SceneId = unchecked((uint)Interlocked.Increment(ref s_nextId)); }
    public event EventHandler? Published;
    public uint SceneId { get; }
    public int Count { get { lock (_gate) return _count; } }
    public long MutationVersion => Interlocked.Read(ref _mutationVersion);
    public long PublicationVersion => Interlocked.Read(ref _publicationVersion);
    public long OrderingPublicationVersion => Interlocked.Read(ref _publishedOrderingVersion);

    public VectorMeshHandle2D Create(VectorMeshDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor); descriptor.Validate();
        lock (_gate)
        {
            var index = FindFreeSlot(); var generation = _generation++; if (generation == 0) generation = _generation++;
            ref var entry = ref _entries[index]; entry.Active = true; entry.Generation = generation; entry.Sequence = _sequence++; entry.Descriptor = descriptor;
            _count++; _mutationVersion++; _orderingMutationVersion++; MarkPending(index, generation, RetainedSceneChangeKind2D.Created);
            return new VectorMeshHandle2D(SceneId, index, generation);
        }
    }

    public void Update(VectorMeshHandle2D handle, VectorMeshDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor); descriptor.Validate();
        lock (_gate)
        {
            ref var entry = ref Require(handle);
            if (entry.Descriptor!.Layer != descriptor.Layer || entry.Descriptor.OrderInLayer != descriptor.OrderInLayer || entry.Descriptor.Visible != descriptor.Visible)
                _orderingMutationVersion++;
            entry.Descriptor = descriptor; _mutationVersion++; MarkPending(handle.Index, handle.Generation, RetainedSceneChangeKind2D.Updated);
        }
    }

    public bool Destroy(VectorMeshHandle2D handle)
    {
        lock (_gate)
        {
            if (!TryResolve(handle, out var index)) return false;
            _entries[index].Active = false; _count--; _mutationVersion++; _orderingMutationVersion++;
            MarkPending(index, handle.Generation, RetainedSceneChangeKind2D.Destroyed); return true;
        }
    }

    public VectorMeshDescriptor2D Get(VectorMeshHandle2D handle) { lock (_gate) return Require(handle).Descriptor!; }
    public bool IsAlive(VectorMeshHandle2D handle) { lock (_gate) return TryResolve(handle, out _); }

    public bool PublishChanges()
    {
        lock (_gate)
        {
            if (_publishedMutationVersion == _mutationVersion) return false;
            var publication = checked(_publicationVersion + 1);
            for (var pendingIndex = 0; pendingIndex < _pendingCount; pendingIndex++)
            {
                var slot = _pendingSlots[pendingIndex]; ref var entry = ref _entries[slot]; var generation = _pendingGenerations[slot];
                if (entry.Active && entry.Generation == generation)
                { entry.PublishedActive = true; entry.PublishedGeneration = entry.Generation; entry.PublishedSequence = entry.Sequence; entry.PublishedDescriptor = entry.Descriptor; }
                else { entry.PublishedActive = false; entry.PublishedDescriptor = null; }
                _changes.Append(new RetainedSceneChange2D<VectorMeshHandle2D>(publication, new VectorMeshHandle2D(SceneId, slot, generation), _pendingKinds[slot]));
                _pendingKinds[slot] = RetainedSceneChangeKind2D.None; _pendingGenerations[slot] = 0;
                if (!entry.Active && !entry.PublishedActive) entry.Descriptor = null;
            }
            _pendingCount = 0;
            if (_publishedOrderingVersion != _orderingMutationVersion) RebuildPublishedOrder();
            Interlocked.Exchange(ref _publishedMutationVersion, _mutationVersion);
            Interlocked.Exchange(ref _publicationVersion, publication); Interlocked.Exchange(ref _publishedOrderingVersion, _orderingMutationVersion);
        }
        Published?.Invoke(this, EventArgs.Empty); return true;
    }

    public VectorSceneSnapshot2D CaptureSnapshot()
    {
        lock (_gate)
        {
            var order = _publishedOrder; var meshes = new VectorMeshSnapshot2D[order.Length];
            for (var index = 0; index < order.Length; index++)
            {
                var slot = order[index]; ref readonly var entry = ref _entries[slot];
                meshes[index] = new VectorMeshSnapshot2D(new VectorMeshHandle2D(SceneId, slot, entry.PublishedGeneration), entry.PublishedDescriptor!, entry.PublishedSequence);
            }
            return new VectorSceneSnapshot2D(meshes, _publicationVersion);
        }
    }

    internal RetainedSceneChangeReadResult2D ReadChangesSince(long publicationVersion, Span<RetainedSceneChange2D<VectorMeshHandle2D>> destination)
    { lock (_gate) return _changes.ReadSince(publicationVersion, destination); }

    internal bool TryCapturePublished(VectorMeshHandle2D handle, out VectorMeshSnapshot2D snapshot)
    {
        lock (_gate)
        {
            var index = handle.Index;
            if (handle.IsValid && handle.SceneId == SceneId && (uint)index < (uint)_entries.Length)
            {
                ref readonly var entry = ref _entries[index];
                if (entry.PublishedActive && entry.PublishedGeneration == handle.Generation && entry.PublishedDescriptor is not null)
                { snapshot = new VectorMeshSnapshot2D(handle, entry.PublishedDescriptor, entry.PublishedSequence); return true; }
            }
            snapshot = default; return false;
        }
    }

    private void RebuildPublishedOrder()
    {
        var count = 0; for (var index = 0; index < _entries.Length; index++) if (_entries[index].PublishedActive) count++;
        var order = new int[count]; var cursor = 0; for (var index = 0; index < _entries.Length; index++) if (_entries[index].PublishedActive) order[cursor++] = index;
        Array.Sort(order, ComparePublishedSlots); Volatile.Write(ref _publishedOrder, order);
    }

    private int ComparePublishedSlots(int left, int right)
    {
        ref readonly var a = ref _entries[left]; ref readonly var b = ref _entries[right];
        var layer = a.PublishedDescriptor!.Layer.CompareTo(b.PublishedDescriptor!.Layer); if (layer != 0) return layer;
        var order = a.PublishedDescriptor.OrderInLayer.CompareTo(b.PublishedDescriptor.OrderInLayer); return order != 0 ? order : a.PublishedSequence.CompareTo(b.PublishedSequence);
    }

    private void MarkPending(int slot, uint generation, RetainedSceneChangeKind2D kind)
    {
        EnsurePendingCapacity(slot + 1); var existing = _pendingKinds[slot];
        if (existing == RetainedSceneChangeKind2D.None)
        { if (_pendingCount == _pendingSlots.Length) Array.Resize(ref _pendingSlots, checked(_pendingSlots.Length * 2)); _pendingSlots[_pendingCount++] = slot; }
        _pendingGenerations[slot] = generation; _pendingKinds[slot] = (kind & RetainedSceneChangeKind2D.Destroyed) != 0 ? RetainedSceneChangeKind2D.Destroyed : existing | kind;
    }

    private void EnsurePendingCapacity(int required)
    { if (_pendingKinds.Length >= required) return; var capacity = _pendingKinds.Length; while (capacity < required) capacity = checked(capacity * 2); Array.Resize(ref _pendingKinds, capacity); Array.Resize(ref _pendingGenerations, capacity); }

    private int FindFreeSlot()
    { for (var index = 0; index < _entries.Length; index++) if (!_entries[index].Active && !_entries[index].PublishedActive) return index; var old = _entries.Length; Array.Resize(ref _entries, checked(old * 2)); EnsurePendingCapacity(_entries.Length); return old; }

    private ref Entry Require(VectorMeshHandle2D handle) { if (!TryResolve(handle, out var index)) throw new InvalidOperationException($"Stale vector mesh handle {handle}."); return ref _entries[index]; }
    private bool TryResolve(VectorMeshHandle2D handle, out int index) { index = handle.Index; return handle.IsValid && handle.SceneId == SceneId && (uint)index < (uint)_entries.Length && _entries[index].Active && _entries[index].Generation == handle.Generation; }

    private struct Entry
    {
        public bool Active; public uint Generation; public ulong Sequence; public VectorMeshDescriptor2D? Descriptor;
        public bool PublishedActive; public uint PublishedGeneration; public ulong PublishedSequence; public VectorMeshDescriptor2D? PublishedDescriptor;
    }
}

public readonly record struct VectorMeshSnapshot2D(VectorMeshHandle2D Handle, VectorMeshDescriptor2D Descriptor, ulong StableSequence);

public readonly struct VectorSceneSnapshot2D
{
    private readonly VectorMeshSnapshot2D[] _meshes;
    public VectorSceneSnapshot2D(VectorMeshSnapshot2D[] meshes, long publicationVersion) { _meshes = meshes ?? throw new ArgumentNullException(nameof(meshes)); PublicationVersion = publicationVersion; }
    public ReadOnlyMemory<VectorMeshSnapshot2D> Meshes => _meshes;
    public ReadOnlySpan<VectorMeshSnapshot2D> Span => _meshes;
    public long PublicationVersion { get; }
}
