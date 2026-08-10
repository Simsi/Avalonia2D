using System.Collections.Concurrent;
using System.Numerics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Sprites;

public sealed class Sprite2D
{
    private readonly SpriteStore2D _store;

    internal Sprite2D(SpriteStore2D store, SpriteHandle2D handle)
    {
        _store = store;
        Handle = handle;
    }

    public SpriteHandle2D Handle { get; }
    public bool IsAlive => _store.IsAlive(Handle);
    public SpriteDescriptor2D Descriptor { get => _store.GetDescriptor(Handle); set => _store.SetDescriptor(Handle, value); }
    public Vector2 Position { get => _store.GetDescriptor(Handle).Position; set => _store.SetPosition(Handle, value); }
    public Vector2 Size { get => _store.GetDescriptor(Handle).Size; set => _store.SetSize(Handle, value); }
    public float Rotation { get => _store.GetDescriptor(Handle).Rotation; set => _store.SetRotation(Handle, value); }
    public Vector2 Pivot { get => _store.GetDescriptor(Handle).Pivot; set => _store.SetPivot(Handle, value); }
    public SpriteUvRect2D UvRect { get => _store.GetDescriptor(Handle).UvRect; set => _store.SetUvRect(Handle, value); }
    public ColorRgba2D Tint { get => _store.GetDescriptor(Handle).Tint; set => _store.SetTint(Handle, value); }
    public float Opacity { get => _store.GetDescriptor(Handle).Opacity; set => _store.SetOpacity(Handle, value); }
    public int Layer { get => _store.GetDescriptor(Handle).Layer; set => _store.SetLayerOrder(Handle, value, OrderInLayer); }
    public int OrderInLayer { get => _store.GetDescriptor(Handle).OrderInLayer; set => _store.SetLayerOrder(Handle, Layer, value); }
    public SpriteTextureHandle2D Texture { get => _store.GetDescriptor(Handle).Texture; set => _store.SetTexture(Handle, value, TextureLayer, Sampling); }
    public int TextureLayer { get => _store.GetDescriptor(Handle).TextureLayer; set => _store.SetTexture(Handle, Texture, value, Sampling); }
    public SpriteSampling2D Sampling { get => _store.GetDescriptor(Handle).Sampling; set => _store.SetTexture(Handle, Texture, TextureLayer, value); }
    public SpriteFlags2D Flags { get => _store.GetDescriptor(Handle).Flags; set => _store.SetFlags(Handle, value); }
    public NodeHandle2D Node { get => _store.GetDescriptor(Handle).Node; set => _store.SetNode(Handle, value); }
    public SpriteBlendMode2D BlendMode { get => _store.GetDescriptor(Handle).BlendMode; set => _store.SetMaterial(Handle, value, ShaderVariant, AlphaCutoff); }
    public SpriteShaderVariant2D ShaderVariant { get => _store.GetDescriptor(Handle).ShaderVariant; set => _store.SetMaterial(Handle, BlendMode, value, AlphaCutoff); }
    public float AlphaCutoff { get => _store.GetDescriptor(Handle).AlphaCutoff; set => _store.SetMaterial(Handle, BlendMode, ShaderVariant, value); }
    public int BatchGroup { get => _store.GetDescriptor(Handle).BatchGroup; set => _store.SetBatchPolicy(Handle, value, BatchMode); }
    public SpriteBatchMode2D BatchMode { get => _store.GetDescriptor(Handle).BatchMode; set => _store.SetBatchPolicy(Handle, BatchGroup, value); }

    public void Destroy() => _store.Destroy(Handle);
}

public sealed class SpriteStore2D : IDisposable
{
    private enum SlotState : byte { Free = 0, Active = 1 }

    private static int s_nextStoreId;
    private readonly object _snapshotGate = new();
    private readonly SpriteSnapshotPublisher2D _publisher = new();
    private readonly ConcurrentQueue<SpriteStoreCommand2D> _commands = new();
    private uint[] _generations;
    private SlotState[] _states;
    private Vector2[] _positions;
    private Vector2[] _sizes;
    private float[] _rotations;
    private Vector2[] _pivots;
    private SpriteUvRect2D[] _uvRects;
    private ColorRgba2D[] _tints;
    private float[] _opacities;
    private int[] _layers;
    private int[] _orders;
    private SpriteTextureHandle2D[] _textures;
    private int[] _textureLayers;
    private SpriteSampling2D[] _samplings;
    private SpriteFlags2D[] _flags;
    private NodeHandle2D[] _nodes;
    private SpriteBlendMode2D[] _blendModes;
    private SpriteShaderVariant2D[] _shaderVariants;
    private float[] _alphaCutoffs;
    private int[] _batchGroups;
    private SpriteBatchMode2D[] _batchModes;
    private uint[] _visualMotions;
    private readonly SpriteChangeJournal2D _changeJournal = new();
    private ulong[] _sequences;
    private long[] _versions;
    private int[] _mutationMarks;
    private int[] _mutationIndices;
    private int[] _mutationSlots;
    private SpriteChangeKind2D[] _mutationKinds;
    private int _mutationStamp;
    private int _mutationCount;
    private int _activeMutationToken;
    private int _nextMutationToken;
    private int[] _freeSlots;
    private SpriteSnapshot2D[] _snapshotScratch;
    private SpriteChangeRecord2D[] _publishChangesScratch = new SpriteChangeRecord2D[65_536];
    private long _lastPublishedChangeVersion;
    private int _nextUnusedSlot;
    private int _freeCount;
    private int _activeCount;
    private ulong _nextSequence;
    private long _changeVersion;
    private long _publicationVersion;
    private long _orderingChangeVersion;
    private long _publishedOrderingVersion;
    private int _ownerThreadId;
    private bool _lastPublicationSucceeded;
    private bool _disposed;

    public SpriteStore2D(int initialCapacity = 256)
    {
        if (initialCapacity < 1) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        var capacity = RoundCapacity(initialCapacity);
        StoreId = unchecked((uint)Interlocked.Increment(ref s_nextStoreId));
        if (StoreId == 0) StoreId = unchecked((uint)Interlocked.Increment(ref s_nextStoreId));
        _generations = new uint[capacity];
        _states = new SlotState[capacity];
        _positions = new Vector2[capacity];
        _sizes = new Vector2[capacity];
        _rotations = new float[capacity];
        _pivots = new Vector2[capacity];
        _uvRects = new SpriteUvRect2D[capacity];
        _tints = new ColorRgba2D[capacity];
        _opacities = new float[capacity];
        _layers = new int[capacity];
        _orders = new int[capacity];
        _textures = new SpriteTextureHandle2D[capacity];
        _textureLayers = new int[capacity];
        _samplings = new SpriteSampling2D[capacity];
        _flags = new SpriteFlags2D[capacity];
        _nodes = new NodeHandle2D[capacity];
        _blendModes = new SpriteBlendMode2D[capacity];
        _shaderVariants = new SpriteShaderVariant2D[capacity];
        _alphaCutoffs = new float[capacity];
        _batchGroups = new int[capacity];
        _batchModes = new SpriteBatchMode2D[capacity];
        _visualMotions = new uint[capacity];
        _sequences = new ulong[capacity];
        _versions = new long[capacity];
        _mutationMarks = new int[capacity];
        _mutationIndices = new int[capacity];
        _mutationSlots = new int[Math.Min(capacity, 256)];
        _mutationKinds = new SpriteChangeKind2D[_mutationSlots.Length];
        _freeSlots = new int[capacity];
        _snapshotScratch = new SpriteSnapshot2D[capacity];
        _ownerThreadId = Environment.CurrentManagedThreadId;
        VisualAnimations = new SpriteVisualAnimationRegistry2D(this, capacity);
    }

