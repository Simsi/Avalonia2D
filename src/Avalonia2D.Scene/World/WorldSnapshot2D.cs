using System.Numerics;

namespace Avalonia2D.Scene.World;

public readonly record struct NodeSnapshot2D(
    NodeHandle2D Handle,
    NodeHandle2D Parent,
    Transform2D LocalTransform,
    Matrix3x2 WorldMatrix,
    bool Enabled,
    bool WorldEnabled,
    int Depth,
    long LocalVersion,
    long WorldVersion,
    string? Name);

public readonly record struct WorldPublicationStatistics2D(
    int ActiveNodeCount,
    int TransformVisitedNodeCount,
    int SnapshotPatchCount,
    bool FullSnapshot,
    bool Published);

internal readonly record struct WorldSnapshotChange2D(long PublicationVersion, int Slot);

internal readonly record struct WorldSnapshotChangeReadResult2D(
    int Count,
    bool HasGap,
    bool Truncated,
    long LatestPublicationVersion);

internal readonly record struct WorldSnapshotPatch2D(int Slot, bool IsActive, NodeSnapshot2D Node)
{
    public static WorldSnapshotPatch2D Upsert(in NodeSnapshot2D node)
        => new(node.Handle.Index, true, node);

    public static WorldSnapshotPatch2D Remove(int slot)
        => new(slot, false, default);
}

internal sealed class WorldSnapshotBuffer2D
{
    public NodeSnapshot2D[] Nodes = Array.Empty<NodeSnapshot2D>();
    public int[] NodeIndexBySlot = Array.Empty<int>();
    public WorldSnapshotPatch2D[] PendingPatches = Array.Empty<WorldSnapshotPatch2D>();
    public int[] PendingPatchIndexBySlot = Array.Empty<int>();
    public int Count;
    public int PendingPatchCount;
    public long PublicationVersion;
    public long ChangeVersion;
    public int Readers;
    public bool Initialized;

    public void InitializeFrom(ReadOnlySpan<NodeSnapshot2D> nodes, long changeVersion)
    {
        EnsureNodeCapacity(nodes.Length);
        var requiredSlots = 0;
        for (var index = 0; index < nodes.Length; index++)
            requiredSlots = global::System.Math.Max(requiredSlots, checked(nodes[index].Handle.Index + 1));
        EnsureSlotCapacity(requiredSlots);
        if (NodeIndexBySlot.Length > 0) Array.Fill(NodeIndexBySlot, -1);
        nodes.CopyTo(Nodes);
        for (var index = 0; index < nodes.Length; index++)
            NodeIndexBySlot[nodes[index].Handle.Index] = index;
        if (Count > nodes.Length)
            Array.Clear(Nodes, nodes.Length, Count - nodes.Length);
        Count = nodes.Length;
        PendingPatchCount = 0;
        if (PendingPatchIndexBySlot.Length > 0) Array.Fill(PendingPatchIndexBySlot, -1);
        ChangeVersion = changeVersion;
        Initialized = true;
    }

    public void ApplyPendingPatches()
    {
        if (PendingPatchCount == 0) return;
        ApplyPatches(PendingPatches.AsSpan(0, PendingPatchCount));
        for (var index = 0; index < PendingPatchCount; index++)
        {
            var slot = PendingPatches[index].Slot;
            if ((uint)slot < (uint)PendingPatchIndexBySlot.Length)
                PendingPatchIndexBySlot[slot] = -1;
            PendingPatches[index] = default;
        }
        PendingPatchCount = 0;
    }

    public void QueuePatches(ReadOnlySpan<WorldSnapshotPatch2D> patches)
    {
        for (var index = 0; index < patches.Length; index++)
        {
            ref readonly var patch = ref patches[index];
            if (patch.Slot < 0) continue;
            EnsurePendingSlotCapacity(patch.Slot + 1);
            var pendingIndex = PendingPatchIndexBySlot[patch.Slot];
            if (pendingIndex >= 0)
            {
                PendingPatches[pendingIndex] = patch;
                continue;
            }
            EnsurePendingCapacity(PendingPatchCount + 1);
            PendingPatchIndexBySlot[patch.Slot] = PendingPatchCount;
            PendingPatches[PendingPatchCount++] = patch;
        }
    }

    public void ApplyPatches(ReadOnlySpan<WorldSnapshotPatch2D> patches)
    {
        for (var index = 0; index < patches.Length; index++) ApplyPatch(patches[index]);
    }

