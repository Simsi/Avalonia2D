using Avalonia2D.Render2D.Rendering;

namespace Avalonia2D.Render2D.Text;

public readonly record struct TextBlockHandle2D(uint SceneId, int Index, uint Generation)
{
    public bool IsValid => SceneId != 0 && Index >= 0 && Generation != 0;
    public static TextBlockHandle2D Invalid => default;
    public override string ToString() => IsValid ? $"Text:{SceneId}/{Index}@{Generation}" : "Invalid";
}

[Flags]
public enum TextBlockRevisionKind2D : byte { None=0, Content=1, Style=2, Transform=4, Ordering=8, All=Content|Style|Transform|Ordering }

public readonly record struct TextBlockSnapshot2D(TextBlockHandle2D Handle, TextBlockDescriptor2D Descriptor, ulong StableSequence, long ContentRevision, long StyleRevision, long TransformRevision, long OrderingRevision);

/// <summary>
/// Retained text store with independent value and ordering publications. PublishChanges touches only
/// changed slots and appends a bounded change journal; deterministic ordering is rebuilt only when
/// layer/order/visibility/topology changes. CaptureSnapshot remains an explicit O(N) materialization
/// API for tooling and recovery, while renderers consume the retained journal on the hot path.
/// </summary>
public sealed class TextScene2D
{
    private static int s_nextSceneId;
    private readonly object _gate = new();
    private Entry[] _entries = new Entry[32];
    private int[] _publishedOrder = Array.Empty<int>();
    private readonly RetainedSceneChangeJournal2D<TextBlockHandle2D> _changes = new();
    private RetainedSceneChangeKind2D[] _pendingKinds = new RetainedSceneChangeKind2D[32];
    private uint[] _pendingGenerations = new uint[32];
    private int[] _pendingSlots = new int[32];
    private int _pendingCount;
    private uint _nextGeneration = 1;
    private ulong _nextSequence = 1;
    private int _activeCount;
    private long _mutationVersion;
    private long _publicationVersion;
    private long _publishedMutationVersion;
    private long _orderingMutationVersion;
    private long _publishedOrderingVersion;

    public TextScene2D()
    {
        SceneId = unchecked((uint)Interlocked.Increment(ref s_nextSceneId));
        if (SceneId == 0) SceneId = unchecked((uint)Interlocked.Increment(ref s_nextSceneId));
    }

    public event EventHandler? Published;
    public uint SceneId { get; }
    public int Count { get { lock (_gate) return _activeCount; } }
    public long MutationVersion => Interlocked.Read(ref _mutationVersion);
    public long PublicationVersion => Interlocked.Read(ref _publicationVersion);
    public long OrderingPublicationVersion => Interlocked.Read(ref _publishedOrderingVersion);

    public TextBlockHandle2D Create(TextBlockDescriptor2D descriptor)
    {
        var copy = CloneDescriptor(descriptor);
        lock (_gate)
        {
            var index = FindFreeSlot();
            var generation = NextGeneration();
            _entries[index].Active = true;
            _entries[index].Generation = generation;
            _entries[index].Sequence = _nextSequence++;
            _entries[index].Descriptor = copy;
            _entries[index].ContentRevision = _entries[index].StyleRevision = _entries[index].TransformRevision = _entries[index].OrderingRevision = 1;
            _activeCount++;
            _mutationVersion++;
            _orderingMutationVersion++;
            MarkPending(index, generation, RetainedSceneChangeKind2D.Created);
            return new TextBlockHandle2D(SceneId, index, generation);
        }
    }

