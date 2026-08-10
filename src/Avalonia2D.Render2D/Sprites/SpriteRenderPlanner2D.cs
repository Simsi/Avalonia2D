using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Render2D.Picking;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Scene.Math;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Sprites;

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public readonly struct SpriteGpuInstance2D
{
    public const int SizeInBytes = 60;

    public SpriteGpuInstance2D(Matrix3x2 world, SpriteUvRect2D uv, uint packedColor, SpriteFlags2D flags, float alphaCutoff, int textureLayer, uint visualMotionPacked, int visualAnimationStateIndex = 0)
    {
        RowX0 = world.M11;
        RowX1 = world.M21;
        RowX2 = world.M31;
        RowY0 = world.M12;
        RowY1 = world.M22;
        RowY2 = world.M32;
        U0 = uv.U0;
        V0 = uv.V0;
        U1 = uv.U1;
        V1 = uv.V1;
        PackedColor = packedColor;
        Flags = (uint)flags;
        AlphaCutoff = alphaCutoff;
        if ((uint)textureLayer > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(textureLayer));
        if (visualMotionPacked > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(visualMotionPacked));
        TextureLayerAndMotion = (uint)textureLayer | (visualMotionPacked << 16);
        if (visualAnimationStateIndex < 0) throw new ArgumentOutOfRangeException(nameof(visualAnimationStateIndex));
        VisualAnimationState = checked((uint)visualAnimationStateIndex);
    }

    public readonly float RowX0;
    public readonly float RowX1;
    public readonly float RowX2;
    public readonly float RowY0;
    public readonly float RowY1;
    public readonly float RowY2;
    public readonly float U0;
    public readonly float V0;
    public readonly float U1;
    public readonly float V1;
    public readonly uint PackedColor;
    public readonly uint Flags;
    public readonly float AlphaCutoff;
    public readonly uint TextureLayerAndMotion;
    public readonly uint VisualAnimationState;
}

internal readonly record struct SpriteBatch2D(
    int Start,
    int Count,
    SpriteTextureHandle2D Texture,
    SpriteSampling2D Sampling,
    SpriteBlendMode2D BlendMode,
    SpriteShaderVariant2D ShaderVariant,
    int Layer);

/// <summary>Direct O(1) mapping from a prepared layer ordinal to its contiguous sprite batch range.</summary>
internal readonly record struct SpriteLayerBatchSpan2D(int Layer, int FirstBatch, int BatchCount);

internal readonly record struct SpriteRenderPlan2D(
    SpriteGpuInstance2D[] Instances,
    int InstanceCount,
    SpriteBatch2D[] Batches,
    int BatchCount,
    SpriteLayerBatchSpan2D[] LayerSpans,
    int LayerSpanCount,
    int SingletonBatchCount,
    int LargestBatchSize,
    int TextureTransitions,
    int FilterTransitions,
    int BlendTransitions,
    int ShaderTransitions,
    int CulledCount,
    int ReorderedCount,
    long PlanVersion,
    long StructureVersion,
    bool StructureChanged,
    int PatchedInstanceCount,
    int[] PatchIndices,
    int PatchCount,
    int SpatialCandidateCount,
    double SpatialQueryMilliseconds,
    double OrderingMilliseconds,
    int RetainedInstanceCount,
    int RenderChunkCount,
    int SubmittedRenderChunkCount,
    int ChunkTests,
    int ChunkBoundsRefitLeaves,
    int ChunkBoundsRefitNodes);

internal sealed class SpriteRenderPlanner2D
{
    private CachedSprite[] _cache = new CachedSprite[256];
    private readonly SpriteSpatialIndex2D _spatial;
    private readonly SpriteVisualMotionRegistry2D? _visualMotions;
    private readonly SpriteVisualAnimationGpuResources2D? _visualAnimations;
    private readonly int[] _radixCounts = new int[256];
    private readonly int _renderChunkTargetSize;
    private readonly float _renderChunkMaximumExtent;
    private readonly MasterOrderState _master = new();
    private bool _masterStructureDirty = true;
    private ViewState[] _views = CreateViewStates(8);
    private int[] _querySlots = new int[256];
    private int[] _changedSlots = new int[256];
    private SpriteChangeKind2D[] _changedKinds = new SpriteChangeKind2D[256];
    private SpriteSnapshotChange2D[] _spriteChangedRecords = new SpriteSnapshotChange2D[256];
    private int[] _changeMarks = new int[256];
    private int[] _changeIndices = new int[256];
    private int _changeStamp;
    private int _changedCount;
    private int _renderableCount;
    private int _nodeAttachedCount;
    private long _appliedSpritePublicationVersion = -1;
    private long _appliedWorldPublicationVersion = -1;
    private long _previousAppliedSpritePublicationVersion = -1;
    private long _previousAppliedWorldPublicationVersion = -1;
    private long _currentWorldPublicationVersion = -1;
    private bool _worldChangesPending;
    private int _lastWorldLookupSlotCount;
    private bool _lastWorldLookupFullScan;
    private int _lastSpriteChangeRecordCount;
    private int _lastSpriteChangedSlotCount;
    private int _lastSpriteSkippedPublications;
    private bool _lastSpriteHistoryGap;
    private bool _lastSpriteFullRebuild;

    private Matrix3x2[] _worldMatrices = new Matrix3x2[256];
    private uint[] _worldIds = new uint[256];
    private uint[] _worldGenerations = new uint[256];
    private long[] _worldVersions = new long[256];
    private bool[] _worldEnabled = new bool[256];
    private int[] _worldSeenStamps = new int[256];
    private bool[] _worldTouchedFlags = new bool[256];
    private int _worldSeenStamp;
    private int[] _touchedWorldSlots = new int[256];
    private int[] _nextTouchedWorldSlots = new int[256];
    private int _touchedWorldCount;
    private int[] _worldDirtySpriteSlots = new int[256];
    private int _worldDirtySpriteCount;
    private int[] _worldChangedSlots = new int[256];

    private int[] _nodeHeadBySlot = CreateMinusOne(256);
    private int[] _spriteNodeNext = CreateMinusOne(256);
    private int[] _spriteNodePrevious = CreateMinusOne(256);

    public SpriteRenderPlanner2D(
        float fineCellSize = 64f,
        float coarseCellSize = 512f,
        int maximumFineCellsPerSprite = 16,
        int maximumCoarseCellsPerSprite = 64,
        int renderChunkTargetSize = 256,
        float renderChunkMaximumExtent = 1024f)
        : this(null, null, fineCellSize, coarseCellSize, maximumFineCellsPerSprite, maximumCoarseCellsPerSprite, renderChunkTargetSize, renderChunkMaximumExtent)
    {
    }

    internal SpriteRenderPlanner2D(
        SpriteVisualMotionRegistry2D? visualMotions,
        SpriteVisualAnimationGpuResources2D? visualAnimations,
        float fineCellSize = 64f,
        float coarseCellSize = 512f,
        int maximumFineCellsPerSprite = 16,
        int maximumCoarseCellsPerSprite = 64,
        int renderChunkTargetSize = 256,
        float renderChunkMaximumExtent = 1024f)
    {
        _visualMotions = visualMotions;
        _visualAnimations = visualAnimations;
        if (renderChunkTargetSize < 16 || renderChunkTargetSize > 4096) throw new ArgumentOutOfRangeException(nameof(renderChunkTargetSize));
        if (!float.IsFinite(renderChunkMaximumExtent) || renderChunkMaximumExtent <= 0f)
            throw new ArgumentOutOfRangeException(nameof(renderChunkMaximumExtent));
        _spatial = new SpriteSpatialIndex2D(fineCellSize, coarseCellSize, maximumFineCellsPerSprite, maximumCoarseCellsPerSprite);
        _renderChunkTargetSize = renderChunkTargetSize;
        _renderChunkMaximumExtent = renderChunkMaximumExtent;
    }

    public int LastWorldLookupSlotCount => _lastWorldLookupSlotCount;
    public bool LastWorldLookupFullScan => _lastWorldLookupFullScan;
    public int SpatialFineCellCount => _spatial.FineCellCount;
    public int SpatialCoarseCellCount => _spatial.CoarseCellCount;
    public int SpatialLargeObjectCount => _spatial.LargeObjectCount;
    public int LastSpriteChangeRecordCount => _lastSpriteChangeRecordCount;
    public int LastSpriteChangedSlotCount => _lastSpriteChangedSlotCount;
    public int LastSpriteSkippedPublications => _lastSpriteSkippedPublications;
    public bool LastSpriteHistoryGap => _lastSpriteHistoryGap;
    public bool LastSpriteFullRebuild => _lastSpriteFullRebuild;

    public void BeginFrame(in WorldSnapshotLease2D world)
    {
        var worldPublicationVersion = world.PublicationVersion;
        _lastWorldLookupSlotCount = 0;
        _lastWorldLookupFullScan = false;
        if (_currentWorldPublicationVersion == worldPublicationVersion) return;
        _worldDirtySpriteCount = 0;

        if (_currentWorldPublicationVersion < 0 || worldPublicationVersion < _currentWorldPublicationVersion)
        {
            RebuildWorldLookup(world.Span);
            _lastWorldLookupSlotCount = world.Count;
            _lastWorldLookupFullScan = true;
        }
        else
        {
            var read = ReadWorldChangedSlots(in world);
            if (read.HasGap)
            {
                RebuildWorldLookup(world.Span);
                _lastWorldLookupSlotCount = world.Count;
                _lastWorldLookupFullScan = true;
            }
            else
            {
                _lastWorldLookupSlotCount = ApplyWorldChangedSlots(in world, _worldChangedSlots.AsSpan(0, read.Count));
            }
        }

        _currentWorldPublicationVersion = worldPublicationVersion;
        _worldChangesPending = _appliedWorldPublicationVersion >= 0 &&
                               _appliedWorldPublicationVersion != worldPublicationVersion &&
                               _worldDirtySpriteCount > 0;
    }

    // Synthetic/test entry point. Production rendering uses the immutable lease overload above so
    // world publications can be consumed as K-sized slot deltas instead of rescanning all nodes.
    public void BeginFrame(ReadOnlySpan<NodeSnapshot2D> nodes, long worldPublicationVersion)
    {
        _lastWorldLookupSlotCount = 0;
        _lastWorldLookupFullScan = false;
        if (_currentWorldPublicationVersion == worldPublicationVersion) return;
        _worldDirtySpriteCount = 0;
        RebuildWorldLookup(nodes);
        _lastWorldLookupSlotCount = nodes.Length;
        _lastWorldLookupFullScan = true;
        _currentWorldPublicationVersion = worldPublicationVersion;
        _worldChangesPending = _appliedWorldPublicationVersion >= 0 &&
                               _appliedWorldPublicationVersion != worldPublicationVersion &&
                               _worldDirtySpriteCount > 0;
    }

