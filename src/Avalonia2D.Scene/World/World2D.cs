using System.Numerics;
using Avalonia2D.Core.Diagnostics;

namespace Avalonia2D.Scene.World;

public sealed class World2D : IDisposable
{
    private enum NodeState : byte
    {
        Free = 0,
        Reserved = 1,
        Active = 2
    }

    private struct NodeSlot
    {
        public uint Generation;
        public NodeState State;
        public int Parent;
        public int FirstChild;
        public int PreviousSibling;
        public int NextSibling;
        public Transform2D LocalTransform;
        public Matrix3x2 WorldMatrix;
        public bool Enabled;
        public bool WorldEnabled;
        public int Depth;
        public long LocalVersion;
        public long AppliedLocalVersion;
        public long WorldVersion;
        public long ParentWorldVersionSeen;
        public string? Name;
    }

    private static int s_nextWorldId;
    private readonly object _gate = new();
    private readonly WorldCommandQueue2D _commands = new();
    private readonly WorldSnapshotPublisher2D _snapshots;
    private readonly WorldChangeJournal2D _changes;
    private readonly Node2D _rootNode;
    private NodeSlot[] _slots;
    private int[] _freeSlots;
    private int[] _traversalStack;
    private NodeSnapshot2D[] _snapshotScratch;
    private WorldSnapshotPatch2D[] _snapshotPatchScratch;
    private int[] _snapshotDirtySlots;
    private bool[] _snapshotDirtyFlags;
    private int _snapshotDirtyCount;
    private int[] _dirtyWorldSlots;
    private bool[] _dirtyWorldFlags;
    private int _dirtyWorldCount;
    private int _transformVisitedSincePublication;
    private WorldPublicationStatistics2D _lastPublicationStatistics;
    private int _freeCount;
    private int _nextUnusedSlot = 1;
    private int _activeCount;
    private int _reservedCount;
    private int _ownerThreadId;
    private long _nextLocalVersion = 1;
    private long _nextWorldVersion = 1;
    private long _structureVersion = 1;
    private long _lastPublishedChangeVersion = -1;
    private bool _disposed;

    public World2D(int initialCapacity = 128, int changeJournalCapacity = 4096, int renderChangeJournalCapacity = 131_072)
    {
        if (initialCapacity < 1 || initialCapacity > 16_777_216) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        var capacity = RoundCapacity(initialCapacity + 1);
        _slots = new NodeSlot[capacity];
        _freeSlots = new int[capacity];
        _traversalStack = new int[capacity];
        _snapshotScratch = new NodeSnapshot2D[capacity];
        _snapshotPatchScratch = new WorldSnapshotPatch2D[capacity];
        _snapshotDirtySlots = new int[capacity];
        _snapshotDirtyFlags = new bool[capacity];
        _dirtyWorldSlots = new int[capacity];
        _dirtyWorldFlags = new bool[capacity];
        _changes = new WorldChangeJournal2D(changeJournalCapacity);
        _snapshots = new WorldSnapshotPublisher2D(renderChangeJournalCapacity);
        _ownerThreadId = Environment.CurrentManagedThreadId;
        var id = Interlocked.Increment(ref s_nextWorldId);
        if (id <= 0) throw new InvalidOperationException("World identifier space was exhausted.");
        WorldId = (uint)id;

        ref var root = ref _slots[0];
        root.Generation = 1;
        root.State = NodeState.Active;
        root.Parent = -1;
        root.FirstChild = -1;
        root.PreviousSibling = -1;
        root.NextSibling = -1;
        root.LocalTransform = Transform2D.Identity;
        root.WorldMatrix = Matrix3x2.Identity;
        root.Enabled = true;
        root.WorldEnabled = true;
        root.Depth = 0;
        root.LocalVersion = _nextLocalVersion++;
        root.AppliedLocalVersion = root.LocalVersion;
        root.WorldVersion = _nextWorldVersion++;
        root.ParentWorldVersionSeen = 0;
        root.Name = "Root";
        _activeCount = 1;
        Root = HandleFor(0);
        _rootNode = new Node2D(this, Root);
        _changes.Append(WorldChangeKind2D.NodeCreated, Root);
        PublishSnapshotCore();
    }