    public event EventHandler? Published;
    public uint StoreId { get; }
    /// <summary>GPU-first visual-animation clips and retained playback state owned by this sprite store.</summary>
    public SpriteVisualAnimationRegistry2D VisualAnimations { get; }
    public int Count => Volatile.Read(ref _activeCount);
    public int Capacity => _states.Length;
    public long ChangeVersion => Interlocked.Read(ref _changeVersion);
    /// <summary>Changes only after a published create/destroy/layer/order/batch-policy mutation.</summary>
    public long OrderingPublicationVersion => Interlocked.Read(ref _publishedOrderingVersion);
    public int OwnerThreadId => Volatile.Read(ref _ownerThreadId);
    public int PendingCommandCount => _commands.Count;
    public SpriteStoreStatistics2D Statistics => new(Count, Capacity, ChangeVersion, Interlocked.Read(ref _publicationVersion), _lastPublicationSucceeded);

    public void ClaimOwnership()
    {
        ThrowIfDisposed();
        var current = Environment.CurrentManagedThreadId;
        var previous = Interlocked.CompareExchange(ref _ownerThreadId, current, 0);
        if (previous != 0 && previous != current)
            throw new InvalidOperationException($"Sprite store is owned by thread {previous}; current thread is {current}.");
    }

    public void ReleaseOwnership()
    {
        ThrowIfDisposed();
        if (_activeMutationToken != 0)
            throw new InvalidOperationException("Cannot release SpriteStore2D ownership while a mutation batch is active.");
        var current = Environment.CurrentManagedThreadId;
        if (Interlocked.CompareExchange(ref _ownerThreadId, 0, current) != current)
            throw new InvalidOperationException("Only the current owner thread can release SpriteStore2D ownership.");
    }

    public Sprite2D CreateSprite(SpriteDescriptor2D descriptor = default)
        => new(this, CreateHandle(descriptor));

    public SpriteHandle2D CreateHandle(SpriteDescriptor2D descriptor = default)
    {
        EnsureOwnerThread();
        descriptor = NormalizeDefault(descriptor);
        descriptor.Validate();
        return CreateHandleValidated(descriptor);
    }

    private SpriteHandle2D CreateHandleValidated(in SpriteDescriptor2D descriptor)
    {
        if (_nextSequence == ulong.MaxValue) throw new InvalidOperationException("Sprite stable-sequence space is exhausted.");
        var index = AllocateSlot();
        _positions[index] = descriptor.Position;
        _sizes[index] = descriptor.Size;
        _rotations[index] = descriptor.Rotation;
        _pivots[index] = descriptor.Pivot;
        _uvRects[index] = descriptor.UvRect;
        _tints[index] = descriptor.Tint.Clamped();
        _opacities[index] = descriptor.Opacity;
        _layers[index] = descriptor.Layer;
        _orders[index] = descriptor.OrderInLayer;
        _textures[index] = descriptor.Texture;
        _textureLayers[index] = descriptor.TextureLayer;
        _samplings[index] = descriptor.Sampling;
        _flags[index] = descriptor.Flags;
        _nodes[index] = descriptor.Node;
        _blendModes[index] = descriptor.BlendMode;
        _shaderVariants[index] = descriptor.ShaderVariant;
        _alphaCutoffs[index] = descriptor.AlphaCutoff;
        _batchGroups[index] = descriptor.BatchGroup;
        _batchModes[index] = descriptor.BatchMode;
        _visualMotions[index] = descriptor.VisualMotionPacked;
        _sequences[index] = ++_nextSequence;
        var handle = HandleFor(index);
        var version = ++_changeVersion;
        _versions[index] = version;
        _changeJournal.Append(new SpriteChangeRecord2D(version, handle, SpriteChangeKind2D.Created | SpriteChangeKind2D.AllRenderable));
        _orderingChangeVersion++;
        _activeCount++;
        return handle;
    }

    public void CreateRange(ReadOnlySpan<SpriteDescriptor2D> descriptors, Span<SpriteHandle2D> destination)
    {
        EnsureOwnerThread();
        if (destination.Length < descriptors.Length) throw new ArgumentException("Destination span is too small.", nameof(destination));
        if ((ulong)descriptors.Length > ulong.MaxValue - _nextSequence)
            throw new InvalidOperationException("Sprite stable-sequence space is exhausted.");
        for (var index = 0; index < descriptors.Length; index++) NormalizeDefault(descriptors[index]).Validate();
        for (var index = 0; index < descriptors.Length; index++)
            destination[index] = CreateHandleValidated(NormalizeDefault(descriptors[index]));
    }

    public bool IsAlive(SpriteHandle2D handle)
    {
        if (_disposed || !handle.IsValid || handle.StoreId != StoreId || (uint)handle.Index >= (uint)_states.Length) return false;
        return _states[handle.Index] == SlotState.Active && _generations[handle.Index] == handle.Generation;
    }

    public SpriteDescriptor2D GetDescriptor(SpriteHandle2D handle)
    {
        EnsureOwnerThread(allowMutationBatch: true);
        var index = RequireActive(handle);
        return DescriptorAt(index);
    }

    public void SetDescriptor(SpriteHandle2D handle, SpriteDescriptor2D descriptor)
    {
        EnsureOwnerThread();
        descriptor = NormalizeDefault(descriptor);
        descriptor.Validate();
        var index = RequireActive(handle);
        _positions[index] = descriptor.Position;
        _sizes[index] = descriptor.Size;
        _rotations[index] = descriptor.Rotation;
        _pivots[index] = descriptor.Pivot;
        _uvRects[index] = descriptor.UvRect;
        _tints[index] = descriptor.Tint.Clamped();
        _opacities[index] = descriptor.Opacity;
        _layers[index] = descriptor.Layer;
        _orders[index] = descriptor.OrderInLayer;
        _textures[index] = descriptor.Texture;
        _textureLayers[index] = descriptor.TextureLayer;
        _samplings[index] = descriptor.Sampling;
        _flags[index] = descriptor.Flags;
        _nodes[index] = descriptor.Node;
        _blendModes[index] = descriptor.BlendMode;
        _shaderVariants[index] = descriptor.ShaderVariant;
        _alphaCutoffs[index] = descriptor.AlphaCutoff;
        _batchGroups[index] = descriptor.BatchGroup;
        _batchModes[index] = descriptor.BatchMode;
        _visualMotions[index] = descriptor.VisualMotionPacked;
        Touch(index, SpriteChangeKind2D.AllRenderable);
    }