    public void BeginFrame(ReadOnlySpan<NodeSnapshot2D> nodes)
        => BeginFrame(nodes, unchecked(_currentWorldPublicationVersion + 1));

    public void ApplySnapshot(in SpriteSnapshotLease2D snapshot)
    {
        _lastSpriteChangeRecordCount = 0;
        _lastSpriteChangedSlotCount = 0;
        _lastSpriteSkippedPublications = 0;
        _lastSpriteHistoryGap = false;
        _lastSpriteFullRebuild = false;

        var spriteChanged = snapshot.PublicationVersion != _appliedSpritePublicationVersion;
        if (!_worldChangesPending && !spriteChanged) return;

        _previousAppliedSpritePublicationVersion = _appliedSpritePublicationVersion;
        _previousAppliedWorldPublicationVersion = _appliedWorldPublicationVersion;

        var fullRebuild = _appliedSpritePublicationVersion < 0 || snapshot.PublicationVersion < _appliedSpritePublicationVersion;
        if (!fullRebuild)
        {
            BeginIncrementalChanges();
            ApplyPendingWorldChanges();
            if (spriteChanged)
            {
                var read = ReadSpriteChanges(in snapshot);
                _lastSpriteChangeRecordCount = read.Count;
                var skippedPublications = Math.Max(0L, snapshot.PublicationVersion - _appliedSpritePublicationVersion - 1L);
                _lastSpriteSkippedPublications = (int)Math.Min(int.MaxValue, skippedPublications);
                if (read.HasGap)
                {
                    _lastSpriteHistoryGap = true;
                    fullRebuild = true;
                }
                else
                {
                    CollectSpriteChanges(_spriteChangedRecords.AsSpan(0, read.Count));
                }
            }
        }

        if (fullRebuild)
        {
            FullRebuild(snapshot.Span);
            _changedCount = 0;
            _lastSpriteFullRebuild = true;
        }
        else
        {
            ApplyCollectedChanges(in snapshot);
            _lastSpriteChangedSlotCount = _changedCount;
        }

        _appliedSpritePublicationVersion = snapshot.PublicationVersion;
        _appliedWorldPublicationVersion = _currentWorldPublicationVersion;
        _worldChangesPending = false;
        _worldDirtySpriteCount = 0;
    }

    public SpriteRenderPlan2D BuildView(
        int viewSlot,
        in CameraView2D cameraView,
        SpriteTextureHandle2D defaultTexture = default)
    {
        EnsureViewCapacity(viewSlot + 1);
        var masterUpdated = EnsureMasterOrder(defaultTexture);
        var view = _views[viewSlot];
        var cullBounds = ComputeWorldCullBounds(cameraView);
        var masterStructureChangedForView =
            !view.Valid ||
            view.MasterStructureVersion != _master.StructureVersion;

        if (view.Valid &&
            view.MasterViewVersion == _master.ViewVersion &&
            view.CameraVersion == cameraView.CameraVersion &&
            view.CullBounds == cullBounds &&
            view.DefaultTexture == defaultTexture)
        {
            // Instance-only K updates (color/UV or a transform whose chunk root did not move) do not
            // invalidate camera visibility/batch spans. Deliver the retained GPU patches while reusing
            // the previously prepared chunk visibility and direct layer spans verbatim.
            var cachedPatches = masterUpdated.PlanChanged && _master.PatchCount > 0 ? _master.PatchCount : 0;
            return CreateChunkedPlan(
                view,
                structureChanged: false,
                patchedCount: cachedPatches,
                patchCount: cachedPatches,
                spatialMilliseconds: 0d,
                orderingMilliseconds: 0d);
        }

        var cullStart = Stopwatch.GetTimestamp();
        view.BatchCount = 0;
        view.TextureTransitions = 0;
        view.FilterTransitions = 0;
        view.BlendTransitions = 0;
        view.ShaderTransitions = 0;
        view.Count = 0;
        view.VisibleChunkCount = 0;
        view.ChunkTests = 0;
        view.SingletonBatchCount = 0;
        view.LargestBatchSize = 0;
        AppendVisibleChunksFromHierarchy(view, cullBounds);
        RebuildLayerBatchSpans(view);

        view.CulledCount = Math.Max(0, _master.Count - view.Count);
        view.LastSpatialCandidates = view.Count;
        view.LastSpatialQueryMilliseconds = ElapsedMilliseconds(cullStart);
        view.LastOrderingMilliseconds = masterUpdated.StructureRebuilt ? _master.LastOrderingMilliseconds : 0d;
        view.ReorderedCount = _master.ReorderedCount;
        view.SpritePublicationVersion = _appliedSpritePublicationVersion;
        view.WorldPublicationVersion = _appliedWorldPublicationVersion;
        view.CameraVersion = cameraView.CameraVersion;
        view.CullBounds = cullBounds;
        view.DefaultTexture = defaultTexture;
        view.MasterViewVersion = _master.ViewVersion;
        view.MasterStructureVersion = _master.StructureVersion;
        view.Valid = true;
        view.PlanVersion++;

        // Patch delivery updates the one shared retained master GPU mirror and is therefore
        // independent from this view's local chunk/camera cache validity. If a newly-created or
        // invalidated view is the first view built after a K-sized master mutation, suppressing
        // patches here would permanently leave the shared GPU mirror stale.
        var deliverPatches = masterUpdated.PlanChanged && _master.PatchCount > 0;
        return CreateChunkedPlan(
            view,
            masterStructureChangedForView,
            deliverPatches ? _master.PatchCount : 0,
            deliverPatches ? _master.PatchCount : 0,
            view.LastSpatialQueryMilliseconds,
            view.LastOrderingMilliseconds);
    }

    public bool TryPickWorldPoint(int viewSlot, Vector2 worldPoint, ISpriteAlphaHitTest2D? alphaHitTest, out SpritePickHit2D hit)
    {
        if (!float.IsFinite(worldPoint.X) || !float.IsFinite(worldPoint.Y)) throw new ArgumentOutOfRangeException(nameof(worldPoint));
        if ((uint)viewSlot >= (uint)_views.Length || !_views[viewSlot].Valid || !_master.Valid)
        {
            hit = default;
            return false;
        }

        var view = _views[viewSlot];
        if (!view.CullBounds.Contains(worldPoint))
        {
            hit = default;
            return false;
        }

        var query = new RectF2D(worldPoint.X, worldPoint.Y, 0.0001f, 0.0001f);
        var count = _spatial.Query(query, ref _querySlots);
        var bestDrawIndex = -1;
        SpritePickHit2D best = default;
        for (var i = 0; i < count; i++)
        {
            var slot = _querySlots[i];
            if ((uint)slot >= (uint)_cache.Length || (uint)slot >= (uint)_master.OutputIndexBySlot.Length) continue;
            var drawIndex = _master.OutputIndexBySlot[slot];
            if (drawIndex <= bestDrawIndex) continue;
            ref readonly var cached = ref _cache[slot];
            if (!cached.Active || !cached.Renderable || !cached.Bounds.Contains(worldPoint)) continue;
            var instance = cached.Instance;
            var world = new Matrix3x2(instance.RowX0, instance.RowY0, instance.RowX1, instance.RowY1, instance.RowX2, instance.RowY2);
            if (!Matrix3x2.Invert(world, out var inverse)) continue;
            var local = Vector2.Transform(worldPoint, inverse);
            if (local.X < 0f || local.X > 1f || local.Y < 0f || local.Y > 1f) continue;
            if ((cached.Flags & SpriteFlags2D.FlipX) != 0) local.X = 1f - local.X;
            if ((cached.Flags & SpriteFlags2D.FlipY) != 0) local.Y = 1f - local.Y;
            if (alphaHitTest is not null && !alphaHitTest.HitTest(cached.Handle, local)) continue;
            var textureUv = new Vector2(
                cached.UvRect.U0 + (cached.UvRect.U1 - cached.UvRect.U0) * local.X,
                cached.UvRect.V0 + (cached.UvRect.V1 - cached.UvRect.V0) * local.Y);
            bestDrawIndex = drawIndex;
            best = new SpritePickHit2D(cached.Handle, worldPoint, local, textureUv, drawIndex, cached.Layer, cached.Order);
        }
        hit = best;
        return bestDrawIndex >= 0;
    }

    private MasterUpdateResult EnsureMasterOrder(SpriteTextureHandle2D defaultTexture)
    {
        var publicationChanged =
            _master.SpritePublicationVersion != _appliedSpritePublicationVersion ||
            _master.WorldPublicationVersion != _appliedWorldPublicationVersion;

        if (!_master.Valid || _masterStructureDirty || _master.DefaultTexture != defaultTexture)
        {
            RebuildMasterOrder(defaultTexture);
            return new MasterUpdateResult(true, true);
        }

        if (!publicationChanged)
        {
            _master.LastBoundsRefitLeaves = 0;
            _master.LastBoundsRefitNodes = 0;
            return default;
        }

        var planChanged = PatchMasterOrder(defaultTexture);
        _master.SpritePublicationVersion = _appliedSpritePublicationVersion;
        _master.WorldPublicationVersion = _appliedWorldPublicationVersion;
        return new MasterUpdateResult(planChanged, false);
    }

    private void RebuildMasterOrder(SpriteTextureHandle2D defaultTexture)
    {
        var orderingStart = Stopwatch.GetTimestamp();
        for (var index = 0; index < _master.Count; index++)
        {
            var oldSlot = _master.Slots[index];
            if ((uint)oldSlot < (uint)_master.OutputIndexBySlot.Length)
                _master.OutputIndexBySlot[oldSlot] = -1;
        }

        _master.EnsureCapacity(Math.Max(1, _renderableCount));
        var count = 0;
        for (var slot = 0; slot < _cache.Length; slot++)
        {
            ref readonly var cached = ref _cache[slot];
            if (!cached.Active || !cached.Renderable) continue;
            _master.Slots[count++] = slot;
        }

        if (count > 1) RadixSortStrictOrder(_master.Slots, _master.SortScratch, count);
        _master.EnsureEntryCapacity(count);
        for (var index = 0; index < count; index++)
        {
            var slot = _master.Slots[index];
            ref readonly var cached = ref _cache[slot];
            _master.Entries[index] = new SortEntry(
                slot,
                cached.Layer,
                cached.Order,
                cached.StableSequence,
                cached.BatchGroup,
                cached.BatchMode,
                cached.Texture.IsValid ? cached.Texture : defaultTexture,
                cached.Sampling,
                cached.BlendMode,
                cached.ShaderVariant);
        }

        _master.ReorderedCount = ReorderExplicitGroups(_master, count);
        for (var output = 0; output < count; output++)
        {
            var slot = _master.Entries[output].Slot;
            ref readonly var cached = ref _cache[slot];
            _master.Slots[output] = slot;
            _master.OutputIndexBySlot[slot] = output;
            _master.Instances[output] = cached.Instance;
            _master.Textures[output] = cached.Texture.IsValid ? cached.Texture : defaultTexture;
            _master.Samplings[output] = cached.Sampling;
            _master.BlendModes[output] = cached.BlendMode;
            _master.ShaderVariants[output] = cached.ShaderVariant;
            _master.Layers[output] = cached.Layer;
        }

        _master.Count = count;
        _master.PatchCount = 0;
        RepartitionMasterChunks();
        _master.SpritePublicationVersion = _appliedSpritePublicationVersion;
        _master.WorldPublicationVersion = _appliedWorldPublicationVersion;
        _master.DefaultTexture = defaultTexture;
        _master.StructureVersion++;
        _master.ViewVersion++;
        _master.PlanVersion++;
        _master.Valid = true;
        _master.LastOrderingMilliseconds = ElapsedMilliseconds(orderingStart);
        _masterStructureDirty = false;

        foreach (var view in _views) view.Valid = false;
    }