    public event EventHandler? Published;

    public uint WorldId { get; }
    public NodeHandle2D Root { get; }
    public int ActiveNodeCount { get { lock (_gate) return _activeCount; } }
    public int ReservedNodeCount { get { lock (_gate) return _reservedCount; } }
    public int PendingCommandCount => _commands.Count;
    public int OwnerThreadId => Volatile.Read(ref _ownerThreadId);
    public long ChangeVersion { get { lock (_gate) return _changes.LatestVersion; } }
    public long StructureVersion { get { lock (_gate) return _structureVersion; } }
    public long PublicationVersion { get { lock (_gate) return _snapshots.PublicationVersion; } }
    public WorldPublicationStatistics2D LastPublicationStatistics { get { lock (_gate) return _lastPublicationStatistics; } }

    public Node2D RootNode => _rootNode;

    public Node2D CreateNode(string? name = null, NodeHandle2D parent = default, Transform2D? transform = null)
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            var index = AllocateSlot(NodeState.Active);
            ref var slot = ref _slots[index];
            InitializeActiveSlot(ref slot, name, transform ?? Transform2D.Identity);
            var handle = HandleFor(index);
            var resolvedParent = ResolveParentOrRoot(parent);
            AttachToParent(index, resolvedParent.Index);
            MarkWorldDirty(index);
            MarkSnapshotDirty(index);
            _activeCount++;
            _structureVersion++;
            _changes.Append(WorldChangeKind2D.NodeCreated, handle, resolvedParent);
            return new Node2D(this, handle);
        }
    }

    public NodeHandle2D EnqueueCreateNode(string? name = null, NodeHandle2D parent = default, Transform2D? transform = null)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var value = transform ?? Transform2D.Identity;
            value.Validate();
            var index = AllocateSlot(NodeState.Reserved);
            _reservedCount++;
            var handle = HandleFor(index);
            _commands.Enqueue(new WorldCommand2D(
                WorldCommandKind2D.ActivateReservedNode,
                handle,
                parent,
                value,
                name,
                true));
            return handle;
        }
    }

    public void DestroyNode(NodeHandle2D handle)
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            if (!DestroyNodeCore(handle)) throw new InvalidOperationException($"Cannot destroy inactive node {handle}.");
        }
    }

    public void EnqueueDestroyNode(NodeHandle2D handle)
        => Enqueue(new WorldCommand2D(WorldCommandKind2D.DestroyNode, handle, default, default, null, false));

    public Transform2D GetTransform(NodeHandle2D handle)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            return _slots[index].LocalTransform;
        }
    }

    public void SetTransform(NodeHandle2D handle, Transform2D transform)
    {
        EnsureOwnerThread();
        transform.Validate();
        lock (_gate)
        {
            ThrowIfDisposed();
            SetTransformCore(handle, transform, true);
        }
    }

    /// <summary>
    /// Applies a batch of local transforms under one world lock. The complete batch is validated before mutation,
    /// so stale handles or invalid values cannot leave a partially-applied physics/render synchronization batch.
    /// </summary>
    public int SetTransforms(ReadOnlySpan<WorldTransformUpdate2D> updates)
    {
        EnsureOwnerThread();
        if (updates.IsEmpty) return 0;
        for (var i = 0; i < updates.Length; i++) updates[i].Transform.Validate();
        lock (_gate)
        {
            ThrowIfDisposed();
            for (var i = 0; i < updates.Length; i++) RequireActive(updates[i].Node);
            var changed = 0;
            for (var i = 0; i < updates.Length; i++)
            {
                var update = updates[i];
                var index = update.Node.Index;
                if (_slots[index].LocalTransform == update.Transform) continue;
                SetTransformCore(update.Node, update.Transform, true);
                changed++;
            }
            return changed;
        }
    }

    public void EnqueueSetTransform(NodeHandle2D handle, Transform2D transform)
    {
        transform.Validate();
        Enqueue(new WorldCommand2D(WorldCommandKind2D.SetTransform, handle, default, transform, null, false));
    }

    public NodeHandle2D GetParent(NodeHandle2D handle)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var parent = _slots[index].Parent;
            return parent >= 0 ? HandleFor(parent) : default;
        }
    }

    public void SetParent(NodeHandle2D handle, NodeHandle2D parent)
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            SetParentCore(handle, parent, true);
        }
    }

    public void EnqueueSetParent(NodeHandle2D handle, NodeHandle2D parent)
        => Enqueue(new WorldCommand2D(WorldCommandKind2D.SetParent, handle, parent, default, null, false));

    public bool GetEnabled(NodeHandle2D handle)
    {
        lock (_gate) return _slots[RequireActive(handle)].Enabled;
    }

    public void SetEnabled(NodeHandle2D handle, bool enabled)
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            SetEnabledCore(handle, enabled, true);
        }
    }

    public void EnqueueSetEnabled(NodeHandle2D handle, bool enabled)
        => Enqueue(new WorldCommand2D(WorldCommandKind2D.SetEnabled, handle, default, default, null, enabled));

    public string? GetName(NodeHandle2D handle)
    {
        lock (_gate) return _slots[RequireActive(handle)].Name;
    }

    public void SetName(NodeHandle2D handle, string? name)
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            SetNameCore(handle, name, true);
        }
    }

    public void EnqueueSetName(NodeHandle2D handle, string? name)
        => Enqueue(new WorldCommand2D(WorldCommandKind2D.SetName, handle, default, default, name, false));

    public bool IsAlive(NodeHandle2D handle)
    {
        lock (_gate) return TryResolve(handle, NodeState.Active, out _);
    }

    public bool IsReserved(NodeHandle2D handle)
    {
        lock (_gate) return TryResolve(handle, NodeState.Reserved, out _);
    }

    public Node2D Resolve(NodeHandle2D handle)
    {
        lock (_gate)
        {
            RequireActive(handle);
            return new Node2D(this, handle);
        }
    }

    public int CopyChildrenTo(NodeHandle2D handle, Span<NodeHandle2D> destination)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var child = _slots[index].FirstChild;
            var written = 0;
            while (child >= 0 && written < destination.Length)
            {
                destination[written++] = HandleFor(child);
                child = _slots[child].NextSibling;
            }
            return written;
        }
    }

    public NodeHandle2D[] GetChildren(NodeHandle2D handle)
    {
        lock (_gate)
        {
            var index = RequireActive(handle);
            var count = 0;
            for (var child = _slots[index].FirstChild; child >= 0; child = _slots[child].NextSibling) count++;
            var result = new NodeHandle2D[count];
            var write = 0;
            for (var child = _slots[index].FirstChild; child >= 0; child = _slots[child].NextSibling)
                result[write++] = HandleFor(child);
            return result;
        }
    }

    public WorldCommandFlushResult2D FlushCommands(int maximumCommands = int.MaxValue)
    {
        EnsureOwnerThread();
        if (maximumCommands < 1) throw new ArgumentOutOfRangeException(nameof(maximumCommands));
        var applied = 0;
        var rejected = 0;
        lock (_gate)
        {
            ThrowIfDisposed();
            while (applied + rejected < maximumCommands && _commands.TryDequeue(out var command))
            {
                try
                {
                    if (ApplyCommand(command)) applied++;
                    else rejected++;
                }
                catch (Exception exception)
                {
                    rejected++;
                    if (command.Kind == WorldCommandKind2D.ActivateReservedNode) ReleaseReservation(command.Node);
                    EngineLog2D.Error("World.Commands", $"Rejected {command.Kind} for {command.Node}.", exception);
                }
            }
        }
        return new WorldCommandFlushResult2D(applied, rejected, _commands.Count);
    }

    public void UpdateWorldTransforms()
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            UpdateWorldTransformsCore();
        }
    }

    public bool PublishSnapshot()
    {
        EnsureOwnerThread();
        bool published;
        bool publicationAdvanced;
        lock (_gate)
        {
            ThrowIfDisposed();
            var before = _snapshots.PublicationVersion;
            published = PublishSnapshotCore();
            publicationAdvanced = published && _snapshots.PublicationVersion != before;
        }
        if (publicationAdvanced) Published?.Invoke(this, EventArgs.Empty);
        return published;
    }

    public WorldSnapshotLease2D AcquireSnapshot()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _snapshots.AcquireLatest();
        }
    }

    public WorldChangeReadResult2D ReadChanges(long afterVersion, Span<WorldChange2D> destination)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return _changes.ReadAfter(afterVersion, destination);
        }
    }

    public void ReleaseOwnership()
    {
        EnsureOwnerThread();
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_commands.Count != 0) throw new InvalidOperationException("Flush pending commands before releasing world ownership.");
            Volatile.Write(ref _ownerThreadId, 0);
        }
    }

    public void ClaimOwnership()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var current = Environment.CurrentManagedThreadId;
            var owner = Interlocked.CompareExchange(ref _ownerThreadId, current, 0);
            if (owner != 0 && owner != current)
                throw new InvalidOperationException($"World is owned by thread {owner}; thread {current} cannot claim it.");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            Array.Clear(_slots);
            Array.Clear(_snapshotScratch);
            Array.Clear(_snapshotPatchScratch);
            Array.Clear(_snapshotDirtyFlags);
            Array.Clear(_dirtyWorldFlags);
            _activeCount = 0;
            _reservedCount = 0;
            Published = null;
        }
    }

    private bool ApplyCommand(in WorldCommand2D command)
    {
        return command.Kind switch
        {
            WorldCommandKind2D.ActivateReservedNode => ActivateReserved(command),
            WorldCommandKind2D.DestroyNode => DestroyNodeCore(command.Node),
            WorldCommandKind2D.SetTransform => SetTransformCore(command.Node, command.Transform, false),
            WorldCommandKind2D.SetParent => SetParentCore(command.Node, command.RelatedNode, false),
            WorldCommandKind2D.SetEnabled => SetEnabledCore(command.Node, command.BooleanValue, false),
            WorldCommandKind2D.SetName => SetNameCore(command.Node, command.Name, false),
            _ => false
        };
    }

    private bool ActivateReserved(in WorldCommand2D command)
    {
        if (!TryResolve(command.Node, NodeState.Reserved, out var index)) return false;
        command.Transform.Validate();
        var parent = ResolveParentOrRoot(command.RelatedNode);
        ref var slot = ref _slots[index];
        InitializeActiveSlot(ref slot, command.Name, command.Transform);
        AttachToParent(index, parent.Index);
        MarkWorldDirty(index);
        MarkSnapshotDirty(index);
        _reservedCount--;
        _activeCount++;
        _structureVersion++;
        _changes.Append(WorldChangeKind2D.NodeCreated, command.Node, parent);
        return true;
    }

    private bool DestroyNodeCore(NodeHandle2D handle)
    {
        if (!TryResolve(handle, NodeState.Active, out var index) || index == 0) return false;
        EnsureScratchCapacity(_activeCount + _reservedCount + 1);
        var count = 0;
        _traversalStack[count++] = index;
        for (var read = 0; read < count; read++)
        {
            var current = _traversalStack[read];
            for (var child = _slots[current].FirstChild; child >= 0; child = _slots[child].NextSibling)
                _traversalStack[count++] = child;
        }
        Detach(index);
        for (var offset = count - 1; offset >= 0; offset--)
        {
            var current = _traversalStack[offset];
            var destroyed = HandleFor(current);
            _changes.Append(WorldChangeKind2D.NodeDestroyed, destroyed);
            MarkSnapshotDirty(current);
            FreeSlot(current);
            _activeCount--;
            _structureVersion++;
        }
        return true;
    }

    private bool SetTransformCore(NodeHandle2D handle, Transform2D transform, bool throwOnFailure)
    {
        transform.Validate();
        if (!TryResolve(handle, NodeState.Active, out var index))
        {
            if (throwOnFailure) RequireActive(handle);
            return false;
        }
        ref var slot = ref _slots[index];
        if (slot.LocalTransform == transform) return true;
        slot.LocalTransform = transform;
        slot.LocalVersion = _nextLocalVersion++;
        MarkWorldDirty(index);
        MarkSnapshotDirty(index);
        _changes.Append(WorldChangeKind2D.TransformChanged, handle);
        return true;
    }

    private bool SetParentCore(NodeHandle2D handle, NodeHandle2D parent, bool throwOnFailure)
    {
        if (!TryResolve(handle, NodeState.Active, out var index) || index == 0)
        {
            if (throwOnFailure) throw new InvalidOperationException($"Cannot reparent node {handle}.");
            return false;
        }
        NodeHandle2D resolvedParent;
        try { resolvedParent = ResolveParentOrRoot(parent); }
        catch when (!throwOnFailure) { return false; }
        if (resolvedParent.Index == index || IsDescendant(resolvedParent.Index, index))
        {
            if (throwOnFailure) throw new InvalidOperationException("A node cannot be parented to itself or one of its descendants.");
            return false;
        }
        if (_slots[index].Parent == resolvedParent.Index) return true;
        Detach(index);
        AttachToParent(index, resolvedParent.Index);
        _slots[index].ParentWorldVersionSeen = long.MinValue;
        MarkWorldDirty(index);
        MarkSnapshotDirty(index);
        _changes.Append(WorldChangeKind2D.ParentChanged, handle, resolvedParent);
        return true;
    }

    private bool SetEnabledCore(NodeHandle2D handle, bool enabled, bool throwOnFailure)
    {
        if (!TryResolve(handle, NodeState.Active, out var index))
        {
            if (throwOnFailure) RequireActive(handle);
            return false;
        }
        ref var slot = ref _slots[index];
        if (slot.Enabled == enabled) return true;
        slot.Enabled = enabled;
        slot.ParentWorldVersionSeen = long.MinValue;
        MarkWorldDirty(index);
        MarkSnapshotDirty(index);
        _changes.Append(WorldChangeKind2D.EnabledChanged, handle);
        return true;
    }

    private bool SetNameCore(NodeHandle2D handle, string? name, bool throwOnFailure)
    {
        if (!TryResolve(handle, NodeState.Active, out var index))
        {
            if (throwOnFailure) RequireActive(handle);
            return false;
        }
        ref var slot = ref _slots[index];
        if (string.Equals(slot.Name, name, StringComparison.Ordinal)) return true;
        slot.Name = name;
        MarkSnapshotDirty(index);
        _changes.Append(WorldChangeKind2D.NameChanged, handle);
        return true;
    }

    private void UpdateWorldTransformsCore()
    {
        if (_dirtyWorldCount == 0) return;
        EnsureScratchCapacity(_activeCount + _reservedCount + 1);
        var dirtyCount = _dirtyWorldCount;
        _dirtyWorldCount = 0;

        for (var dirtyIndex = 0; dirtyIndex < dirtyCount; dirtyIndex++)
        {
            var rootIndex = _dirtyWorldSlots[dirtyIndex];
            if ((uint)rootIndex >= (uint)_slots.Length) continue;
            if (_slots[rootIndex].State == NodeState.Active && HasDirtyAncestor(rootIndex))
            {
                _dirtyWorldFlags[rootIndex] = false;
                continue;
            }
            _dirtyWorldFlags[rootIndex] = false;
            if (_slots[rootIndex].State != NodeState.Active) continue;

            var stackCount = 0;
            _traversalStack[stackCount++] = rootIndex;
            while (stackCount > 0)
            {
                var index = _traversalStack[--stackCount];
                ref var slot = ref _slots[index];
                if (slot.State != NodeState.Active) continue;

                var parentWorldVersion = 0L;
                var parentMatrix = Matrix3x2.Identity;
                var parentEnabled = true;
                var depth = 0;
                if (slot.Parent >= 0)
                {
                    ref var parent = ref _slots[slot.Parent];
                    parentWorldVersion = parent.WorldVersion;
                    parentMatrix = parent.WorldMatrix;
                    parentEnabled = parent.WorldEnabled;
                    depth = parent.Depth + 1;
                }

                _transformVisitedSincePublication++;
                var snapshotChanged = false;
                if (slot.AppliedLocalVersion != slot.LocalVersion || slot.ParentWorldVersionSeen != parentWorldVersion || slot.Depth != depth)
                {
                    slot.WorldMatrix = slot.LocalTransform.ToMatrix() * parentMatrix;
                    slot.WorldEnabled = slot.Enabled && parentEnabled;
                    slot.Depth = depth;
                    slot.AppliedLocalVersion = slot.LocalVersion;
                    slot.ParentWorldVersionSeen = parentWorldVersion;
                    slot.WorldVersion = _nextWorldVersion++;
                    snapshotChanged = true;
                }
                else
                {
                    var worldEnabled = slot.Enabled && parentEnabled;
                    if (slot.WorldEnabled != worldEnabled)
                    {
                        slot.WorldEnabled = worldEnabled;
                        slot.WorldVersion = _nextWorldVersion++;
                        snapshotChanged = true;
                    }
                }
                if (snapshotChanged) MarkSnapshotDirty(index);

                for (var child = slot.FirstChild; child >= 0; child = _slots[child].NextSibling)
                    _traversalStack[stackCount++] = child;
            }
        }
    }

    private void MarkWorldDirty(int index)
    {
        if ((uint)index >= (uint)_dirtyWorldFlags.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (_dirtyWorldFlags[index]) return;
        for (var ancestor = _slots[index].Parent; ancestor >= 0; ancestor = _slots[ancestor].Parent)
            if (_dirtyWorldFlags[ancestor]) return;
        _dirtyWorldFlags[index] = true;
        if (_dirtyWorldCount == _dirtyWorldSlots.Length) Array.Resize(ref _dirtyWorldSlots, checked(_dirtyWorldSlots.Length * 2));
        _dirtyWorldSlots[_dirtyWorldCount++] = index;
    }

    private bool HasDirtyAncestor(int index)
    {
        for (var ancestor = _slots[index].Parent; ancestor >= 0; ancestor = _slots[ancestor].Parent)
            if (_dirtyWorldFlags[ancestor]) return true;
        return false;
    }

    private void MarkSnapshotDirty(int index)
    {
        if ((uint)index >= (uint)_snapshotDirtyFlags.Length) throw new ArgumentOutOfRangeException(nameof(index));
        if (_snapshotDirtyFlags[index]) return;
        _snapshotDirtyFlags[index] = true;
        if (_snapshotDirtyCount == _snapshotDirtySlots.Length)
            Array.Resize(ref _snapshotDirtySlots, checked(_snapshotDirtySlots.Length * 2));
        _snapshotDirtySlots[_snapshotDirtyCount++] = index;
    }

    private NodeSnapshot2D CaptureNodeSnapshot(int index)
    {
        ref var slot = ref _slots[index];
        var parent = slot.Parent >= 0 ? HandleFor(slot.Parent) : default;
        return new NodeSnapshot2D(
            HandleFor(index),
            parent,
            slot.LocalTransform,
            slot.WorldMatrix,
            slot.Enabled,
            slot.WorldEnabled,
            slot.Depth,
            slot.LocalVersion,
            slot.WorldVersion,
            slot.Name);
    }

    private void ClearSnapshotDirtySlots()
    {
        for (var index = 0; index < _snapshotDirtyCount; index++)
        {
            var slot = _snapshotDirtySlots[index];
            if ((uint)slot < (uint)_snapshotDirtyFlags.Length) _snapshotDirtyFlags[slot] = false;
        }
        _snapshotDirtyCount = 0;
    }

    private bool PublishSnapshotCore()
    {
        var changeVersion = _changes.LatestVersion;
        if (_lastPublishedChangeVersion >= 0 && _dirtyWorldCount == 0 && _snapshotDirtyCount == 0 && _lastPublishedChangeVersion == changeVersion)
            return true;

        UpdateWorldTransformsCore();
        if (_lastPublishedChangeVersion < 0)
        {
            EnsureScratchCapacity(_activeCount + 1);
            var count = 0;
            for (var index = 0; index < _slots.Length; index++)
            {
                if (_slots[index].State != NodeState.Active) continue;
                _snapshotScratch[count++] = CaptureNodeSnapshot(index);
            }
            var published = _snapshots.PublishInitial(_snapshotScratch.AsSpan(0, count), changeVersion);
            _lastPublicationStatistics = new WorldPublicationStatistics2D(
                _activeCount,
                _transformVisitedSincePublication,
                count,
                true,
                published);
            if (published)
            {
                _lastPublishedChangeVersion = changeVersion;
                ClearSnapshotDirtySlots();
                _transformVisitedSincePublication = 0;
            }
            return published;
        }

        if (_snapshotPatchScratch.Length < _snapshotDirtyCount)
            Array.Resize(ref _snapshotPatchScratch, RoundCapacity(_snapshotDirtyCount));
        var patchCount = 0;
        for (var dirtyIndex = 0; dirtyIndex < _snapshotDirtyCount; dirtyIndex++)
        {
            var slotIndex = _snapshotDirtySlots[dirtyIndex];
            if ((uint)slotIndex >= (uint)_slots.Length) continue;
            ref var slot = ref _slots[slotIndex];
            _snapshotPatchScratch[patchCount++] = slot.State == NodeState.Active
                ? WorldSnapshotPatch2D.Upsert(CaptureNodeSnapshot(slotIndex))
                : WorldSnapshotPatch2D.Remove(slotIndex);
        }

        var incrementalPublished = _snapshots.PublishPatches(_snapshotPatchScratch.AsSpan(0, patchCount), changeVersion);
        if (patchCount > 0) Array.Clear(_snapshotPatchScratch, 0, patchCount);
        _lastPublicationStatistics = new WorldPublicationStatistics2D(
            _activeCount,
            _transformVisitedSincePublication,
            patchCount,
            false,
            incrementalPublished);
        if (incrementalPublished)
        {
            _lastPublishedChangeVersion = changeVersion;
            ClearSnapshotDirtySlots();
            _transformVisitedSincePublication = 0;
        }
        else
        {
            EngineLog2D.Warning("World.Snapshot", "Skipped incremental publication because all non-current immutable snapshot buffers are leased.");
        }
        return incrementalPublished;
    }

    private int AllocateSlot(NodeState state)
    {
        int index;
        if (_freeCount > 0)
        {
            index = _freeSlots[--_freeCount];
        }
        else
        {
            if (_nextUnusedSlot == _slots.Length) Grow();
            index = _nextUnusedSlot++;
        }
        ref var slot = ref _slots[index];
        if (slot.Generation == 0) slot.Generation = 1;
        slot.State = state;
        slot.Parent = -1;
        slot.FirstChild = -1;
        slot.PreviousSibling = -1;
        slot.NextSibling = -1;
        return index;
    }

    private void InitializeActiveSlot(ref NodeSlot slot, string? name, Transform2D transform)
    {
        transform.Validate();
        slot.State = NodeState.Active;
        slot.LocalTransform = transform;
        slot.WorldMatrix = Matrix3x2.Identity;
        slot.Enabled = true;
        slot.WorldEnabled = true;
        slot.Depth = 0;
        slot.LocalVersion = _nextLocalVersion++;
        slot.AppliedLocalVersion = 0;
        slot.WorldVersion = 0;
        slot.ParentWorldVersionSeen = long.MinValue;
        slot.Name = name;
    }

    private void FreeSlot(int index)
    {
        ref var slot = ref _slots[index];
        slot.State = NodeState.Free;
        slot.Parent = -1;
        slot.FirstChild = -1;
        slot.PreviousSibling = -1;
        slot.NextSibling = -1;
        slot.LocalTransform = default;
        slot.WorldMatrix = default;
        slot.Enabled = false;
        slot.WorldEnabled = false;
        slot.Depth = 0;
        slot.LocalVersion = 0;
        slot.AppliedLocalVersion = 0;
        slot.WorldVersion = 0;
        slot.ParentWorldVersionSeen = 0;
        slot.Name = null;
        slot.Generation = slot.Generation == uint.MaxValue ? 1u : slot.Generation + 1u;
        if (_freeCount == _freeSlots.Length) Array.Resize(ref _freeSlots, checked(_freeSlots.Length * 2));
        _freeSlots[_freeCount++] = index;
    }

    private void ReleaseReservation(NodeHandle2D handle)
    {
        if (!TryResolve(handle, NodeState.Reserved, out var index)) return;
        FreeSlot(index);
        _reservedCount--;
    }

    private void AttachToParent(int index, int parentIndex)
    {
        ref var slot = ref _slots[index];
        ref var parent = ref _slots[parentIndex];
        slot.Parent = parentIndex;
        slot.PreviousSibling = -1;
        slot.NextSibling = parent.FirstChild;
        if (parent.FirstChild >= 0) _slots[parent.FirstChild].PreviousSibling = index;
        parent.FirstChild = index;
        slot.ParentWorldVersionSeen = long.MinValue;
    }

    private void Detach(int index)
    {
        ref var slot = ref _slots[index];
        if (slot.Parent >= 0 && _slots[slot.Parent].FirstChild == index)
            _slots[slot.Parent].FirstChild = slot.NextSibling;
        if (slot.PreviousSibling >= 0) _slots[slot.PreviousSibling].NextSibling = slot.NextSibling;
        if (slot.NextSibling >= 0) _slots[slot.NextSibling].PreviousSibling = slot.PreviousSibling;
        slot.Parent = -1;
        slot.PreviousSibling = -1;
        slot.NextSibling = -1;
    }

    private bool IsDescendant(int candidate, int ancestor)
    {
        for (var current = candidate; current >= 0; current = _slots[current].Parent)
            if (current == ancestor) return true;
        return false;
    }

    private NodeHandle2D ResolveParentOrRoot(NodeHandle2D parent)
    {
        if (!parent.IsValid) return Root;
        RequireActive(parent);
        return parent;
    }

    private int RequireActive(NodeHandle2D handle)
    {
        ThrowIfDisposed();
        if (!TryResolve(handle, NodeState.Active, out var index))
            throw new InvalidOperationException($"Node handle is stale, foreign or inactive: {handle}.");
        return index;
    }

    private bool TryResolve(NodeHandle2D handle, NodeState requiredState, out int index)
    {
        index = handle.Index;
        return handle.IsValid
            && handle.WorldId == WorldId
            && (uint)index < (uint)_slots.Length
            && _slots[index].Generation == handle.Generation
            && _slots[index].State == requiredState;
    }

    private NodeHandle2D HandleFor(int index)
    {
        ref var slot = ref _slots[index];
        return new NodeHandle2D(WorldId, index, slot.Generation);
    }

    private void Enqueue(in WorldCommand2D command)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            _commands.Enqueue(command);
        }
    }

    private void EnsureOwnerThread()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var owner = Volatile.Read(ref _ownerThreadId);
        if (owner == 0)
            throw new InvalidOperationException("World has no owner. Call ClaimOwnership on the simulation thread.");
        if (owner != current)
            throw new InvalidOperationException($"World mutation requires owner thread {owner}; current thread is {current}. Use the command queue for cross-thread changes.");
    }

    private void EnsureScratchCapacity(int required)
    {
        if (_traversalStack.Length < required) Array.Resize(ref _traversalStack, RoundCapacity(required));
        if (_snapshotScratch.Length < required) Array.Resize(ref _snapshotScratch, RoundCapacity(required));
    }

    private void Grow()
    {
        var next = checked(_slots.Length * 2);
        Array.Resize(ref _slots, next);
        Array.Resize(ref _freeSlots, next);
        Array.Resize(ref _snapshotPatchScratch, next);
        Array.Resize(ref _snapshotDirtySlots, next);
        Array.Resize(ref _snapshotDirtyFlags, next);
        Array.Resize(ref _dirtyWorldSlots, next);
        Array.Resize(ref _dirtyWorldFlags, next);
        EnsureScratchCapacity(next);
    }

    private static int RoundCapacity(int value)
    {
        var capacity = 16;
        while (capacity < value) capacity = checked(capacity * 2);
        return capacity;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