    public void SetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation, Vector2 pivot)
    {
        EnsureOwnerThread();
        SpriteDescriptor2D.ValidateTransform(position, size, rotation, pivot);
        var index = RequireActive(handle);
        _positions[index] = position;
        _sizes[index] = size;
        _rotations[index] = rotation;
        _pivots[index] = pivot;
        Touch(index, SpriteChangeKind2D.Transform);
    }

    public void SetPosition(SpriteHandle2D handle, Vector2 value)
    {
        EnsureOwnerThread();
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _positions[index] = value;
        Touch(index, SpriteChangeKind2D.Transform);
    }

    public void SetSize(SpriteHandle2D handle, Vector2 value)
    {
        EnsureOwnerThread();
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X <= 0f || value.Y <= 0f)
            throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _sizes[index] = value;
        Touch(index, SpriteChangeKind2D.Transform);
    }

    public void SetRotation(SpriteHandle2D handle, float value)
    {
        EnsureOwnerThread();
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _rotations[index] = value;
        Touch(index, SpriteChangeKind2D.Transform);
    }

    public void SetPivot(SpriteHandle2D handle, Vector2 value)
    {
        EnsureOwnerThread();
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X < -16f || value.X > 16f || value.Y < -16f || value.Y > 16f)
            throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _pivots[index] = value;
        Touch(index, SpriteChangeKind2D.Transform);
    }

    /// <summary>
    /// Opens a stack-only high-throughput mutation batch. The writer applies changes directly to the
    /// dense arrays and coalesces all change masks by sprite slot, so one sprite produces one journal
    /// record when the writer is disposed even if several of its properties were updated.
    /// </summary>
    public SpriteMutationWriter2D BeginMutationBatch()
    {
        EnsureOwnerThread();
        var token = BeginMutationBatchCore();
        return new SpriteMutationWriter2D(this, token);
    }

    public void SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D> updates)
    {
        EnsureOwnerThread();
        for (var index = 0; index < updates.Length; index++)
        {
            ref readonly var update = ref updates[index];
            SpriteDescriptor2D.ValidateTransform(update.Position, update.Size, update.Rotation, update.Pivot);
            RequireActive(update.Handle);
        }

        if (updates.IsEmpty) return;
        var token = BeginMutationBatchCore();
        try
        {
            for (var index = 0; index < updates.Length; index++)
            {
                ref readonly var update = ref updates[index];
                var slot = update.Handle.Index;
                _positions[slot] = update.Position;
                _sizes[slot] = update.Size;
                _rotations[slot] = update.Rotation;
                _pivots[slot] = update.Pivot;
                TrackMutation(slot, SpriteChangeKind2D.Transform);
            }
        }
        finally
        {
            CommitMutationBatch(token);
        }
    }

    internal void MutationSetDescriptor(int token, SpriteHandle2D handle, SpriteDescriptor2D descriptor)
    {
        RequireMutationWriter(token);
        descriptor = NormalizeDefault(descriptor);
        descriptor.Validate();
        var index = RequireActive(handle);
        _positions[index] = descriptor.Position;
        _sizes[index] = descriptor.Size;
        _rotations[index] = descriptor.Rotation;
        _pivots[index] = descriptor.Pivot;
        _uvRects[index] = descriptor.UvRect;
        _tints[index] = descriptor.Tint.Clamped();
        _opacities[index] = descriptor.Opacity;
        _layers[index] = descriptor.Layer;
        _orders[index] = descriptor.OrderInLayer;
        _textures[index] = descriptor.Texture;
        _textureLayers[index] = descriptor.TextureLayer;
        _samplings[index] = descriptor.Sampling;
        _flags[index] = descriptor.Flags;
        _nodes[index] = descriptor.Node;
        _blendModes[index] = descriptor.BlendMode;
        _shaderVariants[index] = descriptor.ShaderVariant;
        _alphaCutoffs[index] = descriptor.AlphaCutoff;
        _batchGroups[index] = descriptor.BatchGroup;
        _batchModes[index] = descriptor.BatchMode;
        TrackMutation(index, SpriteChangeKind2D.AllRenderable);
    }

    internal void MutationSetTransform(int token, SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation, Vector2 pivot)
    {
        RequireMutationWriter(token);
        SpriteDescriptor2D.ValidateTransform(position, size, rotation, pivot);
        var index = RequireActive(handle);
        _positions[index] = position;
        _sizes[index] = size;
        _rotations[index] = rotation;
        _pivots[index] = pivot;
        TrackMutation(index, SpriteChangeKind2D.Transform);
    }

    internal void MutationSetPosition(int token, SpriteHandle2D handle, Vector2 value)
    {
        RequireMutationWriter(token);
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _positions[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Transform);
    }

    internal void MutationSetSize(int token, SpriteHandle2D handle, Vector2 value)
    {
        RequireMutationWriter(token);
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X <= 0f || value.Y <= 0f)
            throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _sizes[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Transform);
    }

    internal void MutationSetRotation(int token, SpriteHandle2D handle, float value)
    {
        RequireMutationWriter(token);
        if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _rotations[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Transform);
    }

    internal void MutationSetPivot(int token, SpriteHandle2D handle, Vector2 value)
    {
        RequireMutationWriter(token);
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X < -16f || value.X > 16f || value.Y < -16f || value.Y > 16f)
            throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _pivots[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Transform);
    }

    internal void MutationSetUvRect(int token, SpriteHandle2D handle, SpriteUvRect2D value)
    {
        RequireMutationWriter(token);
        value.Validate();
        var index = RequireActive(handle);
        _uvRects[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Uv);
    }

    internal void MutationSetTint(int token, SpriteHandle2D handle, ColorRgba2D value)
    {
        RequireMutationWriter(token);
        SpriteDescriptor2D.ValidateTint(value);
        var index = RequireActive(handle);
        _tints[index] = value.Clamped();
        TrackMutation(index, SpriteChangeKind2D.Color);
    }

    internal void MutationSetOpacity(int token, SpriteHandle2D handle, float value)
    {
        RequireMutationWriter(token);
        if (!float.IsFinite(value) || value < 0f || value > 1f) throw new ArgumentOutOfRangeException(nameof(value));
        var index = RequireActive(handle);
        _opacities[index] = value;
        TrackMutation(index, SpriteChangeKind2D.Color | SpriteChangeKind2D.Visibility);
    }

    internal void MutationSetLayerOrder(int token, SpriteHandle2D handle, int layer, int orderInLayer)
    {
        RequireMutationWriter(token);
        var index = RequireActive(handle);
        _layers[index] = layer;
        _orders[index] = orderInLayer;
        TrackMutation(index, SpriteChangeKind2D.Ordering);
    }

    internal void MutationSetTexture(int token, SpriteHandle2D handle, SpriteTextureHandle2D texture, int textureLayer, SpriteSampling2D sampling)
    {
        RequireMutationWriter(token);
        ValidateTextureLayer(textureLayer);
        if (!Enum.IsDefined(sampling)) throw new ArgumentOutOfRangeException(nameof(sampling));
        var index = RequireActive(handle);
        _textures[index] = texture;
        _textureLayers[index] = textureLayer;
        _samplings[index] = sampling;
        TrackMutation(index, SpriteChangeKind2D.Texture);
    }

    internal void MutationSetFlags(int token, SpriteHandle2D handle, SpriteFlags2D flags)
    {
        RequireMutationWriter(token);
        SpriteDescriptor2D.ValidateFlags(flags);
        var index = RequireActive(handle);
        _flags[index] = flags;
        TrackMutation(index, SpriteChangeKind2D.Visibility);
    }

    internal void MutationSetNode(int token, SpriteHandle2D handle, NodeHandle2D node)
    {
        RequireMutationWriter(token);
        var index = RequireActive(handle);
        _nodes[index] = node;
        TrackMutation(index, SpriteChangeKind2D.Node | SpriteChangeKind2D.Transform | SpriteChangeKind2D.Visibility);
    }

    internal void MutationSetMaterial(
        int token,
        SpriteHandle2D handle,
        SpriteBlendMode2D blendMode,
        SpriteShaderVariant2D shaderVariant,
        float alphaCutoff)
    {
        RequireMutationWriter(token);
        if (!Enum.IsDefined(blendMode)) throw new ArgumentOutOfRangeException(nameof(blendMode));
        if (!Enum.IsDefined(shaderVariant)) throw new ArgumentOutOfRangeException(nameof(shaderVariant));
        if (!float.IsFinite(alphaCutoff) || alphaCutoff < 0f || alphaCutoff > 1f) throw new ArgumentOutOfRangeException(nameof(alphaCutoff));
        var index = RequireActive(handle);
        _blendModes[index] = blendMode;
        _shaderVariants[index] = shaderVariant;
        _alphaCutoffs[index] = alphaCutoff;
        TrackMutation(index, SpriteChangeKind2D.Material);
    }

    internal void MutationSetBatchPolicy(int token, SpriteHandle2D handle, int batchGroup, SpriteBatchMode2D batchMode)
    {
        RequireMutationWriter(token);
        if (batchGroup < 0) throw new ArgumentOutOfRangeException(nameof(batchGroup));
        if (!Enum.IsDefined(batchMode)) throw new ArgumentOutOfRangeException(nameof(batchMode));
        if (batchMode == SpriteBatchMode2D.Reorderable && batchGroup == 0)
            throw new ArgumentException("Reorderable sprites require a non-zero batch group.", nameof(batchGroup));
        var index = RequireActive(handle);
        _batchGroups[index] = batchGroup;
        _batchModes[index] = batchMode;
        TrackMutation(index, SpriteChangeKind2D.Ordering);
    }

    public void EnqueueSetDescriptor(SpriteHandle2D handle, SpriteDescriptor2D descriptor)
    {
        descriptor = NormalizeDefault(descriptor);
        descriptor.Validate();
        ThrowIfDisposed();
        _commands.Enqueue(SpriteStoreCommand2D.SetDescriptor(handle, descriptor));
    }

    public void EnqueueSetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation, Vector2 pivot)
    {
        SpriteDescriptor2D.ValidateTransform(position, size, rotation, pivot);
        ThrowIfDisposed();
        _commands.Enqueue(SpriteStoreCommand2D.SetTransform(handle, position, size, rotation, pivot));
    }

    public void EnqueueSetFlags(SpriteHandle2D handle, SpriteFlags2D flags)
    {
        SpriteDescriptor2D.ValidateFlags(flags);
        ThrowIfDisposed();
        _commands.Enqueue(SpriteStoreCommand2D.SetFlags(handle, flags));
    }

    public void EnqueueSetNode(SpriteHandle2D handle, NodeHandle2D node)
    {
        ThrowIfDisposed();
        _commands.Enqueue(SpriteStoreCommand2D.SetNode(handle, node));
    }

    public void EnqueueDestroy(SpriteHandle2D handle)
    {
        ThrowIfDisposed();
        _commands.Enqueue(SpriteStoreCommand2D.Destroy(handle));
    }

    public SpriteCommandFlushResult2D FlushCommands(int maximumCommands = int.MaxValue)
    {
        EnsureOwnerThread();
        if (maximumCommands < 1) throw new ArgumentOutOfRangeException(nameof(maximumCommands));
        var applied = 0;
        var rejected = 0;
        while (applied + rejected < maximumCommands && _commands.TryDequeue(out var command))
        {
            try
            {
                switch (command.Kind)
                {
                    case SpriteStoreCommandKind2D.SetDescriptor:
                        SetDescriptor(command.Handle, command.Descriptor);
                        break;
                    case SpriteStoreCommandKind2D.SetTransform:
                        SetTransform(command.Handle, command.Position, command.Size, command.Rotation, command.Pivot);
                        break;
                    case SpriteStoreCommandKind2D.SetFlags:
                        SetFlags(command.Handle, command.Flags);
                        break;
                    case SpriteStoreCommandKind2D.SetNode:
                        SetNode(command.Handle, command.Node);
                        break;
                    case SpriteStoreCommandKind2D.Destroy:
                        Destroy(command.Handle);
                        break;
                    default:
                        throw new InvalidOperationException($"Unsupported sprite command {command.Kind}.");
                }
                applied++;
            }
            catch (Exception exception)
            {
                rejected++;
                EngineLog2D.Error("SpriteStore.Commands", $"Rejected {command.Kind} for {command.Handle}.", exception);
            }
        }
        return new SpriteCommandFlushResult2D(applied, rejected, _commands.Count);
    }

    public void SetUvRect(SpriteHandle2D handle, SpriteUvRect2D value) { EnsureOwnerThread(); value.Validate(); var index = RequireActive(handle); _uvRects[index] = value; Touch(index, SpriteChangeKind2D.Uv); }
    public void SetTint(SpriteHandle2D handle, ColorRgba2D value) { EnsureOwnerThread(); SpriteDescriptor2D.ValidateTint(value); var index = RequireActive(handle); _tints[index] = value.Clamped(); Touch(index, SpriteChangeKind2D.Color); }
    public void SetOpacity(SpriteHandle2D handle, float value) { EnsureOwnerThread(); if (!float.IsFinite(value) || value < 0f || value > 1f) throw new ArgumentOutOfRangeException(nameof(value)); var index = RequireActive(handle); _opacities[index] = value; Touch(index, SpriteChangeKind2D.Color | SpriteChangeKind2D.Visibility); }
    public void SetLayerOrder(SpriteHandle2D handle, int layer, int orderInLayer) { EnsureOwnerThread(); var index = RequireActive(handle); _layers[index] = layer; _orders[index] = orderInLayer; Touch(index, SpriteChangeKind2D.Ordering); }
    public void SetTexture(SpriteHandle2D handle, SpriteTextureHandle2D texture, SpriteSampling2D sampling)
        => SetTexture(handle, texture, 0, sampling);

    public void SetTexture(SpriteHandle2D handle, SpriteTextureHandle2D texture, int textureLayer, SpriteSampling2D sampling)
    {
        EnsureOwnerThread();
        ValidateTextureLayer(textureLayer);
        if (!Enum.IsDefined(sampling)) throw new ArgumentOutOfRangeException(nameof(sampling));
        var index = RequireActive(handle);
        _textures[index] = texture;
        _textureLayers[index] = textureLayer;
        _samplings[index] = sampling;
        Touch(index, SpriteChangeKind2D.Texture);
    }
    public void SetFlags(SpriteHandle2D handle, SpriteFlags2D flags)
    {
        EnsureOwnerThread();
        SpriteDescriptor2D.ValidateFlags(flags);
        var index = RequireActive(handle);
        _flags[index] = flags;
        Touch(index, SpriteChangeKind2D.Visibility);
    }
    public void SetNode(SpriteHandle2D handle, NodeHandle2D node) { EnsureOwnerThread(); var index = RequireActive(handle); _nodes[index] = node; Touch(index, SpriteChangeKind2D.Node | SpriteChangeKind2D.Transform | SpriteChangeKind2D.Visibility); }
    public void SetMaterial(
        SpriteHandle2D handle,
        SpriteBlendMode2D blendMode,
        SpriteShaderVariant2D shaderVariant = SpriteShaderVariant2D.Textured,
        float alphaCutoff = 0.5f)
    {
        EnsureOwnerThread();
        if (!Enum.IsDefined(blendMode)) throw new ArgumentOutOfRangeException(nameof(blendMode));
        if (!Enum.IsDefined(shaderVariant)) throw new ArgumentOutOfRangeException(nameof(shaderVariant));
        if (!float.IsFinite(alphaCutoff) || alphaCutoff < 0f || alphaCutoff > 1f) throw new ArgumentOutOfRangeException(nameof(alphaCutoff));
        var index = RequireActive(handle);
        _blendModes[index] = blendMode;
        _shaderVariants[index] = shaderVariant;
        _alphaCutoffs[index] = alphaCutoff;
        Touch(index, SpriteChangeKind2D.Material);
    }

    public void SetBatchPolicy(SpriteHandle2D handle, int batchGroup, SpriteBatchMode2D batchMode)
    {
        EnsureOwnerThread();
        if (batchGroup < 0) throw new ArgumentOutOfRangeException(nameof(batchGroup));
        if (!Enum.IsDefined(batchMode)) throw new ArgumentOutOfRangeException(nameof(batchMode));
        if (batchMode == SpriteBatchMode2D.Reorderable && batchGroup == 0)
            throw new ArgumentException("Reorderable sprites require a non-zero batch group.", nameof(batchGroup));
        var index = RequireActive(handle);
        _batchGroups[index] = batchGroup;
        _batchModes[index] = batchMode;
        Touch(index, SpriteChangeKind2D.Ordering);
    }

    internal void SetVisualMotionPacked(SpriteHandle2D handle, uint packed)
    {
        EnsureOwnerThread();
        if (packed > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(packed));
        var index = RequireActive(handle);
        if (_visualMotions[index] == packed) return;
        _visualMotions[index] = packed;
        Touch(index, SpriteChangeKind2D.VisualMotion);
    }

    internal void ValidateVisualAnimationOwner(SpriteHandle2D handle)
    {
        EnsureOwnerThread();
        RequireActive(handle);
    }

    internal void EnsureVisualAnimationOwnerThread() => EnsureOwnerThread();

    internal void NotifyVisualAnimationChanged(SpriteHandle2D handle)
    {
        EnsureOwnerThread();
        var index = RequireActive(handle);
        Touch(index, SpriteChangeKind2D.VisualAnimation);
    }

    public SpriteChangeReadResult2D ReadChangesSince(long afterVersion, Span<SpriteChangeRecord2D> destination)
    {
        EnsureOwnerThread();
        return _changeJournal.ReadSince(afterVersion, destination);
    }

    public void Destroy(SpriteHandle2D handle)
    {
        EnsureOwnerThread();
        var index = RequireActive(handle);
        var destroyedHandle = HandleFor(index);
        VisualAnimations.Detach(destroyedHandle, notifyStore: false);
        _states[index] = SlotState.Free;
        _positions[index] = default; _sizes[index] = default; _rotations[index] = 0f; _pivots[index] = default;
        _uvRects[index] = default; _tints[index] = default; _opacities[index] = 0f; _layers[index] = 0; _orders[index] = 0;
        _textures[index] = default; _textureLayers[index] = 0; _samplings[index] = default; _flags[index] = default; _nodes[index] = default; _blendModes[index] = default; _shaderVariants[index] = default; _alphaCutoffs[index] = 0f; _batchGroups[index] = 0; _batchModes[index] = default; _visualMotions[index] = 0; _sequences[index] = 0; _versions[index] = 0;
        var destroyVersion = ++_changeVersion;
        _changeJournal.Append(new SpriteChangeRecord2D(destroyVersion, destroyedHandle, SpriteChangeKind2D.Destroyed));
        _orderingChangeVersion++;
        _generations[index] = _generations[index] == uint.MaxValue ? 1u : _generations[index] + 1u;
        if (_freeCount == _freeSlots.Length) Array.Resize(ref _freeSlots, checked(_freeSlots.Length * 2));
        _freeSlots[_freeCount++] = index;
        _activeCount--;
    }

    public bool PublishSnapshot()
    {
        EnsureOwnerThread();
        if (_publicationVersion > 0 && _changeVersion == _lastPublishedChangeVersion)
        {
            _lastPublicationSucceeded = true;
            return true;
        }
        var fullDelta = _lastPublishedChangeVersion == 0;
        var delta = default(SpriteChangeReadResult2D);
        if (!fullDelta)
        {
            delta = ReadPublicationChanges(_lastPublishedChangeVersion);
            fullDelta = delta.HasGap;
        }

        bool published;
        lock (_snapshotGate)
        {
            published = _publisher.PublishFromStore(
                this,
                _publishChangesScratch.AsSpan(0, fullDelta ? 0 : delta.Count),
                fullDelta,
                _changeVersion);
            if (published)
            {
                _publicationVersion++;
                _lastPublishedChangeVersion = _changeVersion;
                Interlocked.Exchange(ref _publishedOrderingVersion, _orderingChangeVersion);
            }
            _lastPublicationSucceeded = published;
        }
        if (!published)
            EngineLog2D.Warning("SpriteStore.Snapshot", "Skipped sprite publication because all three immutable snapshot buffers are leased.");
        else
            Published?.Invoke(this, EventArgs.Empty);
        return published;
    }

    private SpriteChangeReadResult2D ReadPublicationChanges(long afterVersion)
    {
        while (true)
        {
            var read = _changeJournal.ReadSince(afterVersion, _publishChangesScratch);
            if (read.HasGap || read.Count == 0 || _publishChangesScratch[read.Count - 1].Version >= read.LatestVersion)
                return read;

            var nextLength = Math.Min(_changeJournal.Capacity, checked(_publishChangesScratch.Length * 2));
            if (nextLength <= _publishChangesScratch.Length)
                return new SpriteChangeReadResult2D(read.Count, read.LatestVersion, true);
            Array.Resize(ref _publishChangesScratch, nextLength);
        }
    }

    internal int HighWaterSlotCount => _nextUnusedSlot;

    internal bool TryCaptureSlot(int slot, out SpriteSnapshot2D snapshot)
    {
        if ((uint)slot >= (uint)_nextUnusedSlot || _states[slot] != SlotState.Active)
        {
            snapshot = default;
            return false;
        }
        snapshot = SnapshotAt(slot);
        return true;
    }

    internal SpriteChangeReadResult2D ReadChangesForPublisher(long afterVersion, Span<SpriteChangeRecord2D> destination)
        => _changeJournal.ReadSince(afterVersion, destination);

    private SpriteSnapshot2D SnapshotAt(int index) => new(
        HandleFor(index), _positions[index], _sizes[index], _rotations[index], _pivots[index], _uvRects[index],
        _tints[index], _opacities[index], _layers[index], _orders[index], _textures[index], _textureLayers[index], _samplings[index],
        _flags[index], _nodes[index], _blendModes[index], _shaderVariants[index], _alphaCutoffs[index], _batchGroups[index], _batchModes[index], _sequences[index], _versions[index])
        { VisualMotionPacked = _visualMotions[index], VisualAnimation = VisualAnimations.GetStateForSnapshot(HandleFor(index)) };

    public SpriteSnapshotLease2D AcquireSnapshot()
    {
        ThrowIfDisposed();
        lock (_snapshotGate) return _publisher.AcquireLatest();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activeMutationToken = 0;
        _mutationCount = 0;
        VisualAnimations.Dispose();
        Published = null;
    }

    private static SpriteDescriptor2D NormalizeDefault(SpriteDescriptor2D descriptor)
        => descriptor == default ? SpriteDescriptor2D.Default : descriptor;

    private SpriteDescriptor2D DescriptorAt(int index) => new(
        _positions[index], _sizes[index], _rotations[index], _pivots[index], _uvRects[index], _tints[index], _opacities[index],
        _layers[index], _orders[index], _textures[index], _textureLayers[index], _samplings[index], _flags[index], _nodes[index], _blendModes[index], _shaderVariants[index], _alphaCutoffs[index], _batchGroups[index], _batchModes[index])
        { VisualMotionPacked = _visualMotions[index] };

    private int BeginMutationBatchCore()
    {
        if (_activeMutationToken != 0)
            throw new InvalidOperationException("A SpriteMutationWriter2D is already active for this store.");
        _mutationCount = 0;
        NextMutationStamp();
        _nextMutationToken = _nextMutationToken == int.MaxValue ? 1 : _nextMutationToken + 1;
        if (_nextMutationToken == 0) _nextMutationToken = 1;
        _activeMutationToken = _nextMutationToken;
        return _activeMutationToken;
    }

    internal void CommitMutationBatch(int token)
    {
        if (_disposed || token == 0 || _activeMutationToken != token) return;
        var owner = Volatile.Read(ref _ownerThreadId);
        var current = Environment.CurrentManagedThreadId;
        if (owner == 0 || owner != current)
            throw new InvalidOperationException($"Sprite mutation batch belongs to owner thread {owner}; current thread is {current}.");

        try
        {
            for (var index = 0; index < _mutationCount; index++)
                Touch(_mutationSlots[index], _mutationKinds[index]);
        }
        finally
        {
            _mutationCount = 0;
            _activeMutationToken = 0;
        }
    }

    private void RequireMutationWriter(int token)
    {
        ThrowIfDisposed();
        if (token == 0 || _activeMutationToken != token)
            throw new ObjectDisposedException(nameof(SpriteMutationWriter2D), "The sprite mutation writer is no longer active.");
        var owner = Volatile.Read(ref _ownerThreadId);
        var current = Environment.CurrentManagedThreadId;
        if (owner == 0 || owner != current)
            throw new InvalidOperationException($"Sprite mutation requires owner thread {owner}; current thread is {current}.");
    }

    private void TrackMutation(int slot, SpriteChangeKind2D kind)
    {
        if (_mutationMarks[slot] != _mutationStamp)
        {
            _mutationMarks[slot] = _mutationStamp;
            EnsureMutationListCapacity(_mutationCount + 1);
            _mutationIndices[slot] = _mutationCount;
            _mutationSlots[_mutationCount] = slot;
            _mutationKinds[_mutationCount] = kind;
            _mutationCount++;
        }
        else
        {
            _mutationKinds[_mutationIndices[slot]] |= kind;
        }
    }

    private void NextMutationStamp()
    {
        if (_mutationStamp == int.MaxValue)
        {
            Array.Clear(_mutationMarks);
            _mutationStamp = 1;
        }
        else _mutationStamp++;
    }

    private void EnsureMutationListCapacity(int required)
    {
        if (_mutationSlots.Length >= required) return;
        var capacity = RoundCapacity(required);
        Array.Resize(ref _mutationSlots, capacity);
        Array.Resize(ref _mutationKinds, capacity);
    }

    private int AllocateSlot()
    {
        int index;
        if (_freeCount > 0) index = _freeSlots[--_freeCount];
        else
        {
            if (_nextUnusedSlot == _states.Length) Grow();
            index = _nextUnusedSlot++;
        }
        if (_generations[index] == 0) _generations[index] = 1;
        _states[index] = SlotState.Active;
        return index;
    }

    private int RequireActive(SpriteHandle2D handle)
    {
        ThrowIfDisposed();
        if (!IsAlive(handle)) throw new InvalidOperationException($"Sprite handle is stale, foreign or inactive: {handle}.");
        return handle.Index;
    }

    private SpriteHandle2D HandleFor(int index) => new(StoreId, index, _generations[index]);
    private void Touch(int index, SpriteChangeKind2D kind)
    {
        var version = ++_changeVersion;
        _versions[index] = version;
        _changeJournal.Append(new SpriteChangeRecord2D(version, HandleFor(index), kind));
        if ((kind & (SpriteChangeKind2D.Ordering | SpriteChangeKind2D.Visibility)) != 0) _orderingChangeVersion++;
    }

    private void EnsureOwnerThread(bool allowMutationBatch = false)
    {
        ThrowIfDisposed();
        var owner = Volatile.Read(ref _ownerThreadId);
        var current = Environment.CurrentManagedThreadId;
        if (owner == 0) throw new InvalidOperationException("Sprite store has no owner. Call ClaimOwnership on the simulation thread.");
        if (owner != current) throw new InvalidOperationException($"Sprite mutation requires owner thread {owner}; current thread is {current}.");
        if (!allowMutationBatch && _activeMutationToken != 0)
            throw new InvalidOperationException("Direct SpriteStore2D mutation is not allowed while SpriteMutationWriter2D is active.");
    }

    private void Grow()
    {
        var next = checked(_states.Length * 2);
        Array.Resize(ref _generations, next); Array.Resize(ref _states, next); Array.Resize(ref _positions, next); Array.Resize(ref _sizes, next);
        Array.Resize(ref _rotations, next); Array.Resize(ref _pivots, next); Array.Resize(ref _uvRects, next); Array.Resize(ref _tints, next);
        Array.Resize(ref _opacities, next); Array.Resize(ref _layers, next); Array.Resize(ref _orders, next); Array.Resize(ref _textures, next);
        Array.Resize(ref _textureLayers, next); Array.Resize(ref _samplings, next); Array.Resize(ref _flags, next); Array.Resize(ref _nodes, next); Array.Resize(ref _blendModes, next); Array.Resize(ref _shaderVariants, next); Array.Resize(ref _alphaCutoffs, next); Array.Resize(ref _batchGroups, next); Array.Resize(ref _batchModes, next); Array.Resize(ref _visualMotions, next); Array.Resize(ref _sequences, next);
        Array.Resize(ref _versions, next); Array.Resize(ref _mutationMarks, next); Array.Resize(ref _mutationIndices, next); Array.Resize(ref _freeSlots, next); VisualAnimations.EnsureSpriteCapacity(next); EnsureSnapshotCapacity(next);
    }

    private void EnsureSnapshotCapacity(int required)
    {
        if (_snapshotScratch.Length >= required) return;
        Array.Resize(ref _snapshotScratch, RoundCapacity(required));
    }

    private static int RoundCapacity(int value)
    {
        var capacity = 16;
        while (capacity < value) capacity = checked(capacity * 2);
        return capacity;
    }

    private static void ValidateTextureLayer(int textureLayer)
    {
        if ((uint)textureLayer > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(textureLayer));
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

internal enum SpriteStoreCommandKind2D : byte
{
    SetDescriptor = 1,
    SetTransform = 2,
    SetFlags = 3,
    SetNode = 4,
    Destroy = 5
}

internal readonly record struct SpriteStoreCommand2D(
    SpriteStoreCommandKind2D Kind,
    SpriteHandle2D Handle,
    SpriteDescriptor2D Descriptor,
    Vector2 Position,
    Vector2 Size,
    float Rotation,
    Vector2 Pivot,
    SpriteFlags2D Flags,
    NodeHandle2D Node)
{
    public static SpriteStoreCommand2D SetDescriptor(SpriteHandle2D handle, SpriteDescriptor2D descriptor)
        => new(SpriteStoreCommandKind2D.SetDescriptor, handle, descriptor, default, default, 0f, default, default, default);
    public static SpriteStoreCommand2D SetTransform(SpriteHandle2D handle, Vector2 position, Vector2 size, float rotation, Vector2 pivot)
        => new(SpriteStoreCommandKind2D.SetTransform, handle, default, position, size, rotation, pivot, default, default);
    public static SpriteStoreCommand2D SetFlags(SpriteHandle2D handle, SpriteFlags2D flags)
        => new(SpriteStoreCommandKind2D.SetFlags, handle, default, default, default, 0f, default, flags, default);
    public static SpriteStoreCommand2D SetNode(SpriteHandle2D handle, NodeHandle2D node)
        => new(SpriteStoreCommandKind2D.SetNode, handle, default, default, default, 0f, default, default, node);
    public static SpriteStoreCommand2D Destroy(SpriteHandle2D handle)
        => new(SpriteStoreCommandKind2D.Destroy, handle, default, default, default, 0f, default, default, default);
}

internal sealed class SpriteSnapshotBuffer2D
{
    public SpriteSnapshot2D[] Sprites = Array.Empty<SpriteSnapshot2D>();
    public int[] SlotToCompactIndex = Array.Empty<int>();
    public SpriteChangeRecord2D[] DeltaChanges = Array.Empty<SpriteChangeRecord2D>();
    public int DeltaCount;
    public bool DeltaRequiresFullRebuild;
    public int Count;
    public long PublicationVersion;
    public long ChangeVersion;
    public int Readers;

    public void EnsureSpriteCapacity(int capacity)
    {
        if (Sprites.Length >= capacity) return;
        var next = RoundCapacity(capacity);
        Array.Resize(ref Sprites, next);
    }

    public void EnsureSlotCapacity(int capacity)
    {
        if (SlotToCompactIndex.Length >= capacity) return;
        var old = SlotToCompactIndex.Length;
        Array.Resize(ref SlotToCompactIndex, RoundCapacity(capacity));
        Array.Fill(SlotToCompactIndex, -1, old, SlotToCompactIndex.Length - old);
    }

    public void EnsureDeltaCapacity(int capacity)
    {
        if (DeltaChanges.Length >= capacity) return;
        Array.Resize(ref DeltaChanges, RoundCapacity(capacity));
    }

    public bool TryGet(SpriteHandle2D handle, out SpriteSnapshot2D snapshot)
    {
        snapshot = default;
        if (!handle.IsValid || !TryGetSlot(handle.Index, out snapshot)) return false;
        return snapshot.Handle == handle;
    }

    public bool TryGetSlot(int slot, out SpriteSnapshot2D snapshot)
    {
        if ((uint)slot >= (uint)SlotToCompactIndex.Length)
        {
            snapshot = default;
            return false;
        }
        var compact = SlotToCompactIndex[slot];
        if ((uint)compact >= (uint)Count)
        {
            snapshot = default;
            return false;
        }
        snapshot = Sprites[compact];
        return snapshot.Handle.Index == slot;
    }

    public void ClearMappings()
    {
        Array.Fill(SlotToCompactIndex, -1);
        Count = 0;
    }

    private static int RoundCapacity(int capacity)
    {
        var next = 16;
        while (next < capacity) next = checked(next * 2);
        return next;
    }
}

public struct SpriteSnapshotLease2D : IDisposable
{
    private SpriteSnapshotPublisher2D? _owner;
    private readonly int _ticketIndex;
    private readonly int _ticketGeneration;

    internal SpriteSnapshotLease2D(SpriteSnapshotPublisher2D owner, int ticketIndex, int ticketGeneration)
    {
        _owner = owner;
        _ticketIndex = ticketIndex;
        _ticketGeneration = ticketGeneration;
    }

    public long PublicationVersion => Buffer.PublicationVersion;
    public long ChangeVersion => Buffer.ChangeVersion;
    public int Count => Buffer.Count;
    public bool DeltaRequiresFullRebuild => Buffer.DeltaRequiresFullRebuild;
    public ReadOnlySpan<SpriteSnapshot2D> Span { get { var buffer = Buffer; return buffer.Sprites.AsSpan(0, buffer.Count); } }
    public ReadOnlySpan<SpriteChangeRecord2D> DeltaSpan { get { var buffer = Buffer; return buffer.DeltaChanges.AsSpan(0, buffer.DeltaCount); } }

    internal bool TryGet(SpriteHandle2D handle, out SpriteSnapshot2D snapshot) => Buffer.TryGet(handle, out snapshot);
    internal bool TryGetSlot(int slot, out SpriteSnapshot2D snapshot) => Buffer.TryGetSlot(slot, out snapshot);

    internal SpriteSnapshotChangeReadResult2D ReadChangesSince(long publicationVersion, Span<SpriteSnapshotChange2D> destination)
    {
        var owner = _owner ?? throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));
        return owner.ReadChangesSince(_ticketIndex, _ticketGeneration, publicationVersion, destination);
    }

    public void Dispose()
    {
        var owner = Interlocked.Exchange(ref _owner, null);
        owner?.ReleaseLease(_ticketIndex, _ticketGeneration);
    }

    private SpriteSnapshotBuffer2D Buffer => _owner?.GetLeaseBuffer(_ticketIndex, _ticketGeneration)
        ?? throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));
}