    private bool PatchMasterOrder(SpriteTextureHandle2D defaultTexture)
    {
        const SpriteChangeKind2D instanceDataChanges =
            SpriteChangeKind2D.Transform |
            SpriteChangeKind2D.Color |
            SpriteChangeKind2D.Uv |
            SpriteChangeKind2D.Visibility |
            SpriteChangeKind2D.Node |
            SpriteChangeKind2D.Texture |
            SpriteChangeKind2D.Material |
            SpriteChangeKind2D.VisualMotion |
            SpriteChangeKind2D.VisualAnimation;

        _master.PatchCount = 0;
        _master.LastBoundsRefitLeaves = 0;
        _master.LastBoundsRefitNodes = 0;
        var chunkStamp = _master.NextChunkDirtyStamp();
        var dirtyChunkCount = 0;
        var planChanged = false;
        var viewLayoutChanged = false;

        for (var index = 0; index < _changedCount; index++)
        {
            var slot = _changedSlots[index];
            if ((uint)slot >= (uint)_master.OutputIndexBySlot.Length) continue;
            var output = _master.OutputIndexBySlot[slot];
            if (output < 0 || output >= _master.Count) continue;

            ref readonly var cached = ref _cache[slot];
            var kind = _changedKinds[index];
            if ((kind & instanceDataChanges) != 0)
            {
                _master.Instances[output] = cached.Instance;
                _master.EnsurePatchCapacity(_master.PatchCount + 1);
                _master.PatchIndices[_master.PatchCount++] = output;
                planChanged = true;
            }

            var chunkIndex = _master.ChunkIndexByOutput[output];
            if ((uint)chunkIndex >= (uint)_master.ChunkCount) continue;

            var dirtyFlags = ChunkDirtyFlags.None;
            if ((kind & (SpriteChangeKind2D.Transform | SpriteChangeKind2D.Node | SpriteChangeKind2D.VisualMotion | SpriteChangeKind2D.VisualAnimation)) != 0)
            {
                // Stage 11.4: every retained chunk owns a flat aggregate-bounds tree. Updating one moving
                // sprite rewrites one leaf and O(log C) ancestors, so the chunk root can shrink as well as
                // expand without rescanning C sprites. The outer chunk hierarchy is refit once per dirty
                // chunk below; camera-only frames remain free of per-sprite CPU culling.
                if (RefitChunkBoundsLeaf(chunkIndex, output, cached.Bounds))
                    dirtyFlags |= ChunkDirtyFlags.Hierarchy;
            }
            if ((kind & (SpriteChangeKind2D.Texture | SpriteChangeKind2D.Material)) != 0)
            {
                var texture = cached.Texture.IsValid ? cached.Texture : defaultTexture;
                var batchSignatureChanged =
                    _master.Textures[output] != texture ||
                    _master.Samplings[output] != cached.Sampling ||
                    _master.BlendModes[output] != cached.BlendMode ||
                    _master.ShaderVariants[output] != cached.ShaderVariant ||
                    _master.Layers[output] != cached.Layer;
                _master.Textures[output] = texture;
                _master.Samplings[output] = cached.Sampling;
                _master.BlendModes[output] = cached.BlendMode;
                _master.ShaderVariants[output] = cached.ShaderVariant;
                _master.Layers[output] = cached.Layer;
                if (batchSignatureChanged) dirtyFlags |= ChunkDirtyFlags.Batches;
                planChanged = true;
            }

            if (dirtyFlags == ChunkDirtyFlags.None) continue;
            if (_master.ChunkDirtyMarks[chunkIndex] != chunkStamp)
            {
                _master.ChunkDirtyMarks[chunkIndex] = chunkStamp;
                _master.ChunkDirtyKinds[chunkIndex] = dirtyFlags;
                _master.EnsureDirtyChunkCapacity(dirtyChunkCount + 1);
                _master.DirtyChunks[dirtyChunkCount++] = chunkIndex;
            }
            else
            {
                _master.ChunkDirtyKinds[chunkIndex] |= dirtyFlags;
            }
        }

        for (var index = 0; index < dirtyChunkCount; index++)
        {
            var chunkIndex = _master.DirtyChunks[index];
            var flags = _master.ChunkDirtyKinds[chunkIndex];
            if ((flags & ChunkDirtyFlags.Batches) != 0)
            {
                RebuildChunkBatches(chunkIndex);
                viewLayoutChanged = true;
            }
            if ((flags & ChunkDirtyFlags.Hierarchy) != 0)
            {
                UpdateChunkHierarchyLeaf(chunkIndex);
                viewLayoutChanged = true;
            }
        }

        if (viewLayoutChanged) _master.ViewVersion++;
        if (planChanged) _master.PlanVersion++;
        return planChanged;
    }

    private void RepartitionMasterChunks()
    {
        var chunkCount = 0;
        var boundsTreeCursor = 0;
        var output = 0;
        while (output < _master.Count)
        {
            var start = output;
            var slot = _master.Slots[output];
            var bounds = _cache[slot].Bounds;
            output++;

            while (output < _master.Count && output - start < _renderChunkTargetSize)
            {
                var nextBounds = _cache[_master.Slots[output]].Bounds;
                var combined = Union(bounds, nextBounds);
                if ((combined.Width > _renderChunkMaximumExtent || combined.Height > _renderChunkMaximumExtent) &&
                    output > start)
                    break;
                bounds = combined;
                output++;
            }

            _master.EnsureChunkCapacity(chunkCount + 1);
            var chunk = _master.Chunks[chunkCount];
            chunk.Start = start;
            chunk.Count = output - start;
            for (var item = start; item < output; item++) _master.ChunkIndexByOutput[item] = chunkCount;
            RebuildChunkBoundsTree(chunkCount, ref boundsTreeCursor);
            RebuildChunkBatches(chunkCount);
            chunkCount++;
        }

        for (var chunkIndex = chunkCount; chunkIndex < _master.ChunkCount; chunkIndex++)
            _master.Chunks[chunkIndex].Reset();
        _master.ChunkCount = chunkCount;
        _master.ChunkBoundsTreeUsed = boundsTreeCursor;
        _master.LastBoundsRefitLeaves = 0;
        _master.LastBoundsRefitNodes = 0;
        _master.EnsureChunkDirtyCapacity(chunkCount);
        RebuildChunkHierarchy();
    }

    private void RebuildChunkHierarchy()
    {
        _master.EnsureChunkHierarchyCapacity(_master.ChunkCount);
        Array.Clear(_master.ChunkTreeOccupied);
        if (_master.ChunkCount == 0) return;

        var leafBase = _master.ChunkTreeLeafBase;
        for (var chunkIndex = 0; chunkIndex < _master.ChunkCount; chunkIndex++)
        {
            var node = leafBase + chunkIndex;
            _master.ChunkTreeBounds[node] = _master.Chunks[chunkIndex].Bounds;
            _master.ChunkTreeOccupied[node] = 1;
        }

        for (var node = leafBase - 1; node >= 1; node--)
            RebuildChunkHierarchyNode(node);
    }

    private void RebuildChunkHierarchyNode(int node)
    {
        var left = node << 1;
        var right = left + 1;
        var leftOccupied = _master.ChunkTreeOccupied[left] != 0;
        var rightOccupied = _master.ChunkTreeOccupied[right] != 0;
        if (!leftOccupied && !rightOccupied)
        {
            _master.ChunkTreeOccupied[node] = 0;
            _master.ChunkTreeBounds[node] = default;
            return;
        }

        _master.ChunkTreeOccupied[node] = 1;
        _master.ChunkTreeBounds[node] = leftOccupied && rightOccupied
            ? Union(_master.ChunkTreeBounds[left], _master.ChunkTreeBounds[right])
            : leftOccupied ? _master.ChunkTreeBounds[left] : _master.ChunkTreeBounds[right];
    }

    private void UpdateChunkHierarchyLeaf(int chunkIndex)
    {
        if (_master.ChunkCount == 0) return;
        var node = _master.ChunkTreeLeafBase + chunkIndex;
        _master.ChunkTreeBounds[node] = _master.Chunks[chunkIndex].Bounds;
        _master.ChunkTreeOccupied[node] = 1;
        node >>= 1;
        while (node >= 1)
        {
            var previousOccupied = _master.ChunkTreeOccupied[node];
            var previousBounds = _master.ChunkTreeBounds[node];
            RebuildChunkHierarchyNode(node);
            if (_master.ChunkTreeOccupied[node] == previousOccupied && _master.ChunkTreeBounds[node] == previousBounds)
                break;
            node >>= 1;
        }
    }

    private void AppendVisibleChunksFromHierarchy(ViewState view, in RectF2D cullBounds)
    {
        if (_master.ChunkCount == 0 || _master.ChunkTreeOccupied[1] == 0) return;
        view.EnsureChunkTraversalCapacity(1);
        var stackCount = 1;
        view.ChunkTraversalStack[0] = 1;
        var leafBase = _master.ChunkTreeLeafBase;

        while (stackCount > 0)
        {
            var node = view.ChunkTraversalStack[--stackCount];
            if (_master.ChunkTreeOccupied[node] == 0) continue;
            view.ChunkTests++;
            if (!Intersects(_master.ChunkTreeBounds[node], cullBounds)) continue;

            if (node >= leafBase)
            {
                var chunkIndex = node - leafBase;
                if ((uint)chunkIndex < (uint)_master.ChunkCount)
                    AppendVisibleChunk(view, chunkIndex);
                continue;
            }

            view.EnsureChunkTraversalCapacity(stackCount + 2);
            // Right is pushed first so the left/order-earlier subtree is consumed first.
            view.ChunkTraversalStack[stackCount++] = (node << 1) + 1;
            view.ChunkTraversalStack[stackCount++] = node << 1;
        }
    }