    private void ApplyPatch(in WorldSnapshotPatch2D patch)
    {
        if (patch.Slot < 0) return;
        EnsureSlotCapacity(patch.Slot + 1);
        var nodeIndex = NodeIndexBySlot[patch.Slot];
        if (!patch.IsActive)
        {
            if (nodeIndex < 0) return;
            var lastIndex = Count - 1;
            if (nodeIndex != lastIndex)
            {
                var moved = Nodes[lastIndex];
                Nodes[nodeIndex] = moved;
                NodeIndexBySlot[moved.Handle.Index] = nodeIndex;
            }
            Nodes[lastIndex] = default;
            Count = lastIndex;
            NodeIndexBySlot[patch.Slot] = -1;
            return;
        }

        if (nodeIndex >= 0)
        {
            Nodes[nodeIndex] = patch.Node;
            return;
        }

        EnsureNodeCapacity(Count + 1);
        Nodes[Count] = patch.Node;
        NodeIndexBySlot[patch.Slot] = Count;
        Count++;
    }

    private void EnsureNodeCapacity(int capacity)
    {
        if (Nodes.Length >= capacity) return;
        var next = global::System.Math.Max(16, Nodes.Length == 0 ? 16 : Nodes.Length);
        while (next < capacity) next = checked(next * 2);
        Array.Resize(ref Nodes, next);
    }

    private void EnsureSlotCapacity(int capacity)
    {
        if (NodeIndexBySlot.Length >= capacity) return;
        var old = NodeIndexBySlot.Length;
        var next = RoundCapacity(capacity);
        Array.Resize(ref NodeIndexBySlot, next);
        Array.Fill(NodeIndexBySlot, -1, old, next - old);
    }

    private void EnsurePendingCapacity(int capacity)
    {
        if (PendingPatches.Length >= capacity) return;
        Array.Resize(ref PendingPatches, RoundCapacity(capacity));
    }

    private void EnsurePendingSlotCapacity(int capacity)
    {
        if (PendingPatchIndexBySlot.Length >= capacity) return;
        var old = PendingPatchIndexBySlot.Length;
        var next = RoundCapacity(capacity);
        Array.Resize(ref PendingPatchIndexBySlot, next);
        Array.Fill(PendingPatchIndexBySlot, -1, old, next - old);
    }

    private static int RoundCapacity(int required)
    {
        var capacity = 16;
        while (capacity < required) capacity = checked(capacity * 2);
        return capacity;
    }
}

public struct WorldSnapshotLease2D : IDisposable
{
    private WorldSnapshotPublisher2D? _owner;
    private readonly WorldSnapshotBuffer2D _buffer;
    private readonly int _ticketIndex;
    private readonly int _ticketGeneration;

    internal WorldSnapshotLease2D(WorldSnapshotPublisher2D owner, WorldSnapshotBuffer2D buffer, int ticketIndex, int ticketGeneration)
    {
        _owner = owner;
        _buffer = buffer;
        _ticketIndex = ticketIndex;
        _ticketGeneration = ticketGeneration;
    }

    public long PublicationVersion => Buffer.PublicationVersion;
    public long ChangeVersion => Buffer.ChangeVersion;
    public int Count => Buffer.Count;
    public ReadOnlyMemory<NodeSnapshot2D> Nodes
    {
        get
        {
            var buffer = Buffer;
            return buffer.Nodes.AsMemory(0, buffer.Count);
        }
    }

    public ReadOnlySpan<NodeSnapshot2D> Span
    {
        get
        {
            var buffer = Buffer;
            return buffer.Nodes.AsSpan(0, buffer.Count);
        }
    }

    public bool TryGet(NodeHandle2D handle, out NodeSnapshot2D node)
    {
        var buffer = Buffer;
        if (!handle.IsValid || (uint)handle.Index >= (uint)buffer.NodeIndexBySlot.Length)
        {
            node = default;
            return false;
        }
        var index = buffer.NodeIndexBySlot[handle.Index];
        if ((uint)index < (uint)buffer.Count && buffer.Nodes[index].Handle == handle)
        {
            node = buffer.Nodes[index];
            return true;
        }
        node = default;
        return false;
    }

    internal bool TryGetSlot(int slot, out NodeSnapshot2D node)
    {
        var buffer = Buffer;
        if ((uint)slot >= (uint)buffer.NodeIndexBySlot.Length)
        {
            node = default;
            return false;
        }
        var index = buffer.NodeIndexBySlot[slot];
        if ((uint)index < (uint)buffer.Count)
        {
            node = buffer.Nodes[index];
            return true;
        }
        node = default;
        return false;
    }

    internal WorldSnapshotBuffer2D GetBufferView() => Buffer;

    internal WorldSnapshotChangeReadResult2D ReadChangedSlotsSince(long publicationVersion, Span<int> destination)
    {
        var owner = _owner ?? throw new ObjectDisposedException(nameof(WorldSnapshotLease2D));
        return owner.ReadChangedSlotsSince(_ticketIndex, _ticketGeneration, publicationVersion, destination);
    }