    public void Update(TextBlockHandle2D handle, TextBlockDescriptor2D descriptor)
    {
        var copy = CloneDescriptor(descriptor);
        lock (_gate)
        {
            ref var entry = ref Require(handle);
            var previous = entry.Descriptor!;
            var contentChanged = !ContentEquivalent(previous, copy);
            var styleChanged = !StyleEquivalent(previous, copy);
            var transformChanged = previous.Position != copy.Position || previous.Node != copy.Node;
            var orderingChanged = previous.Layer != copy.Layer || previous.OrderInLayer != copy.OrderInLayer || previous.Visible != copy.Visible;
            if (!contentChanged && !styleChanged && !transformChanged && !orderingChanged) return;
            if (contentChanged) entry.ContentRevision = NextRevision(entry.ContentRevision);
            if (styleChanged) entry.StyleRevision = NextRevision(entry.StyleRevision);
            if (transformChanged) entry.TransformRevision = NextRevision(entry.TransformRevision);
            if (orderingChanged) { entry.OrderingRevision = NextRevision(entry.OrderingRevision); _orderingMutationVersion++; }
            entry.Descriptor = copy;
            _mutationVersion++;
            MarkPending(handle.Index, handle.Generation, RetainedSceneChangeKind2D.Updated);
        }
    }

    public TextBlockDescriptor2D Get(TextBlockHandle2D handle)
    {
        lock (_gate) return Require(handle).Descriptor!;
    }

    public bool IsAlive(TextBlockHandle2D handle)
    {
        lock (_gate) return TryResolve(handle, out _);
    }

    public bool Destroy(TextBlockHandle2D handle)
    {
        lock (_gate)
        {
            if (!TryResolve(handle, out var index)) return false;
            ref var entry = ref _entries[index];
            entry.Active = false;
            _activeCount--;
            _mutationVersion++;
            _orderingMutationVersion++;
            MarkPending(index, handle.Generation, RetainedSceneChangeKind2D.Destroyed);
            return true;
        }
    }