internal sealed class SpriteSnapshotPublisher2D
{
    private sealed class LeaseTicket2D { public int Generation; public bool Active; public SpriteSnapshotBuffer2D? Buffer; }
    private readonly object _gate = new();
    private readonly SpriteSnapshotBuffer2D[] _buffers = [new(), new(), new()];
    private SpriteChangeRecord2D[] _catchUpScratch = new SpriteChangeRecord2D[65_536];
    private readonly SpriteSnapshotChange2D[] _renderChanges;
    private LeaseTicket2D[] _tickets = CreateTickets(16);
    private int _publishedIndex = -1;
    private long _publicationVersion;
    private int _renderChangeCount;
    private int _renderChangeNext;
    private long _renderChangeHistoryFloorPublicationVersion;

    public SpriteSnapshotPublisher2D(int renderChangeJournalCapacity = 262_144)
    {
        if (renderChangeJournalCapacity < 256 || renderChangeJournalCapacity > 4_194_304)
            throw new ArgumentOutOfRangeException(nameof(renderChangeJournalCapacity));
        _renderChanges = new SpriteSnapshotChange2D[renderChangeJournalCapacity];
    }

    public bool PublishFromStore(SpriteStore2D store, ReadOnlySpan<SpriteChangeRecord2D> publicationDelta, bool fullDelta, long changeVersion)
    {
        lock (_gate)
        {
            var candidate = FindWritableBuffer();
            if (candidate < 0) return false;
            var buffer = _buffers[candidate];
            buffer.EnsureSlotCapacity(store.HighWaterSlotCount);

            var requiresRebuild = buffer.ChangeVersion == 0;
            if (!requiresRebuild && buffer.ChangeVersion != changeVersion)
            {
                var read = ReadCatchUpChanges(store, buffer.ChangeVersion);
                requiresRebuild = read.HasGap;
                if (!requiresRebuild)
                    ApplyChanges(buffer, store, _catchUpScratch.AsSpan(0, read.Count));
            }

            if (requiresRebuild)
                Rebuild(buffer, store);

            buffer.EnsureDeltaCapacity(publicationDelta.Length);
            if (!publicationDelta.IsEmpty) publicationDelta.CopyTo(buffer.DeltaChanges);
            buffer.DeltaCount = publicationDelta.Length;
            buffer.DeltaRequiresFullRebuild = fullDelta;
            buffer.ChangeVersion = changeVersion;
            var publicationVersion = ++_publicationVersion;
            buffer.PublicationVersion = publicationVersion;
            Volatile.Write(ref _publishedIndex, candidate);
            AppendRenderChanges(publicationVersion, publicationDelta, fullDelta);
            return true;
        }
    }