    public void Dispose()
    {
        var owner = Interlocked.Exchange(ref _owner, null);
        owner?.ReleaseLease(_ticketIndex, _ticketGeneration);
    }

    private WorldSnapshotBuffer2D Buffer
        => _owner is not null ? _buffer : throw new ObjectDisposedException(nameof(WorldSnapshotLease2D));
}

internal sealed class WorldSnapshotPublisher2D
{
    private sealed class LeaseTicket2D
    {
        public int Generation;
        public bool IsActive;
        public WorldSnapshotBuffer2D? Buffer;
    }

    private readonly object _gate = new();
    private readonly WorldSnapshotBuffer2D[] _buffers = [new(), new(), new()];
    private readonly WorldSnapshotChange2D[] _renderChanges;
    private LeaseTicket2D[] _tickets = CreateTickets(16);
    private int _publishedIndex = -1;
    private long _publicationVersion;
    private int _renderChangeCount;
    private int _renderChangeNext;
    private long _renderChangeHistoryFloorPublicationVersion;

    public WorldSnapshotPublisher2D(int renderChangeJournalCapacity = 131_072)
    {
        if (renderChangeJournalCapacity < 256 || renderChangeJournalCapacity > 4_194_304)
            throw new ArgumentOutOfRangeException(nameof(renderChangeJournalCapacity));
        _renderChanges = new WorldSnapshotChange2D[renderChangeJournalCapacity];
    }

    public long PublicationVersion => Interlocked.Read(ref _publicationVersion);

    /// <summary>
    /// One-time bootstrap. All three buffers receive the same baseline so later publications can
    /// stay patch-only even when a previous immutable buffer is temporarily leased by rendering.
    /// </summary>
    public bool PublishInitial(ReadOnlySpan<NodeSnapshot2D> nodes, long changeVersion)
    {
        lock (_gate)
        {
            if (_publishedIndex >= 0) throw new InvalidOperationException("World snapshot publisher is already initialized.");
            for (var index = 0; index < _buffers.Length; index++)
            {
                var buffer = _buffers[index];
                buffer.InitializeFrom(nodes, changeVersion);
                buffer.PublicationVersion = 0;
            }
            var published = _buffers[0];
            published.PublicationVersion = ++_publicationVersion;
            Volatile.Write(ref _publishedIndex, 0);
            return true;
        }
    }

    /// <summary>
    /// Publishes only changed node slots. Buffers that are immutable because they are leased keep
    /// a deduplicated per-slot pending patch set and catch up without copying the whole world.
    /// </summary>
    public bool PublishPatches(ReadOnlySpan<WorldSnapshotPatch2D> patches, long changeVersion)
    {
        lock (_gate)
        {
            var publishedIndex = Volatile.Read(ref _publishedIndex);
            if (publishedIndex < 0) throw new InvalidOperationException("PublishInitial must be called before incremental world publication.");
            var candidate = FindWritableBuffer(publishedIndex);
            if (candidate < 0) return false;

            var candidateBuffer = _buffers[candidate];
            if (!candidateBuffer.Initialized)
                throw new InvalidOperationException("Incremental snapshot candidate is not initialized.");
            candidateBuffer.ApplyPendingPatches();
            candidateBuffer.ApplyPatches(patches);
            candidateBuffer.ChangeVersion = changeVersion;
            var publicationVersion = ++_publicationVersion;
            candidateBuffer.PublicationVersion = publicationVersion;
            Volatile.Write(ref _publishedIndex, candidate);

            // The old published buffer becomes mutable only after the index switch. Any buffer
            // still leased remains immutable and receives a deduplicated pending patch set.
            for (var index = 0; index < _buffers.Length; index++)
            {
                if (index == candidate) continue;
                var buffer = _buffers[index];
                if (buffer.Readers == 0)
                {
                    buffer.ApplyPendingPatches();
                    buffer.ApplyPatches(patches);
                    buffer.ChangeVersion = changeVersion;
                }
                else
                {
                    buffer.QueuePatches(patches);
                }
            }
            AppendRenderChanges(publicationVersion, patches);
            return true;
        }
    }