    /// <summary>
    /// Publishes changed slots. Value-only publications are O(K); deterministic ordering is rebuilt
    /// only for topology/layer/order/visibility changes.
    /// </summary>
    public bool PublishChanges()
    {
        lock (_gate)
        {
            if (_publishedMutationVersion == _mutationVersion) return false;
            var publication = checked(_publicationVersion + 1);
            for (var pendingIndex = 0; pendingIndex < _pendingCount; pendingIndex++)
            {
                var slot = _pendingSlots[pendingIndex];
                ref var entry = ref _entries[slot];
                var kind = _pendingKinds[slot];
                var generation = _pendingGenerations[slot];
                if (entry.Active && entry.Generation == generation)
                {
                    entry.PublishedActive = true;
                    entry.PublishedGeneration = entry.Generation;
                    entry.PublishedSequence = entry.Sequence;
                    entry.PublishedDescriptor = entry.Descriptor;
                    entry.PublishedContentRevision = entry.ContentRevision; entry.PublishedStyleRevision = entry.StyleRevision;
                    entry.PublishedTransformRevision = entry.TransformRevision; entry.PublishedOrderingRevision = entry.OrderingRevision;
                }
                else
                {
                    entry.PublishedActive = false;
                    entry.PublishedDescriptor = null;
                }
                _changes.Append(new RetainedSceneChange2D<TextBlockHandle2D>(publication, new TextBlockHandle2D(SceneId, slot, generation), kind));
                _pendingKinds[slot] = RetainedSceneChangeKind2D.None;
                _pendingGenerations[slot] = 0;
                if (!entry.Active && !entry.PublishedActive) entry.Descriptor = null;
            }
            _pendingCount = 0;

            if (_publishedOrderingVersion != _orderingMutationVersion)
                RebuildPublishedOrder();

            Interlocked.Exchange(ref _publishedMutationVersion, _mutationVersion);
            Interlocked.Exchange(ref _publicationVersion, publication);
            Interlocked.Exchange(ref _publishedOrderingVersion, _orderingMutationVersion);
        }
        Published?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Explicit immutable snapshot materialization for tooling/recovery. Not used by the steady-state renderer path.</summary>
    public TextSceneSnapshot2D CapturePublication() => CaptureSnapshot();

    public TextSceneSnapshot2D CaptureSnapshot()
    {
        lock (_gate)
        {
            var order = _publishedOrder;
            var blocks = new TextBlockSnapshot2D[order.Length];
            for (var index = 0; index < order.Length; index++)
            {
                var slot = order[index];
                ref readonly var entry = ref _entries[slot];
                blocks[index] = new TextBlockSnapshot2D(
                    new TextBlockHandle2D(SceneId, slot, entry.PublishedGeneration),
                    entry.PublishedDescriptor!,
                    entry.PublishedSequence, entry.PublishedContentRevision, entry.PublishedStyleRevision, entry.PublishedTransformRevision, entry.PublishedOrderingRevision);
            }
            return new TextSceneSnapshot2D(blocks, _publicationVersion);
        }
    }

    internal RetainedSceneChangeReadResult2D ReadChangesSince(long publicationVersion, Span<RetainedSceneChange2D<TextBlockHandle2D>> destination)
    {
        lock (_gate) return _changes.ReadSince(publicationVersion, destination);
    }

    internal bool TryCapturePublished(TextBlockHandle2D handle, out TextBlockSnapshot2D snapshot)
    {
        lock (_gate)
        {
            var index = handle.Index;
            if (handle.IsValid && handle.SceneId == SceneId && (uint)index < (uint)_entries.Length)
            {
                ref readonly var entry = ref _entries[index];
                if (entry.PublishedActive && entry.PublishedGeneration == handle.Generation && entry.PublishedDescriptor is not null)
                {
                    snapshot = new TextBlockSnapshot2D(handle, entry.PublishedDescriptor, entry.PublishedSequence, entry.PublishedContentRevision, entry.PublishedStyleRevision, entry.PublishedTransformRevision, entry.PublishedOrderingRevision);
                    return true;
                }
            }
            snapshot = default;
            return false;
        }
    }

    private void RebuildPublishedOrder()
    {
        var count = 0;
        for (var index = 0; index < _entries.Length; index++) if (_entries[index].PublishedActive) count++;
        var order = new int[count];
        var cursor = 0;
        for (var index = 0; index < _entries.Length; index++) if (_entries[index].PublishedActive) order[cursor++] = index;
        Array.Sort(order, ComparePublishedSlots);
        Volatile.Write(ref _publishedOrder, order);
    }

    private int ComparePublishedSlots(int left, int right)
    {
        ref readonly var a = ref _entries[left];
        ref readonly var b = ref _entries[right];
        var layer = a.PublishedDescriptor!.Layer.CompareTo(b.PublishedDescriptor!.Layer);
        if (layer != 0) return layer;
        var order = a.PublishedDescriptor.OrderInLayer.CompareTo(b.PublishedDescriptor.OrderInLayer);
        return order != 0 ? order : a.PublishedSequence.CompareTo(b.PublishedSequence);
    }

    private void MarkPending(int slot, uint generation, RetainedSceneChangeKind2D kind)
    {
        EnsurePendingCapacity(slot + 1);
        var existing = _pendingKinds[slot];
        if (existing == RetainedSceneChangeKind2D.None)
        {
            if (_pendingCount == _pendingSlots.Length) Array.Resize(ref _pendingSlots, checked(_pendingSlots.Length * 2));
            _pendingSlots[_pendingCount++] = slot;
        }
        _pendingGenerations[slot] = generation;
        if ((kind & RetainedSceneChangeKind2D.Destroyed) != 0) _pendingKinds[slot] = RetainedSceneChangeKind2D.Destroyed;
        else if ((existing & RetainedSceneChangeKind2D.Created) != 0) _pendingKinds[slot] = existing | kind;
        else _pendingKinds[slot] = existing | kind;
    }

    private void EnsurePendingCapacity(int required)
    {
        if (_pendingKinds.Length >= required) return;
        var capacity = _pendingKinds.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _pendingKinds, capacity);
        Array.Resize(ref _pendingGenerations, capacity);
    }