    private void AppendVisibleChunk(ViewState view, int chunkIndex)
    {
        var chunk = _master.Chunks[chunkIndex];
        if (chunk.Count <= 0) return;
        view.VisibleChunkCount++;
        view.Count = checked(view.Count + chunk.Count);
        for (var batchIndex = 0; batchIndex < chunk.BatchCount; batchIndex++)
            AppendVisibleBatch(view, chunk.Batches[batchIndex]);
    }

    private void RebuildChunkBoundsTree(int chunkIndex, ref int treeCursor)
    {
        var chunk = _master.Chunks[chunkIndex];
        if (chunk.Count <= 0)
        {
            chunk.Bounds = default;
            chunk.BoundsTreeOffset = 0;
            chunk.BoundsTreeLeafBase = 0;
            return;
        }

        var leafBase = 1;
        while (leafBase < chunk.Count) leafBase = checked(leafBase * 2);
        var nodeCount = checked(leafBase * 2);
        var offset = treeCursor;
        treeCursor = checked(treeCursor + nodeCount);
        _master.EnsureChunkBoundsTreeCapacity(treeCursor);
        chunk.BoundsTreeOffset = offset;
        chunk.BoundsTreeLeafBase = leafBase;

        Array.Clear(_master.ChunkItemBoundsTree, offset, nodeCount);
        Array.Clear(_master.ChunkItemBoundsOccupied, offset, nodeCount);
        for (var local = 0; local < chunk.Count; local++)
        {
            var node = offset + leafBase + local;
            _master.ChunkItemBoundsTree[node] = _cache[_master.Slots[chunk.Start + local]].Bounds;
            _master.ChunkItemBoundsOccupied[node] = 1;
        }
        for (var localNode = leafBase - 1; localNode >= 1; localNode--)
            RebuildChunkBoundsNode(offset, localNode);

        chunk.Bounds = _master.ChunkItemBoundsTree[offset + 1];
    }

    private bool RefitChunkBoundsLeaf(int chunkIndex, int outputIndex, in RectF2D bounds)
    {
        var chunk = _master.Chunks[chunkIndex];
        var local = outputIndex - chunk.Start;
        if ((uint)local >= (uint)chunk.Count || chunk.BoundsTreeLeafBase <= 0)
            throw new InvalidOperationException("Retained chunk bounds tree is inconsistent with the master output mapping.");

        var offset = chunk.BoundsTreeOffset;
        var node = chunk.BoundsTreeLeafBase + local;
        var absolute = offset + node;
        if (_master.ChunkItemBoundsTree[absolute] == bounds) return false;
        var previousRoot = chunk.Bounds;
        _master.ChunkItemBoundsTree[absolute] = bounds;
        _master.ChunkItemBoundsOccupied[absolute] = 1;
        _master.LastBoundsRefitLeaves++;

        node >>= 1;
        while (node >= 1)
        {
            var absoluteNode = offset + node;
            var previousOccupied = _master.ChunkItemBoundsOccupied[absoluteNode];
            var previousBounds = _master.ChunkItemBoundsTree[absoluteNode];
            RebuildChunkBoundsNode(offset, node);
            _master.LastBoundsRefitNodes++;
            if (_master.ChunkItemBoundsOccupied[absoluteNode] == previousOccupied &&
                _master.ChunkItemBoundsTree[absoluteNode] == previousBounds)
                break;
            node >>= 1;
        }
        chunk.Bounds = _master.ChunkItemBoundsTree[offset + 1];
        return chunk.Bounds != previousRoot;
    }

    private void RebuildChunkBoundsNode(int offset, int localNode)
    {
        var left = offset + (localNode << 1);
        var right = left + 1;
        var target = offset + localNode;
        var leftOccupied = _master.ChunkItemBoundsOccupied[left] != 0;
        var rightOccupied = _master.ChunkItemBoundsOccupied[right] != 0;
        if (!leftOccupied && !rightOccupied)
        {
            _master.ChunkItemBoundsOccupied[target] = 0;
            _master.ChunkItemBoundsTree[target] = default;
            return;
        }
        _master.ChunkItemBoundsOccupied[target] = 1;
        _master.ChunkItemBoundsTree[target] = leftOccupied && rightOccupied
            ? Union(_master.ChunkItemBoundsTree[left], _master.ChunkItemBoundsTree[right])
            : leftOccupied ? _master.ChunkItemBoundsTree[left] : _master.ChunkItemBoundsTree[right];
    }

    private void RebuildChunkBatches(int chunkIndex)
    {
        var chunk = _master.Chunks[chunkIndex];
        chunk.BatchCount = 0;
        if (chunk.Count <= 0) return;

        var start = chunk.Start;
        var end = start + chunk.Count;
        var batchStart = start;
        var previousTexture = _master.Textures[start];
        var previousSampling = _master.Samplings[start];
        var previousBlend = _master.BlendModes[start];
        var previousShader = _master.ShaderVariants[start];
        var previousLayer = _master.Layers[start];

        for (var output = start + 1; output < end; output++)
        {
            var texture = _master.Textures[output];
            var sampling = _master.Samplings[output];
            var blend = _master.BlendModes[output];
            var shader = _master.ShaderVariants[output];
            var layer = _master.Layers[output];
            if (texture == previousTexture && sampling == previousSampling && blend == previousBlend && shader == previousShader && layer == previousLayer) continue;

            chunk.EnsureBatchCapacity(chunk.BatchCount + 1);
            chunk.Batches[chunk.BatchCount++] = new SpriteBatch2D(
                batchStart,
                output - batchStart,
                previousTexture,
                previousSampling,
                previousBlend,
                previousShader,
                previousLayer);
            batchStart = output;
            previousTexture = texture;
            previousSampling = sampling;
            previousBlend = blend;
            previousShader = shader;
            previousLayer = layer;
        }

        chunk.EnsureBatchCapacity(chunk.BatchCount + 1);
        chunk.Batches[chunk.BatchCount++] = new SpriteBatch2D(
            batchStart,
            end - batchStart,
            previousTexture,
            previousSampling,
            previousBlend,
            previousShader,
            previousLayer);
    }

    private static void AppendVisibleBatch(ViewState view, in SpriteBatch2D batch)
    {
        if (batch.Count <= 0) return;
        if (view.BatchCount > 0)
        {
            ref var previous = ref view.Batches[view.BatchCount - 1];
            if (previous.Start + previous.Count == batch.Start &&
                previous.Texture == batch.Texture &&
                previous.Sampling == batch.Sampling &&
                previous.BlendMode == batch.BlendMode &&
                previous.ShaderVariant == batch.ShaderVariant &&
                previous.Layer == batch.Layer)
            {
                previous = previous with { Count = previous.Count + batch.Count };
                return;
            }

            if (previous.Texture != batch.Texture) view.TextureTransitions++;
            if (previous.Sampling != batch.Sampling) view.FilterTransitions++;
            if (previous.BlendMode != batch.BlendMode) view.BlendTransitions++;
            if (previous.ShaderVariant != batch.ShaderVariant) view.ShaderTransitions++;
        }

        view.EnsureBatchCapacity(view.BatchCount + 1);
        view.Batches[view.BatchCount++] = batch;
    }

    private static void RebuildLayerBatchSpans(ViewState view)
    {
        view.LayerSpanCount = 0;
        view.SingletonBatchCount = 0;
        view.LargestBatchSize = 0;
        if (view.BatchCount == 0) return;

        var firstBatch = 0;
        var layer = view.Batches[0].Layer;
        for (var batchIndex = 0; batchIndex < view.BatchCount; batchIndex++)
        {
            ref readonly var batch = ref view.Batches[batchIndex];
            if (batch.Count == 1) view.SingletonBatchCount++;
            if (batch.Count > view.LargestBatchSize) view.LargestBatchSize = batch.Count;
            if (batch.Layer == layer) continue;

            view.EnsureLayerSpanCapacity(view.LayerSpanCount + 1);
            view.LayerSpans[view.LayerSpanCount++] = new SpriteLayerBatchSpan2D(layer, firstBatch, batchIndex - firstBatch);
            layer = batch.Layer;
            firstBatch = batchIndex;
        }
        view.EnsureLayerSpanCapacity(view.LayerSpanCount + 1);
        view.LayerSpans[view.LayerSpanCount++] = new SpriteLayerBatchSpan2D(layer, firstBatch, view.BatchCount - firstBatch);
    }

    private SpriteRenderPlan2D CreateChunkedPlan(
        ViewState view,
        bool structureChanged,
        int patchedCount,
        int patchCount,
        double spatialMilliseconds,
        double orderingMilliseconds)
        => new(
            _master.Instances,
            view.Count,
            view.Batches,
            view.BatchCount,
            view.LayerSpans,
            view.LayerSpanCount,
            view.SingletonBatchCount,
            view.LargestBatchSize,
            view.TextureTransitions,
            view.FilterTransitions,
            view.BlendTransitions,
            view.ShaderTransitions,
            view.CulledCount,
            view.ReorderedCount,
            _master.PlanVersion,
            _master.StructureVersion,
            structureChanged,
            patchedCount,
            _master.PatchIndices,
            patchCount,
            view.LastSpatialCandidates,
            spatialMilliseconds,
            orderingMilliseconds,
            _master.Count,
            _master.ChunkCount,
            view.VisibleChunkCount,
            view.ChunkTests,
            _master.LastBoundsRefitLeaves,
            _master.LastBoundsRefitNodes);