    public WorldSnapshotLease2D AcquireLatest()
    {
        lock (_gate)
        {
            var index = Volatile.Read(ref _publishedIndex);
            WorldSnapshotBuffer2D buffer;
            if (index < 0)
            {
                buffer = _buffers[0];
                buffer.Count = 0;
                buffer.ChangeVersion = 0;
                buffer.PublicationVersion = 0;
            }
            else
            {
                buffer = _buffers[index];
            }

            var ticketIndex = FindFreeTicket();
            if (ticketIndex < 0)
            {
                var previousLength = _tickets.Length;
                Array.Resize(ref _tickets, checked(previousLength * 2));
                for (var ticket = previousLength; ticket < _tickets.Length; ticket++)
                    _tickets[ticket] = new LeaseTicket2D();
                ticketIndex = previousLength;
            }

            var leaseTicket = _tickets[ticketIndex];
            var generation = leaseTicket.Generation == int.MaxValue ? 1 : leaseTicket.Generation + 1;
            leaseTicket.Generation = generation;
            leaseTicket.Buffer = buffer;
            leaseTicket.IsActive = true;
            buffer.Readers++;
            return new WorldSnapshotLease2D(this, buffer, ticketIndex, generation);
        }
    }

    internal WorldSnapshotChangeReadResult2D ReadChangedSlotsSince(
        int ticketIndex,
        int generation,
        long publicationVersion,
        Span<int> destination)
    {
        if (publicationVersion < 0) throw new ArgumentOutOfRangeException(nameof(publicationVersion));
        lock (_gate)
        {
            if ((uint)ticketIndex >= (uint)_tickets.Length)
                throw new ObjectDisposedException(nameof(WorldSnapshotLease2D));
            var ticket = _tickets[ticketIndex];
            if (!ticket.IsActive || ticket.Generation != generation || ticket.Buffer is null)
                throw new ObjectDisposedException(nameof(WorldSnapshotLease2D));

            var latest = ticket.Buffer.PublicationVersion;
            if (publicationVersion >= latest || _renderChangeCount == 0)
                return new WorldSnapshotChangeReadResult2D(0, false, false, latest);
            if (publicationVersion < _renderChangeHistoryFloorPublicationVersion)
                return new WorldSnapshotChangeReadResult2D(0, true, false, latest);

            var oldest = (_renderChangeNext - _renderChangeCount + _renderChanges.Length) % _renderChanges.Length;
            var low = 0;
            var high = _renderChangeCount;
            while (low < high)
            {
                var middle = low + ((high - low) >> 1);
                var change = _renderChanges[(oldest + middle) % _renderChanges.Length];
                if (change.PublicationVersion <= publicationVersion) low = middle + 1;
                else high = middle;
            }

            var written = 0;
            var truncated = false;
            for (var offset = low; offset < _renderChangeCount; offset++)
            {
                var change = _renderChanges[(oldest + offset) % _renderChanges.Length];
                if (change.PublicationVersion > latest) break;
                if (written < destination.Length) destination[written++] = change.Slot;
                else truncated = true;
            }
            return new WorldSnapshotChangeReadResult2D(written, false, truncated, latest);
        }
    }

    internal void ReleaseLease(int ticketIndex, int generation)
    {
        lock (_gate)
        {
            if ((uint)ticketIndex >= (uint)_tickets.Length) return;
            var ticket = _tickets[ticketIndex];
            if (!ticket.IsActive || ticket.Generation != generation) return;
            var buffer = ticket.Buffer;
            ticket.Buffer = null;
            ticket.IsActive = false;
            if (buffer is not null)
            {
                if (buffer.Readers <= 0)
                    throw new InvalidOperationException("Snapshot reader accounting underflow was detected.");
                buffer.Readers--;
            }
        }
    }

    private void AppendRenderChanges(long publicationVersion, ReadOnlySpan<WorldSnapshotPatch2D> patches)
    {
        for (var index = 0; index < patches.Length; index++)
        {
            if (_renderChangeCount == _renderChanges.Length)
            {
                var overwritten = _renderChanges[_renderChangeNext];
                if (overwritten.PublicationVersion > _renderChangeHistoryFloorPublicationVersion)
                    _renderChangeHistoryFloorPublicationVersion = overwritten.PublicationVersion;
            }
            else
            {
                _renderChangeCount++;
            }

            _renderChanges[_renderChangeNext] = new WorldSnapshotChange2D(publicationVersion, patches[index].Slot);
            _renderChangeNext = (_renderChangeNext + 1) % _renderChanges.Length;
        }
    }

    private int FindWritableBuffer(int published)
    {
        for (var offset = 1; offset <= _buffers.Length; offset++)
        {
            var index = (published + offset) % _buffers.Length;
            if (index == published) continue;
            if (_buffers[index].Readers == 0) return index;
        }
        return -1;
    }

    private int FindFreeTicket()
    {
        for (var index = 0; index < _tickets.Length; index++)
            if (!_tickets[index].IsActive) return index;
        return -1;
    }

    private static LeaseTicket2D[] CreateTickets(int count)
    {
        var tickets = new LeaseTicket2D[count];
        for (var index = 0; index < tickets.Length; index++) tickets[index] = new LeaseTicket2D();
        return tickets;
    }
}