    private int FindFreeSlot()
    {
        for (var index = 0; index < _entries.Length; index++)
            if (!_entries[index].Active && !_entries[index].PublishedActive) return index;
        var oldLength = _entries.Length;
        Array.Resize(ref _entries, checked(oldLength * 2));
        EnsurePendingCapacity(_entries.Length);
        return oldLength;
    }

    private uint NextGeneration()
    {
        var value = _nextGeneration++;
        if (value == 0) value = _nextGeneration++;
        return value;
    }

    private ref Entry Require(TextBlockHandle2D handle)
    {
        if (!TryResolve(handle, out var index)) throw new InvalidOperationException($"Text handle is stale or belongs to another scene: {handle}.");
        return ref _entries[index];
    }

    private bool TryResolve(TextBlockHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.IsValid && handle.SceneId == SceneId && (uint)index < (uint)_entries.Length && _entries[index].Active && _entries[index].Generation == handle.Generation;
    }

    private static long NextRevision(long value) => value == long.MaxValue ? 1 : value + 1;

    private static bool ContentEquivalent(TextBlockDescriptor2D a, TextBlockDescriptor2D b)
    {
        if(a.FontSize!=b.FontSize||a.MaximumWidth!=b.MaximumWidth||a.LineHeightScale!=b.LineHeightScale||a.Alignment!=b.Alignment||a.WrapMode!=b.WrapMode||a.Direction!=b.Direction||a.ShapingOptions!=b.ShapingOptions||a.RequiredShapingCapabilities!=b.RequiredShapingCapabilities||!string.Equals(a.Language,b.Language,StringComparison.Ordinal)||a.Spans.Count!=b.Spans.Count) return false;
        for(var i=0;i<a.Spans.Count;i++){var x=a.Spans[i];var y=b.Spans[i];if(!string.Equals(x.Text,y.Text,StringComparison.Ordinal)||!ReferenceEquals(x.Font,y.Font)||x.SizeScale!=y.SizeScale)return false;} return true;
    }

    private static bool StyleEquivalent(TextBlockDescriptor2D a, TextBlockDescriptor2D b)
    {
        if(a.Effect!=b.Effect||a.Spans.Count!=b.Spans.Count)return false; for(var i=0;i<a.Spans.Count;i++)if(a.Spans[i].Color!=b.Spans[i].Color)return false; return true;
    }

    private static TextBlockDescriptor2D CloneDescriptor(TextBlockDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        descriptor.Validate();
        var spans = new TextSpan2D[descriptor.Spans.Count];
        for (var index = 0; index < spans.Length; index++) spans[index] = descriptor.Spans[index];
        return descriptor with { Spans = Array.AsReadOnly(spans) };
    }

    private struct Entry
    {
        public bool Active;
        public uint Generation;
        public ulong Sequence;
        public TextBlockDescriptor2D? Descriptor;
        public long ContentRevision, StyleRevision, TransformRevision, OrderingRevision;
        public bool PublishedActive;
        public uint PublishedGeneration;
        public ulong PublishedSequence;
        public TextBlockDescriptor2D? PublishedDescriptor;
        public long PublishedContentRevision, PublishedStyleRevision, PublishedTransformRevision, PublishedOrderingRevision;
    }
}

public readonly struct TextSceneSnapshot2D
{
    private readonly TextBlockSnapshot2D[] _blocks;
    public TextSceneSnapshot2D(TextBlockSnapshot2D[] blocks, long publicationVersion)
    {
        _blocks = blocks ?? throw new ArgumentNullException(nameof(blocks));
        PublicationVersion = publicationVersion;
    }
    public ReadOnlyMemory<TextBlockSnapshot2D> Blocks => _blocks;
    public ReadOnlySpan<TextBlockSnapshot2D> Span => _blocks;
    public long PublicationVersion { get; }
}