    private void RebuildBatches(ViewState view)
    {
        var batchCount = 0;
        var textureTransitions = 0;
        var filterTransitions = 0;
        var blendTransitions = 0;
        var shaderTransitions = 0;
        if (view.Count > 0)
        {
            var batchStart = 0;
            var previousTexture = view.Textures[0];
            var previousSampling = view.Samplings[0];
            var previousBlend = view.BlendModes[0];
            var previousShader = view.ShaderVariants[0];
            var previousLayer = view.Layers[0];
            for (var output = 1; output < view.Count; output++)
            {
                var texture = view.Textures[output];
                var sampling = view.Samplings[output];
                var blend = view.BlendModes[output];
                var shader = view.ShaderVariants[output];
                var layer = view.Layers[output];
                if (texture == previousTexture && sampling == previousSampling && blend == previousBlend && shader == previousShader && layer == previousLayer) continue;
                view.EnsureBatchCapacity(batchCount + 1);
                view.Batches[batchCount++] = new SpriteBatch2D(batchStart, output - batchStart, previousTexture, previousSampling, previousBlend, previousShader, previousLayer);
                if (texture != previousTexture) textureTransitions++;
                if (sampling != previousSampling) filterTransitions++;
                if (blend != previousBlend) blendTransitions++;
                if (shader != previousShader) shaderTransitions++;
                previousTexture = texture;
                previousSampling = sampling;
                previousBlend = blend;
                previousShader = shader;
                previousLayer = layer;
                batchStart = output;
            }
            view.EnsureBatchCapacity(batchCount + 1);
            view.Batches[batchCount++] = new SpriteBatch2D(batchStart, view.Count - batchStart, previousTexture, previousSampling, previousBlend, previousShader, previousLayer);
        }
        view.BatchCount = batchCount;
        view.TextureTransitions = textureTransitions;
        view.FilterTransitions = filterTransitions;
        view.BlendTransitions = blendTransitions;
        view.ShaderTransitions = shaderTransitions;
    }

    private SpriteSnapshotChangeReadResult2D ReadSpriteChanges(in SpriteSnapshotLease2D snapshot)
    {
        while (true)
        {
            var result = snapshot.ReadChangesSince(_appliedSpritePublicationVersion, _spriteChangedRecords);
            if (!result.Truncated) return result;
            Array.Resize(ref _spriteChangedRecords, checked(_spriteChangedRecords.Length * 2));
        }
    }

    private void CollectSpriteChanges(ReadOnlySpan<SpriteSnapshotChange2D> changes)
    {
        for (var index = 0; index < changes.Length; index++)
        {
            var slot = changes[index].Slot;
            if (slot < 0) continue;
            AddChangedSlot(slot, changes[index].Kind);
        }
    }

    private void ApplyCollectedChanges(in SpriteSnapshotLease2D snapshot)
    {
        for (var i = 0; i < _changedCount; i++)
        {
            var slot = _changedSlots[i];
            ref readonly var previous = ref _cache[slot];
            var wasActive = previous.Active;
            var wasRenderable = previous.Active && previous.Renderable;
            var previousBatchMode = previous.BatchMode;
            var previousTexture = previous.Texture;
            var previousSampling = previous.Sampling;
            var previousBlendMode = previous.BlendMode;
            var previousShaderVariant = previous.ShaderVariant;
            var kind = _changedKinds[i];

            if (!snapshot.TryGetSlot(slot, out var current))
            {
                if (wasActive)
                {
                    if (previous.Renderable) _renderableCount--;
                    if (previous.NodeAttached)
                    {
                        _nodeAttachedCount--;
                        UnlinkNodeDependency(slot, previous.Node);
                    }
                    _spatial.Remove(slot);
                    if (previous.VisualAnimationStateIndex > 0) _visualAnimations?.ClearState(previous.VisualAnimationStateIndex, previous.Handle);
                    _cache[slot] = default;
                    if (wasRenderable) _masterStructureDirty = true;
                }
                continue;
            }

            UpdateCache(slot, current);
            ref readonly var updated = ref _cache[slot];
            var reorderKeyChanged =
                previousTexture != updated.Texture ||
                previousSampling != updated.Sampling ||
                previousBlendMode != updated.BlendMode ||
                previousShaderVariant != updated.ShaderVariant;
            if ((kind & (SpriteChangeKind2D.Created | SpriteChangeKind2D.Destroyed | SpriteChangeKind2D.Ordering)) != 0 ||
                wasRenderable != updated.Renderable ||
                ((kind & (SpriteChangeKind2D.Texture | SpriteChangeKind2D.Material)) != 0 && reorderKeyChanged &&
                 (previousBatchMode == SpriteBatchMode2D.Reorderable || updated.BatchMode == SpriteBatchMode2D.Reorderable)))
            {
                _masterStructureDirty = true;
            }
        }
    }

    // Compatibility with the Stage 6.1 source contract. Production rendering no longer consumes
    // only the adjacent publication DeltaSpan; it uses the render-visible publication journal above.
    private void FullRebuild(ReadOnlySpan<SpriteSnapshot2D> sprites)
    {
        _masterStructureDirty = true;
        Array.Clear(_cache);
        Array.Fill(_nodeHeadBySlot, -1);
        Array.Fill(_spriteNodeNext, -1);
        Array.Fill(_spriteNodePrevious, -1);
        _spatial.Clear();
        _renderableCount = 0;
        _nodeAttachedCount = 0;
        for (var i = 0; i < sprites.Length; i++)
        {
            var slot = sprites[i].Handle.Index;
            if (slot < 0) continue;
            EnsureCacheCapacity(slot + 1);
            UpdateCache(slot, sprites[i]);
        }
        foreach (var view in _views) view.Valid = false;
    }

    private void UpdateCache(int slot, in SpriteSnapshot2D sprite)
    {
        ref var cached = ref _cache[slot];
        var oldRenderable = cached.Active && cached.Renderable;
        var oldNodeAttached = cached.Active && cached.NodeAttached;
        var oldNode = cached.Node;
        var oldAnimationState = cached.VisualAnimationStateIndex;
        var newAnimationState = sprite.VisualAnimation.IsActive ? sprite.VisualAnimation.StateIndex : 0;
        if (oldAnimationState > 0 && oldAnimationState != newAnimationState) _visualAnimations?.ClearState(oldAnimationState, cached.Handle);
        if (newAnimationState > 0) _visualAnimations?.UpdateState(sprite);
        var local = CreateLocalMatrix(sprite);
        var world = local;
        var baseRenderable = (sprite.Flags & SpriteFlags2D.Visible) != 0 && (newAnimationState > 0 || sprite.Opacity > 0f);
        var renderable = baseRenderable;
        var nodeAttached = sprite.Node.IsValid;
        var nodeWorld = Matrix3x2.Identity;
        var hasNodeWorld = false;
        if (nodeAttached)
        {
            if (!TryResolveNode(sprite.Node, out nodeWorld)) renderable = false;
            else { world *= nodeWorld; hasNodeWorld = true; }
        }
        var visualAnimationLocalBounds = newAnimationState > 0
            ? (_visualAnimations ?? throw new InvalidOperationException("A sprite uses GPU visual animation, but this planner was created without visual-animation GPU resources.")).ComputeConservativeLocalBounds(sprite)
            : default;
        var baseBounds = newAnimationState > 0
            ? (hasNodeWorld ? TransformBounds(visualAnimationLocalBounds, nodeWorld) : visualAnimationLocalBounds)
            : ComputeWorldBounds(world);
        var bounds = ExpandMotionBounds(baseBounds, sprite.VisualMotionPacked);
        var texture = sprite.Texture;
        var packedColor = PackColor(sprite);

        if (oldNodeAttached && (!nodeAttached || oldNode != sprite.Node))
            UnlinkNodeDependency(slot, oldNode);
        if (nodeAttached && (!oldNodeAttached || oldNode != sprite.Node))
            LinkNodeDependency(slot, sprite.Node);

        cached = new CachedSprite(
            true,
            renderable,
            nodeAttached,
            baseRenderable,
            sprite.Handle,
            sprite.Node,
            local,
            sprite.UvRect,
            packedColor,
            sprite.Flags,
            sprite.Layer,
            sprite.OrderInLayer,
            sprite.StableSequence,
            sprite.BatchGroup,
            sprite.BatchMode,
            texture,
            sprite.TextureLayer,
            sprite.Sampling,
            sprite.BlendMode,
            sprite.ShaderVariant,
            sprite.AlphaCutoff,
            sprite.VisualMotionPacked,
            newAnimationState,
            visualAnimationLocalBounds,
            bounds,
            new SpriteGpuInstance2D(world, sprite.UvRect, packedColor, sprite.Flags, sprite.BlendMode == SpriteBlendMode2D.Cutout ? sprite.AlphaCutoff : 0f, sprite.TextureLayer, sprite.VisualMotionPacked, newAnimationState));
        if (oldRenderable != renderable) _renderableCount += renderable ? 1 : -1;
        if (oldNodeAttached != nodeAttached) _nodeAttachedCount += nodeAttached ? 1 : -1;
        _spatial.Update(slot, bounds, renderable);
    }

    private void RefreshNodeAttachedSprite(int slot)
    {
        ref var cached = ref _cache[slot];
        if (!cached.Active || !cached.NodeAttached) return;
        var oldRenderable = cached.Renderable;
        var world = cached.LocalMatrix;
        var renderable = cached.BaseRenderable;
        if (!TryResolveNode(cached.Node, out var nodeWorld)) renderable = false;
        else world *= nodeWorld;
        var baseBounds = cached.VisualAnimationStateIndex > 0 && renderable
            ? TransformBounds(cached.VisualAnimationLocalBounds, nodeWorld)
            : ComputeWorldBounds(world);
        var bounds = ExpandMotionBounds(baseBounds, cached.VisualMotionPacked);
        cached = cached with
        {
            Renderable = renderable,
            Bounds = bounds,
            Instance = new SpriteGpuInstance2D(world, cached.UvRect, cached.PackedColor, cached.Flags, cached.BlendMode == SpriteBlendMode2D.Cutout ? cached.AlphaCutoff : 0f, cached.TextureLayer, cached.VisualMotionPacked, cached.VisualAnimationStateIndex)
        };
        if (oldRenderable != renderable)
        {
            _renderableCount += renderable ? 1 : -1;
            _masterStructureDirty = true;
        }
        _spatial.Update(slot, bounds, renderable);
    }

    private void RadixSortStrictOrder(int[] slots, int[] scratch, int count)
    {
        var source = slots;
        var destination = scratch;
        for (var pass = 0; pass < 16; pass++)
        {
            Array.Clear(_radixCounts);
            for (var i = 0; i < count; i++) _radixCounts[StrictOrderByte(source[i], pass)]++;
            var offset = 0;
            for (var bucket = 0; bucket < 256; bucket++) { var c = _radixCounts[bucket]; _radixCounts[bucket] = offset; offset += c; }
            for (var i = 0; i < count; i++) { var value = source[i]; destination[_radixCounts[StrictOrderByte(value, pass)]++] = value; }
            (source, destination) = (destination, source);
        }
        if (!ReferenceEquals(source, slots)) Array.Copy(source, slots, count);
    }

    private byte StrictOrderByte(int slot, int pass)
    {
        ref readonly var value = ref _cache[slot];
        if (pass < 8) return (byte)(value.StableSequence >> (pass * 8));
        if (pass < 12) return (byte)(((uint)value.Order ^ 0x80000000u) >> ((pass - 8) * 8));
        return (byte)(((uint)value.Layer ^ 0x80000000u) >> ((pass - 12) * 8));
    }