    private SpriteChangeReadResult2D ReadCatchUpChanges(SpriteStore2D store, long afterVersion)
    {
        while (true)
        {
            var read = store.ReadChangesForPublisher(afterVersion, _catchUpScratch);
            if (read.HasGap || read.Count == 0 || _catchUpScratch[read.Count - 1].Version >= read.LatestVersion)
                return read;

            Array.Resize(ref _catchUpScratch, checked(_catchUpScratch.Length * 2));
        }
    }

    public SpriteSnapshotLease2D AcquireLatest()
    {
        lock (_gate)
        {
            var index = Volatile.Read(ref _publishedIndex);
            var buffer = index < 0 ? _buffers[0] : _buffers[index];
            if (index < 0)
            {
                buffer.Count = 0;
                buffer.PublicationVersion = 0;
                buffer.ChangeVersion = 0;
                buffer.DeltaCount = 0;
                buffer.DeltaRequiresFullRebuild = true;
            }
            var ticketIndex = FindFreeTicket();
            if (ticketIndex < 0)
            {
                var old = _tickets.Length;
                Array.Resize(ref _tickets, checked(old * 2));
                for (var i = old; i < _tickets.Length; i++) _tickets[i] = new LeaseTicket2D();
                ticketIndex = old;
            }
            var ticket = _tickets[ticketIndex];
            ticket.Generation = ticket.Generation == int.MaxValue ? 1 : ticket.Generation + 1;
            ticket.Active = true;
            ticket.Buffer = buffer;
            buffer.Readers++;
            return new SpriteSnapshotLease2D(this, ticketIndex, ticket.Generation);
        }
    }