    private int ReorderExplicitGroups(ViewState view, int visibleCount)
    {
        var entries = view.Entries;
        var reordered = 0;
        var index = 0;
        while (index < visibleCount)
        {
            ref readonly var first = ref entries[index];
            if (first.BatchMode != SpriteBatchMode2D.Reorderable || first.BatchGroup == 0) { index++; continue; }
            var end = index + 1;
            while (end < visibleCount)
            {
                ref readonly var candidate = ref entries[end];
                if (candidate.BatchMode != SpriteBatchMode2D.Reorderable || candidate.BatchGroup != first.BatchGroup || candidate.Layer != first.Layer) break;
                end++;
            }
            var count = end - index;
            if (count > 1)
            {
                RadixSortReorderable(entries, view.EntryScratch, index, count);
                reordered += count;
            }
            index = end;
        }
        return reordered;
    }

    private int ReorderExplicitGroups(MasterOrderState master, int visibleCount)
    {
        var entries = master.Entries;
        var reordered = 0;
        var index = 0;
        while (index < visibleCount)
        {
            ref readonly var first = ref entries[index];
            if (first.BatchMode != SpriteBatchMode2D.Reorderable || first.BatchGroup == 0)
            {
                index++;
                continue;
            }

            var end = index + 1;
            while (end < visibleCount)
            {
                ref readonly var candidate = ref entries[end];
                if (candidate.BatchMode != SpriteBatchMode2D.Reorderable ||
                    candidate.BatchGroup != first.BatchGroup ||
                    candidate.Layer != first.Layer)
                    break;
                end++;
            }

            var count = end - index;
            if (count > 1)
            {
                RadixSortReorderable(entries, master.EntryScratch, index, count);
                reordered += count;
            }
            index = end;
        }
        return reordered;
    }

    private void RadixSortReorderable(SortEntry[] entries, SortEntry[] scratch, int start, int count)
    {
        // Stable LSD radix key: sampling, blend, texture registry/index/generation, then stable sequence.
        // Layer/group boundaries are established before this method and never crossed.
        Array.Copy(entries, start, scratch, start, count);
        var source = scratch;
        var destination = entries;
        for (var pass = 0; pass < 23; pass++)
        {
            Array.Clear(_radixCounts);
            for (var i = start; i < start + count; i++) _radixCounts[ReorderByte(source[i], pass)]++;
            var offset = start;
            for (var bucket = 0; bucket < 256; bucket++) { var c = _radixCounts[bucket]; _radixCounts[bucket] = offset; offset += c; }
            for (var i = start; i < start + count; i++) { var value = source[i]; destination[_radixCounts[ReorderByte(value, pass)]++] = value; }
            (source, destination) = (destination, source);
        }
        if (!ReferenceEquals(source, entries)) Array.Copy(source, start, entries, start, count);
    }

    private static byte ReorderByte(in SortEntry value, int pass)
    {
        if (pass < 8) return (byte)(value.StableSequence >> (pass * 8));
        if (pass < 12) return (byte)(value.Texture.Generation >> ((pass - 8) * 8));
        if (pass < 16) return (byte)(((uint)value.Texture.Index ^ 0x80000000u) >> ((pass - 12) * 8));
        if (pass < 20) return (byte)(value.Texture.RegistryId >> ((pass - 16) * 8));
        if (pass == 20) return (byte)value.Sampling;
        if (pass == 21) return (byte)value.BlendMode;
        return (byte)value.ShaderVariant;
    }

    private static Matrix3x2 CreateLocalMatrix(in SpriteSnapshot2D sprite)
        => Matrix3x2.CreateTranslation(-sprite.Pivot)
         * Matrix3x2.CreateScale(sprite.Size)
         * Matrix3x2.CreateRotation(sprite.Rotation)
         * Matrix3x2.CreateTranslation(sprite.Position);

    private static RectF2D ComputeWorldCullBounds(in CameraView2D view)
    {
        var rect = view.PixelContentRect.IsEmpty ? new RectF2D(0f, 0f, view.PixelViewportSize.X, view.PixelViewportSize.Y) : view.PixelContentRect;
        var a = view.PixelToWorldPoint(new Vector2(rect.Left, rect.Top));
        var b = view.PixelToWorldPoint(new Vector2(rect.Right, rect.Top));
        var c = view.PixelToWorldPoint(new Vector2(rect.Left, rect.Bottom));
        var d = view.PixelToWorldPoint(new Vector2(rect.Right, rect.Bottom));
        var minX = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X));
        var minY = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y));
        var maxX = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
        var maxY = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
        return new RectF2D(minX, minY, maxX - minX, maxY - minY);
    }

    private RectF2D ExpandMotionBounds(in RectF2D bounds, uint packed)
    {
        if (packed == 0u) return bounds;
        var visualMotions = _visualMotions ?? throw new InvalidOperationException(
            "A sprite uses renderer-local visual motion, but this planner was created without a SpriteVisualMotionRegistry2D.");
        return visualMotions.ExpandBounds(bounds, packed);
    }

    private static RectF2D TransformBounds(in RectF2D localBounds, in Matrix3x2 world)
    {
        var a = Vector2.Transform(new Vector2(localBounds.Left, localBounds.Top), world);
        var b = Vector2.Transform(new Vector2(localBounds.Right, localBounds.Top), world);
        var c = Vector2.Transform(new Vector2(localBounds.Left, localBounds.Bottom), world);
        var d = Vector2.Transform(new Vector2(localBounds.Right, localBounds.Bottom), world);
        var minX = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X));
        var minY = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y));
        var maxX = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
        var maxY = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
        return new RectF2D(minX, minY, maxX - minX, maxY - minY);
    }

    private static RectF2D ComputeWorldBounds(in Matrix3x2 world)
    {
        var a = Vector2.Transform(Vector2.Zero, world);
        var b = Vector2.Transform(Vector2.UnitX, world);
        var c = Vector2.Transform(Vector2.UnitY, world);
        var d = Vector2.Transform(Vector2.One, world);
        var minX = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X));
        var minY = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y));
        var maxX = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
        var maxY = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
        return new RectF2D(minX, minY, maxX - minX, maxY - minY);
    }

    private static bool Intersects(in RectF2D a, in RectF2D b)
        => a.Right >= b.Left && a.Left <= b.Right && a.Bottom >= b.Top && a.Top <= b.Bottom;

    private static RectF2D Union(in RectF2D a, in RectF2D b)
    {
        if (a.IsEmpty) return b;
        if (b.IsEmpty) return a;
        var left = MathF.Min(a.Left, b.Left);
        var top = MathF.Min(a.Top, b.Top);
        var right = MathF.Max(a.Right, b.Right);
        var bottom = MathF.Max(a.Bottom, b.Bottom);
        return new RectF2D(left, top, right - left, bottom - top);
    }

    private static uint PackColor(in SpriteSnapshot2D sprite)
    {
        var tint = sprite.Tint.Clamped();
        var alpha = Math.Clamp(tint.A * sprite.Opacity, 0f, 1f);
        var r = ToByte(tint.R);
        var g = ToByte(tint.G);
        var b = ToByte(tint.B);
        var a = ToByte(alpha);
        return (uint)(r | (g << 8) | (b << 16) | (a << 24));
    }

    private static int ToByte(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);

    private WorldSnapshotChangeReadResult2D ReadWorldChangedSlots(in WorldSnapshotLease2D world)
    {
        while (true)
        {
            var result = world.ReadChangedSlotsSince(_currentWorldPublicationVersion, _worldChangedSlots);
            if (!result.Truncated) return result;
            Array.Resize(ref _worldChangedSlots, checked(_worldChangedSlots.Length * 2));
        }
    }

    private int ApplyWorldChangedSlots(in WorldSnapshotLease2D world, ReadOnlySpan<int> changedSlots)
    {
        var buffer = world.GetBufferView();
        var stamp = NextWorldSeenStamp();
        var processed = 0;
        for (var index = 0; index < changedSlots.Length; index++)
        {
            var slot = changedSlots[index];
            if (slot < 0) continue;
            EnsureWorldCapacity(slot + 1);
            if (_worldSeenStamps[slot] == stamp) continue;
            _worldSeenStamps[slot] = stamp;
            processed++;

            if ((uint)slot < (uint)buffer.NodeIndexBySlot.Length)
            {
                var nodeIndex = buffer.NodeIndexBySlot[slot];
                if ((uint)nodeIndex < (uint)buffer.Count)
                {
                    ApplyWorldNode(buffer.Nodes[nodeIndex]);
                    continue;
                }
            }
            ClearWorldNode(slot);
        }
        return processed;
    }

    private void ApplyWorldNode(in NodeSnapshot2D node)
    {
        var slot = node.Handle.Index;
        EnsureWorldCapacity(slot + 1);
        var wasPresent = _worldIds[slot] != 0;
        var changed = _worldIds[slot] != node.Handle.WorldId ||
                      _worldGenerations[slot] != node.Handle.Generation ||
                      _worldVersions[slot] != node.WorldVersion ||
                      _worldEnabled[slot] != node.WorldEnabled ||
                      _worldMatrices[slot] != node.WorldMatrix;
        _worldMatrices[slot] = node.WorldMatrix;
        _worldIds[slot] = node.Handle.WorldId;
        _worldGenerations[slot] = node.Handle.Generation;
        _worldVersions[slot] = node.WorldVersion;
        _worldEnabled[slot] = node.WorldEnabled;
        if (!wasPresent) AddTouchedWorldSlot(slot);
        if (changed && _appliedWorldPublicationVersion >= 0) RefreshSpritesForWorldSlot(slot);
    }

    private void ClearWorldNode(int slot)
    {
        if ((uint)slot >= (uint)_worldIds.Length) return;
        var hadNode = _worldIds[slot] != 0;
        _worldIds[slot] = 0;
        _worldGenerations[slot] = 0;
        _worldVersions[slot] = 0;
        _worldEnabled[slot] = false;
        _worldMatrices[slot] = default;
        if (hadNode && _appliedWorldPublicationVersion >= 0) RefreshSpritesForWorldSlot(slot);
    }

    private void AddTouchedWorldSlot(int slot)
    {
        EnsureWorldCapacity(slot + 1);
        if (_worldTouchedFlags[slot]) return;
        if (_touchedWorldCount == _touchedWorldSlots.Length)
            Array.Resize(ref _touchedWorldSlots, checked(_touchedWorldSlots.Length * 2));
        _worldTouchedFlags[slot] = true;
        _touchedWorldSlots[_touchedWorldCount++] = slot;
    }

    private void RebuildWorldLookup(ReadOnlySpan<NodeSnapshot2D> nodes)
    {
        var seenStamp = NextWorldSeenStamp();
        for (var index = 0; index < _touchedWorldCount; index++)
        {
            var oldSlot = _touchedWorldSlots[index];
            if ((uint)oldSlot < (uint)_worldTouchedFlags.Length) _worldTouchedFlags[oldSlot] = false;
        }
        var nextTouchedCount = 0;
        for (var index = 0; index < nodes.Length; index++)
        {
            ref readonly var node = ref nodes[index];
            var slot = node.Handle.Index;
            if (slot < 0) continue;
            EnsureWorldCapacity(slot + 1);
            var changed = _worldIds[slot] != node.Handle.WorldId ||
                          _worldGenerations[slot] != node.Handle.Generation ||
                          _worldVersions[slot] != node.WorldVersion ||
                          _worldEnabled[slot] != node.WorldEnabled ||
                          _worldMatrices[slot] != node.WorldMatrix;
            _worldMatrices[slot] = node.WorldMatrix;
            _worldIds[slot] = node.Handle.WorldId;
            _worldGenerations[slot] = node.Handle.Generation;
            _worldVersions[slot] = node.WorldVersion;
            _worldEnabled[slot] = node.WorldEnabled;
            _worldSeenStamps[slot] = seenStamp;
            if (nextTouchedCount == _nextTouchedWorldSlots.Length)
                Array.Resize(ref _nextTouchedWorldSlots, checked(_nextTouchedWorldSlots.Length * 2));
            _worldTouchedFlags[slot] = true;
            _nextTouchedWorldSlots[nextTouchedCount++] = slot;
            if (changed && _appliedWorldPublicationVersion >= 0) RefreshSpritesForWorldSlot(slot);
        }

        for (var index = 0; index < _touchedWorldCount; index++)
        {
            var slot = _touchedWorldSlots[index];
            if ((uint)slot >= (uint)_worldSeenStamps.Length || _worldSeenStamps[slot] == seenStamp) continue;
            var hadNode = _worldIds[slot] != 0;
            _worldIds[slot] = 0;
            _worldGenerations[slot] = 0;
            _worldVersions[slot] = 0;
            _worldEnabled[slot] = false;
            _worldMatrices[slot] = default;
            if (hadNode && _appliedWorldPublicationVersion >= 0) RefreshSpritesForWorldSlot(slot);
        }

        (_touchedWorldSlots, _nextTouchedWorldSlots) = (_nextTouchedWorldSlots, _touchedWorldSlots);
        _touchedWorldCount = nextTouchedCount;
    }

    private bool TryResolveNode(NodeHandle2D handle, out Matrix3x2 world)
    {
        if ((uint)handle.Index < (uint)_worldMatrices.Length && _worldIds[handle.Index] == handle.WorldId &&
            _worldGenerations[handle.Index] == handle.Generation && _worldEnabled[handle.Index])
        {
            world = _worldMatrices[handle.Index];
            return true;
        }
        world = default;
        return false;
    }

    private void RefreshSpritesForWorldSlot(int nodeSlot)
    {
        if ((uint)nodeSlot >= (uint)_nodeHeadBySlot.Length) return;
        for (var spriteSlot = _nodeHeadBySlot[nodeSlot]; spriteSlot >= 0; spriteSlot = _spriteNodeNext[spriteSlot])
        {
            RefreshNodeAttachedSprite(spriteSlot);
            EnsureWorldDirtySpriteCapacity(_worldDirtySpriteCount + 1);
            _worldDirtySpriteSlots[_worldDirtySpriteCount++] = spriteSlot;
        }
    }

    private void LinkNodeDependency(int spriteSlot, NodeHandle2D node)
    {
        if (!node.IsValid) return;
        EnsureWorldCapacity(node.Index + 1);
        EnsureCacheCapacity(spriteSlot + 1);
        var head = _nodeHeadBySlot[node.Index];
        _spriteNodePrevious[spriteSlot] = -1;
        _spriteNodeNext[spriteSlot] = head;
        if (head >= 0) _spriteNodePrevious[head] = spriteSlot;
        _nodeHeadBySlot[node.Index] = spriteSlot;
    }

    private void UnlinkNodeDependency(int spriteSlot, NodeHandle2D node)
    {
        if (!node.IsValid || (uint)spriteSlot >= (uint)_spriteNodeNext.Length) return;
        var previous = _spriteNodePrevious[spriteSlot];
        var next = _spriteNodeNext[spriteSlot];
        if (previous >= 0) _spriteNodeNext[previous] = next;
        else if ((uint)node.Index < (uint)_nodeHeadBySlot.Length && _nodeHeadBySlot[node.Index] == spriteSlot) _nodeHeadBySlot[node.Index] = next;
        if (next >= 0) _spriteNodePrevious[next] = previous;
        _spriteNodePrevious[spriteSlot] = -1;
        _spriteNodeNext[spriteSlot] = -1;
    }

    private void BeginIncrementalChanges()
    {
        _changedCount = 0;
        NextChangeStamp();
    }

    private void ApplyPendingWorldChanges()
    {
        for (var index = 0; index < _worldDirtySpriteCount; index++)
            AddChangedSlot(_worldDirtySpriteSlots[index], SpriteChangeKind2D.Transform);
    }

    private void AddChangedSlot(int slot, SpriteChangeKind2D kind)
    {
        EnsureCacheCapacity(slot + 1);
        if (_changeMarks[slot] != _changeStamp)
        {
            _changeMarks[slot] = _changeStamp;
            EnsureChangedCapacity(_changedCount + 1);
            _changeIndices[slot] = _changedCount;
            _changedSlots[_changedCount] = slot;
            _changedKinds[_changedCount] = kind;
            _changedCount++;
        }
        else
        {
            _changedKinds[_changeIndices[slot]] |= kind;
        }
    }

    private int NextWorldSeenStamp()
    {
        if (_worldSeenStamp == int.MaxValue)
        {
            Array.Clear(_worldSeenStamps);
            _worldSeenStamp = 1;
        }
        else _worldSeenStamp++;
        return _worldSeenStamp;
    }

    private int NextChangeStamp()
    {
        if (_changeStamp == int.MaxValue)
        {
            Array.Clear(_changeMarks);
            _changeStamp = 1;
        }
        else _changeStamp++;
        return _changeStamp;
    }

    private void EnsureCacheCapacity(int required)
    {
        if (_cache.Length >= required) return;
        var capacity = RoundCapacity(required);
        Array.Resize(ref _cache, capacity);
        Array.Resize(ref _changeMarks, capacity);
        Array.Resize(ref _changeIndices, capacity);
        var oldLinks = _spriteNodeNext.Length;
        Array.Resize(ref _spriteNodeNext, capacity);
        Array.Resize(ref _spriteNodePrevious, capacity);
        Array.Fill(_spriteNodeNext, -1, oldLinks, capacity - oldLinks);
        Array.Fill(_spriteNodePrevious, -1, oldLinks, capacity - oldLinks);
        _master.EnsureSlotCapacity(capacity);
        foreach (var view in _views) view.EnsureSlotCapacity(capacity);
    }

    private void EnsureChangedCapacity(int required)
    {
        if (_changedSlots.Length >= required) return;
        var capacity = RoundCapacity(required);
        Array.Resize(ref _changedSlots, capacity);
        Array.Resize(ref _changedKinds, capacity);
    }

    private void EnsureWorldDirtySpriteCapacity(int required)
    {
        if (_worldDirtySpriteSlots.Length >= required) return;
        Array.Resize(ref _worldDirtySpriteSlots, RoundCapacity(required));
    }

    private void EnsureViewCapacity(int required)
    {
        if (_views.Length >= required) return;
        var old = _views.Length;
        Array.Resize(ref _views, RoundCapacity(required));
        for (var i = old; i < _views.Length; i++) _views[i] = new ViewState();
    }

    private void EnsureWorldCapacity(int required)
    {
        if (_worldMatrices.Length >= required) return;
        var capacity = RoundCapacity(required);
        var old = _worldMatrices.Length;
        Array.Resize(ref _worldMatrices, capacity);
        Array.Resize(ref _worldIds, capacity);
        Array.Resize(ref _worldGenerations, capacity);
        Array.Resize(ref _worldVersions, capacity);
        Array.Resize(ref _worldEnabled, capacity);
        Array.Resize(ref _worldSeenStamps, capacity);
        Array.Resize(ref _worldTouchedFlags, capacity);
        Array.Resize(ref _nodeHeadBySlot, capacity);
        Array.Fill(_nodeHeadBySlot, -1, old, capacity - old);
    }

    private static int RoundCapacity(int required)
    {
        var capacity = 16;
        while (capacity < required) capacity = checked(capacity * 2);
        return capacity;
    }

    private readonly record struct CachedSprite(
        bool Active,
        bool Renderable,
        bool NodeAttached,
        bool BaseRenderable,
        SpriteHandle2D Handle,
        NodeHandle2D Node,
        Matrix3x2 LocalMatrix,
        SpriteUvRect2D UvRect,
        uint PackedColor,
        SpriteFlags2D Flags,
        int Layer,
        int Order,
        ulong StableSequence,
        int BatchGroup,
        SpriteBatchMode2D BatchMode,
        SpriteTextureHandle2D Texture,
        int TextureLayer,
        SpriteSampling2D Sampling,
        SpriteBlendMode2D BlendMode,
        SpriteShaderVariant2D ShaderVariant,
        float AlphaCutoff,
        uint VisualMotionPacked,
        int VisualAnimationStateIndex,
        RectF2D VisualAnimationLocalBounds,
        RectF2D Bounds,
        SpriteGpuInstance2D Instance);

    private readonly record struct SortEntry(
        int Slot,
        int Layer,
        int Order,
        ulong StableSequence,
        int BatchGroup,
        SpriteBatchMode2D BatchMode,
        SpriteTextureHandle2D Texture,
        SpriteSampling2D Sampling,
        SpriteBlendMode2D BlendMode,
        SpriteShaderVariant2D ShaderVariant);

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    [Flags]
    private enum ChunkDirtyFlags : byte
    {
        None = 0,
        Batches = 1 << 0,
        Hierarchy = 1 << 1
    }

    private readonly record struct MasterUpdateResult(bool PlanChanged, bool StructureRebuilt);

    private sealed class RenderChunkState
    {
        public int Start;
        public int Count;
        public RectF2D Bounds;
        public int BoundsTreeOffset;
        public int BoundsTreeLeafBase;
        public SpriteBatch2D[] Batches = new SpriteBatch2D[8];
        public int BatchCount;

        public void EnsureBatchCapacity(int required)
        {
            if (Batches.Length >= required) return;
            Array.Resize(ref Batches, RoundCapacity(required));
        }

        public void Reset()
        {
            Start = 0;
            Count = 0;
            Bounds = default;
            BoundsTreeOffset = 0;
            BoundsTreeLeafBase = 0;
            BatchCount = 0;
        }
    }

    private sealed class MasterOrderState
    {
        public SpriteGpuInstance2D[] Instances = new SpriteGpuInstance2D[256];
        public int[] PatchIndices = new int[256];
        public int[] Slots = new int[256];
        public SpriteTextureHandle2D[] Textures = new SpriteTextureHandle2D[256];
        public SpriteSampling2D[] Samplings = new SpriteSampling2D[256];
        public SpriteBlendMode2D[] BlendModes = new SpriteBlendMode2D[256];
        public SpriteShaderVariant2D[] ShaderVariants = new SpriteShaderVariant2D[256];
        public int[] Layers = new int[256];
        public int[] SortScratch = new int[256];
        public SortEntry[] Entries = new SortEntry[256];
        public SortEntry[] EntryScratch = new SortEntry[256];
        public int[] OutputIndexBySlot = CreateMapping(256);
        public int[] ChunkIndexByOutput = new int[256];
        public RenderChunkState[] Chunks = CreateChunks(16);
        public int[] ChunkDirtyMarks = new int[16];
        public ChunkDirtyFlags[] ChunkDirtyKinds = new ChunkDirtyFlags[16];
        public int[] DirtyChunks = new int[16];
        public RectF2D[] ChunkTreeBounds = new RectF2D[32];
        public byte[] ChunkTreeOccupied = new byte[32];
        public RectF2D[] ChunkItemBoundsTree = new RectF2D[512];
        public byte[] ChunkItemBoundsOccupied = new byte[512];
        public int ChunkBoundsTreeUsed;
        public int ChunkTreeLeafBase = 16;
        public int Count;
        public int PatchCount;
        public int ChunkCount;
        public int ReorderedCount;
        public int ChunkDirtyStamp;
        public long PlanVersion;
        public long ViewVersion;
        public long StructureVersion;
        public long SpritePublicationVersion = -1;
        public long WorldPublicationVersion = -1;
        public SpriteTextureHandle2D DefaultTexture;
        public double LastOrderingMilliseconds;
        public int LastBoundsRefitLeaves;
        public int LastBoundsRefitNodes;
        public bool Valid;

        public void EnsureCapacity(int required)
        {
            if (Instances.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref Instances, capacity);
            Array.Resize(ref PatchIndices, capacity);
            Array.Resize(ref Slots, capacity);
            Array.Resize(ref Textures, capacity);
            Array.Resize(ref Samplings, capacity);
            Array.Resize(ref BlendModes, capacity);
            Array.Resize(ref ShaderVariants, capacity);
            Array.Resize(ref Layers, capacity);
            Array.Resize(ref SortScratch, capacity);
            Array.Resize(ref ChunkIndexByOutput, capacity);
        }

        public void EnsureEntryCapacity(int required)
        {
            if (Entries.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref Entries, capacity);
            Array.Resize(ref EntryScratch, capacity);
        }

        public void EnsurePatchCapacity(int required)
        {
            if (PatchIndices.Length < required) Array.Resize(ref PatchIndices, RoundCapacity(required));
        }

        public void EnsureSlotCapacity(int required)
        {
            if (OutputIndexBySlot.Length >= required) return;
            var old = OutputIndexBySlot.Length;
            Array.Resize(ref OutputIndexBySlot, RoundCapacity(required));
            Array.Fill(OutputIndexBySlot, -1, old, OutputIndexBySlot.Length - old);
        }

        public void EnsureChunkCapacity(int required)
        {
            if (Chunks.Length >= required) return;
            var old = Chunks.Length;
            var capacity = RoundCapacity(required);
            Array.Resize(ref Chunks, capacity);
            for (var index = old; index < capacity; index++) Chunks[index] = new RenderChunkState();
            EnsureChunkDirtyCapacity(capacity);
        }

        public void EnsureChunkDirtyCapacity(int required)
        {
            if (ChunkDirtyMarks.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref ChunkDirtyMarks, capacity);
            Array.Resize(ref ChunkDirtyKinds, capacity);
        }

        public void EnsureChunkHierarchyCapacity(int chunkCount)
        {
            var requiredLeafBase = 16;
            while (requiredLeafBase < Math.Max(1, chunkCount))
                requiredLeafBase = checked(requiredLeafBase * 2);
            if (requiredLeafBase <= ChunkTreeLeafBase) return;
            ChunkTreeLeafBase = requiredLeafBase;
            Array.Resize(ref ChunkTreeBounds, checked(requiredLeafBase * 2));
            Array.Resize(ref ChunkTreeOccupied, checked(requiredLeafBase * 2));
        }

        public void EnsureChunkBoundsTreeCapacity(int required)
        {
            if (ChunkItemBoundsTree.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref ChunkItemBoundsTree, capacity);
            Array.Resize(ref ChunkItemBoundsOccupied, capacity);
        }

        public void EnsureDirtyChunkCapacity(int required)
        {
            if (DirtyChunks.Length < required) Array.Resize(ref DirtyChunks, RoundCapacity(required));
        }

        public int NextChunkDirtyStamp()
        {
            if (ChunkDirtyStamp == int.MaxValue)
            {
                Array.Clear(ChunkDirtyMarks);
                ChunkDirtyStamp = 1;
            }
            else ChunkDirtyStamp++;
            return ChunkDirtyStamp;
        }

        private static int[] CreateMapping(int capacity)
        {
            var result = new int[capacity];
            Array.Fill(result, -1);
            return result;
        }

        private static RenderChunkState[] CreateChunks(int capacity)
        {
            var result = new RenderChunkState[capacity];
            for (var index = 0; index < capacity; index++) result[index] = new RenderChunkState();
            return result;
        }
    }

    private sealed class ViewState
    {
        public SpriteGpuInstance2D[] Instances = new SpriteGpuInstance2D[256];
        public int[] PatchIndices = new int[256];
        public int[] Slots = new int[256];
        public int[] SlotsForMapping = new int[256];
        public SpriteTextureHandle2D[] Textures = new SpriteTextureHandle2D[256];
        public SpriteSampling2D[] Samplings = new SpriteSampling2D[256];
        public SpriteBlendMode2D[] BlendModes = new SpriteBlendMode2D[256];
        public SpriteShaderVariant2D[] ShaderVariants = new SpriteShaderVariant2D[256];
        public int[] Layers = new int[256];
        public int[] SortScratch = new int[256];
        public SortEntry[] Entries = new SortEntry[256];
        public SortEntry[] EntryScratch = new SortEntry[256];
        public SpriteBatch2D[] Batches = new SpriteBatch2D[32];
        public SpriteLayerBatchSpan2D[] LayerSpans = new SpriteLayerBatchSpan2D[16];
        public int[] ChunkTraversalStack = new int[64];
        public int[] OutputIndexBySlot = CreateMapping(256);
        public int Count;
        public int BatchCount;
        public int LayerSpanCount;
        public int SingletonBatchCount;
        public int LargestBatchSize;
        public int TextureTransitions;
        public int FilterTransitions;
        public int BlendTransitions;
        public int ShaderTransitions;
        public int CulledCount;
        public int ReorderedCount;
        public int VisibleChunkCount;
        public int ChunkTests;
        public int LastSpatialCandidates;
        public double LastSpatialQueryMilliseconds;
        public double LastOrderingMilliseconds;
        public long PlanVersion;
        public long StructureVersion;
        public long MasterViewVersion = -1;
        public long MasterStructureVersion = -1;
        public int PatchCount;
        public long SpritePublicationVersion = -1;
        public long WorldPublicationVersion = -1;
        public long CameraVersion = -1;
        public RectF2D CullBounds;
        public SpriteTextureHandle2D DefaultTexture;
        public bool Valid;

        public SpriteRenderPlan2D ToPlan(bool structureChanged, int patchedCount, int patchCount, int spatialCandidates)
            => new(Instances, Count, Batches, BatchCount, LayerSpans, LayerSpanCount, SingletonBatchCount, LargestBatchSize, TextureTransitions, FilterTransitions, BlendTransitions, ShaderTransitions, CulledCount,
                ReorderedCount, PlanVersion, StructureVersion, structureChanged, patchedCount, PatchIndices, patchCount, spatialCandidates,
                structureChanged ? LastSpatialQueryMilliseconds : 0d, structureChanged ? LastOrderingMilliseconds : 0d,
                Count, 0, 0, 0, 0, 0);

        public void EnsureCapacity(int required)
        {
            if (Instances.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref Instances, capacity);
            Array.Resize(ref Slots, capacity);
            Array.Resize(ref SlotsForMapping, capacity);
            Array.Resize(ref Textures, capacity);
            Array.Resize(ref Samplings, capacity);
            Array.Resize(ref BlendModes, capacity);
            Array.Resize(ref ShaderVariants, capacity);
            Array.Resize(ref Layers, capacity);
            Array.Resize(ref SortScratch, capacity);
        }

        public void EnsurePatchCapacity(int required)
        {
            if (PatchIndices.Length < required) Array.Resize(ref PatchIndices, RoundCapacity(required));
        }

        public void EnsureEntryCapacity(int required)
        {
            if (Entries.Length >= required) return;
            var capacity = RoundCapacity(required);
            Array.Resize(ref Entries, capacity);
            Array.Resize(ref EntryScratch, capacity);
        }

        public void EnsureBatchCapacity(int required)
        {
            if (Batches.Length < required) Array.Resize(ref Batches, RoundCapacity(required));
        }

        public void EnsureLayerSpanCapacity(int required)
        {
            if (LayerSpans.Length < required) Array.Resize(ref LayerSpans, RoundCapacity(required));
        }

        public void EnsureChunkTraversalCapacity(int required)
        {
            if (ChunkTraversalStack.Length < required) Array.Resize(ref ChunkTraversalStack, RoundCapacity(required));
        }

        public void EnsureSlotCapacity(int required)
        {
            if (OutputIndexBySlot.Length >= required) return;
            var old = OutputIndexBySlot.Length;
            Array.Resize(ref OutputIndexBySlot, RoundCapacity(required));
            Array.Fill(OutputIndexBySlot, -1, old, OutputIndexBySlot.Length - old);
        }

        private static int[] CreateMapping(int capacity)
        {
            var result = new int[capacity];
            Array.Fill(result, -1);
            return result;
        }
    }


    private static int[] CreateMinusOne(int count)
    {
        var result = new int[count];
        Array.Fill(result, -1);
        return result;
    }

    private static ViewState[] CreateViewStates(int count)
    {
        var result = new ViewState[count];
        for (var i = 0; i < count; i++) result[i] = new ViewState();
        return result;
    }
}