    public SpriteSnapshotBuffer2D GetLeaseBuffer(int index, int generation)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_tickets.Length) throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));
            var ticket = _tickets[index];
            if (!ticket.Active || ticket.Generation != generation || ticket.Buffer is null) throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));
            return ticket.Buffer;
        }
    }

    internal SpriteSnapshotChangeReadResult2D ReadChangesSince(
        int ticketIndex,
        int generation,
        long publicationVersion,
        Span<SpriteSnapshotChange2D> destination)
    {
        if (publicationVersion < 0) throw new ArgumentOutOfRangeException(nameof(publicationVersion));
        lock (_gate)
        {
            if ((uint)ticketIndex >= (uint)_tickets.Length)
                throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));
            var ticket = _tickets[ticketIndex];
            if (!ticket.Active || ticket.Generation != generation || ticket.Buffer is null)
                throw new ObjectDisposedException(nameof(SpriteSnapshotLease2D));

            var latest = ticket.Buffer.PublicationVersion;
            if (publicationVersion >= latest || _renderChangeCount == 0)
            {
                var hasGap = publicationVersion < latest && publicationVersion < _renderChangeHistoryFloorPublicationVersion;
                return new SpriteSnapshotChangeReadResult2D(0, hasGap, false, latest);
            }
            if (publicationVersion < _renderChangeHistoryFloorPublicationVersion)
                return new SpriteSnapshotChangeReadResult2D(0, true, false, latest);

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
                if (written < destination.Length) destination[written++] = change;
                else truncated = true;
            }
            return new SpriteSnapshotChangeReadResult2D(written, false, truncated, latest);
        }
    }

    public void ReleaseLease(int index, int generation)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_tickets.Length) return;
            var ticket = _tickets[index];
            if (!ticket.Active || ticket.Generation != generation) return;
            var buffer = ticket.Buffer;
            ticket.Active = false; ticket.Buffer = null;
            if (buffer is not null) buffer.Readers--;
        }
    }

    private static void Rebuild(SpriteSnapshotBuffer2D buffer, SpriteStore2D store)
    {
        buffer.EnsureSlotCapacity(store.HighWaterSlotCount);
        buffer.ClearMappings();
        for (var slot = 0; slot < store.HighWaterSlotCount; slot++)
        {
            if (!store.TryCaptureSlot(slot, out var snapshot)) continue;
            buffer.EnsureSpriteCapacity(buffer.Count + 1);
            buffer.Sprites[buffer.Count] = snapshot;
            buffer.SlotToCompactIndex[slot] = buffer.Count;
            buffer.Count++;
        }
    }

    private static void ApplyChanges(SpriteSnapshotBuffer2D buffer, SpriteStore2D store, ReadOnlySpan<SpriteChangeRecord2D> changes)
    {
        for (var i = 0; i < changes.Length; i++)
        {
            var change = changes[i];
            var slot = change.Handle.Index;
            if (slot < 0) continue;
            buffer.EnsureSlotCapacity(slot + 1);
            var compact = buffer.SlotToCompactIndex[slot];

            if ((change.Kind & SpriteChangeKind2D.Destroyed) != 0)
            {
                if ((uint)compact >= (uint)buffer.Count) continue;
                var lastIndex = buffer.Count - 1;
                if (compact != lastIndex)
                {
                    var moved = buffer.Sprites[lastIndex];
                    buffer.Sprites[compact] = moved;
                    buffer.SlotToCompactIndex[moved.Handle.Index] = compact;
                }
                buffer.Sprites[lastIndex] = default;
                buffer.Count--;
                buffer.SlotToCompactIndex[slot] = -1;
                continue;
            }

            if (!store.TryCaptureSlot(slot, out var snapshot)) continue;
            if ((uint)compact < (uint)buffer.Count && buffer.Sprites[compact].Handle == snapshot.Handle)
            {
                buffer.Sprites[compact] = snapshot;
                continue;
            }

            buffer.EnsureSpriteCapacity(buffer.Count + 1);
            buffer.Sprites[buffer.Count] = snapshot;
            buffer.SlotToCompactIndex[slot] = buffer.Count;
            buffer.Count++;
        }
    }

    private void AppendRenderChanges(long publicationVersion, ReadOnlySpan<SpriteChangeRecord2D> changes, bool fullDelta)
    {
        if (fullDelta)
        {
            // This publication cannot be reconstructed from per-slot history. Readers that did not
            // already consume it must perform one real cache bootstrap; later publications resume
            // the normal incremental journal from this exact baseline.
            _renderChangeCount = 0;
            _renderChangeNext = 0;
            _renderChangeHistoryFloorPublicationVersion = publicationVersion;
            return;
        }

        for (var index = 0; index < changes.Length; index++)
        {
            var slot = changes[index].Handle.Index;
            if (slot < 0) continue;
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

            _renderChanges[_renderChangeNext] = new SpriteSnapshotChange2D(publicationVersion, slot, changes[index].Kind);
            _renderChangeNext = (_renderChangeNext + 1) % _renderChanges.Length;
        }
    }

    private int FindWritableBuffer()
    {
        var published = Volatile.Read(ref _publishedIndex);
        if (published >= 0 && _buffers[published].Readers == 0) return published;
        for (var offset = 1; offset <= _buffers.Length; offset++)
        {
            var index = published < 0 ? offset - 1 : (published + offset) % _buffers.Length;
            if (index == published) continue;
            if (_buffers[index].Readers == 0) return index;
        }
        return -1;
    }

    private int FindFreeTicket()
    {
        for (var index = 0; index < _tickets.Length; index++) if (!_tickets[index].Active) return index;
        return -1;
    }

    private static LeaseTicket2D[] CreateTickets(int count)
    {
        var result = new LeaseTicket2D[count];
        for (var i = 0; i < count; i++) result[i] = new LeaseTicket2D();
        return result;
    }
}
