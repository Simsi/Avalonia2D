using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Picking;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Render2D.Sprites;

public sealed record SpriteRendererOptions2D
{
    public int InitialSpriteCapacity { get; init; } = 16_384;
    public int FramesInFlight { get; init; } = 3;
    public int MaximumViews { get; init; } = 8;
    public int DirtyRangeMergeGapInstances { get; init; } = 2;
    public int MaximumDirtyUploadRanges { get; init; } = 1_024;
    public float FineSpatialCellSize { get; init; } = 64f;
    public float CoarseSpatialCellSize { get; init; } = 512f;
    public int MaximumFineCellsPerSprite { get; init; } = 16;
    public int MaximumCoarseCellsPerSprite { get; init; } = 64;
    public int RenderChunkTargetSize { get; init; } = 256;
    public float RenderChunkMaximumExtent { get; init; } = 1024f;

    public void Validate()
    {
        if (InitialSpriteCapacity < 1 || InitialSpriteCapacity > 10_000_000)
            throw new ArgumentOutOfRangeException(nameof(InitialSpriteCapacity));
        if (FramesInFlight < 2 || FramesInFlight > 8)
            throw new ArgumentOutOfRangeException(nameof(FramesInFlight));
        if (MaximumViews < 1 || MaximumViews > 32)
            throw new ArgumentOutOfRangeException(nameof(MaximumViews));
        if (DirtyRangeMergeGapInstances < 0 || DirtyRangeMergeGapInstances > 256)
            throw new ArgumentOutOfRangeException(nameof(DirtyRangeMergeGapInstances));
        if (MaximumDirtyUploadRanges < 1 || MaximumDirtyUploadRanges > 4_096)
            throw new ArgumentOutOfRangeException(nameof(MaximumDirtyUploadRanges));
        if (!float.IsFinite(FineSpatialCellSize) || FineSpatialCellSize <= 1f)
            throw new ArgumentOutOfRangeException(nameof(FineSpatialCellSize));
        if (!float.IsFinite(CoarseSpatialCellSize) || CoarseSpatialCellSize <= FineSpatialCellSize)
            throw new ArgumentOutOfRangeException(nameof(CoarseSpatialCellSize));
        if (MaximumFineCellsPerSprite < 1 || MaximumFineCellsPerSprite > 4_096)
            throw new ArgumentOutOfRangeException(nameof(MaximumFineCellsPerSprite));
        if (MaximumCoarseCellsPerSprite < 1 || MaximumCoarseCellsPerSprite > 16_384)
            throw new ArgumentOutOfRangeException(nameof(MaximumCoarseCellsPerSprite));
        if (RenderChunkTargetSize < 16 || RenderChunkTargetSize > 4_096)
            throw new ArgumentOutOfRangeException(nameof(RenderChunkTargetSize));
        if (!float.IsFinite(RenderChunkMaximumExtent) || RenderChunkMaximumExtent <= 0f)
            throw new ArgumentOutOfRangeException(nameof(RenderChunkMaximumExtent));
    }
}

public sealed class SpriteRenderer2D : IRhiFrameSource2D, IDisposable
{
    private readonly Scene2D _scene;
    private readonly SpriteStore2D _sprites;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteRenderPlanner2D _planner;
    private readonly Dictionary<BindGroupKey, RhiResourceHandle2D> _bindGroups = new();
    private readonly object _statisticsGate = new();
    private readonly object _plannerGate = new();
    private readonly object _viewCameraSubscriptionGate = new();
    private readonly HashSet<Camera2D> _viewCameraSubscriptions = new();
    private readonly bool _ownsTextures;
    private readonly int _framesInFlight;
    private readonly int _maximumViews;
    private readonly RhiResourceHandle2D _quadBuffer;
    private readonly RhiResourceHandle2D[] _uniformBuffers;
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D[] _fragmentShaders = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[,,] _pipelines = new RhiResourceHandle2D[7, 3, 3];
    private readonly RhiResourceHandle2D[,,] _stencilPipelines = new RhiResourceHandle2D[7, 3, 3];
    private readonly RetainedSpriteInstanceBuffer2D _retainedInstances;
    private readonly SpriteVisualAnimationGpuResources2D _visualAnimationsGpu;
    private SpriteRenderView2D[] _views = Array.Empty<SpriteRenderView2D>();
    private Camera2D _viewSubscriptionSceneCamera;
    private SpriteRendererStatistics2D _lastStatistics = SpriteRendererStatistics2D.Empty;
    private bool _layeredPrepared;
    private SpriteRenderPlan2D _layeredPlan;
    private RetainedSpriteUpload2D _layeredUpload;
    private int _layeredUniformIndex;
    private RhiResourceHandle2D _layeredRenderTarget;
    private RhiViewport2D _layeredViewport;
    private RhiScissorRect2D? _layeredScissor;
    private uint _layeredStencilReference;
    private PreparedSpriteDraw2D[] _layeredPreparedDraws = Array.Empty<PreparedSpriteDraw2D>();
    private RhiResourceHandle2D _layeredRecordedPipeline;
    private RhiResourceHandle2D _layeredRecordedBindGroup;
    private SpriteBatch2D? _layeredRecordedPreviousBatch;
    private bool _layeredPassStateValid;
    private int _layeredViewCount;
    private int _layeredCulled;
    private int _layeredReordered;
    private int _layeredPatchedInstances;
    private int _layeredSpatialCandidates;
    private int _layeredUploadedBytes;
    private int _layeredUploadRanges;
    private int _layeredRetainedLogicalSprites;
    private int _layeredRenderChunkCount;
    private int _layeredSubmittedRenderChunks;
    private int _layeredChunkTests;
    private int _layeredPreparedLayerSpans;
    private int _layeredSingletonBatches;
    private int _layeredLargestBatchSize;
    private int _layeredChunkBoundsRefitLeaves;
    private int _layeredChunkBoundsRefitNodes;
    private double _layeredSpatialQueryMilliseconds;
    private double _layeredOrderingMilliseconds;
    private int _layeredSubmitted;
    private int _layeredBatches;
    private int _layeredDraws;
    private int _layeredTextureTransitions;
    private int _layeredFilterTransitions;
    private int _layeredBlendTransitions;
    private int _layeredShaderTransitions;
    private int _layeredPipelineTransitions;
    private long _layeredSpritePublication;
    private long _layeredWorldPublication;
    private double _layeredSnapshotApplyMilliseconds;
    private double _layeredViewPlanningMilliseconds;
    private double _layeredUploadPlanningMilliseconds;
    private double _layeredElapsedSeconds;
    private int _recordingState;
    private bool _disposed;

    public SpriteRenderer2D(
        Scene2D scene,
        SpriteStore2D sprites,
        RhiResourceRegistry2D resources,
        SpriteTextureRegistry2D? textures = null,
        SpriteRendererOptions2D? options = null)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _sprites = sprites ?? throw new ArgumentNullException(nameof(sprites));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _viewSubscriptionSceneCamera = scene.Camera;
        options ??= new SpriteRendererOptions2D();
        options.Validate();
        _framesInFlight = options.FramesInFlight;
        _maximumViews = options.MaximumViews;
        if (textures is not null && !ReferenceEquals(textures.Resources, resources))
            throw new ArgumentException("The sprite texture registry must use the same RHI resource registry as the renderer.", nameof(textures));
        Textures = textures ?? new SpriteTextureRegistry2D(resources);
        _ownsTextures = textures is null;
        VisualMotions = new SpriteVisualMotionRegistry2D(_sprites, resources);
        _visualAnimationsGpu = new SpriteVisualAnimationGpuResources2D(_sprites.VisualAnimations, resources);
        _planner = new SpriteRenderPlanner2D(
            VisualMotions,
            _visualAnimationsGpu,
            options.FineSpatialCellSize,
            options.CoarseSpatialCellSize,
            options.MaximumFineCellsPerSprite,
            options.MaximumCoarseCellsPerSprite,
            options.RenderChunkTargetSize,
            options.RenderChunkMaximumExtent);

        var quad = new UnitQuadVertex2D[] { new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f) };
        _quadBuffer = resources.CreateBuffer(
            new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<UnitQuadVertex2D>(), RhiBufferUsage2D.Vertex, "sprite-unit-quad"),
            MemoryMarshal.AsBytes(quad.AsSpan()));
        _uniformBuffers = new RhiResourceHandle2D[checked(_framesInFlight * _maximumViews)];
        for (var index = 0; index < _uniformBuffers.Length; index++)
        {
            _uniformBuffers[index] = resources.CreateBuffer(new RhiBufferDescriptor2D(
                Marshal.SizeOf<SpriteFrameUniform2D>(),
                RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
                $"sprite-frame-uniform-{index}"));
        }
        _retainedInstances = new RetainedSpriteInstanceBuffer2D(
            resources,
            options.InitialSpriteCapacity,
            _framesInFlight,
            _maximumViews,
            options.DirtyRangeMergeGapInstances,
            options.MaximumDirtyUploadRanges);
        _vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VertexShaderSource, "sprite-vs"));
        _fragmentShaders[(int)SpriteShaderVariant2D.Textured] = resources.CreateShaderModule(
            new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, TexturedFragmentShaderSource, "sprite-fs-textured"));
        _fragmentShaders[(int)SpriteShaderVariant2D.Grayscale] = resources.CreateShaderModule(
            new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, GrayscaleFragmentShaderSource, "sprite-fs-grayscale"));
        foreach (var colorFormat in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        foreach (var blendMode in Enum.GetValues<SpriteBlendMode2D>())
        foreach (var shaderVariant in Enum.GetValues<SpriteShaderVariant2D>())
        {
            _pipelines[(int)blendMode, (int)colorFormat, (int)shaderVariant] = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                _vertexShader,
                _fragmentShaders[(int)shaderVariant],
                [
                    new RhiVertexBufferLayout2D(0, Marshal.SizeOf<UnitQuadVertex2D>(), RhiVertexStepMode2D.Vertex,
                    [
                        new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)
                    ]),
                    new RhiVertexBufferLayout2D(1, SpriteGpuInstance2D.SizeInBytes, RhiVertexStepMode2D.Instance,
                    [
                        new RhiVertexAttribute2D("iRowX", 1, RhiVertexFormat2D.Float3, 0),
                        new RhiVertexAttribute2D("iRowY", 2, RhiVertexFormat2D.Float3, 12),
                        new RhiVertexAttribute2D("iUvRect", 3, RhiVertexFormat2D.Float4, 24),
                        new RhiVertexAttribute2D("iColor", 4, RhiVertexFormat2D.UByte4Normalized, 40),
                        new RhiVertexAttribute2D("iFlags", 5, RhiVertexFormat2D.UInt, 44),
                        new RhiVertexAttribute2D("iAlphaCutoff", 6, RhiVertexFormat2D.Float, 48),
                        new RhiVertexAttribute2D("iTextureLayerMotion", 7, RhiVertexFormat2D.UInt, 52),
                        new RhiVertexAttribute2D("iVisualAnimationState", 8, RhiVertexFormat2D.UInt, 56)
                    ])
                ],
                [
                    new RhiBindingLayoutEntry2D(0, "uSpriteTexture", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
                    new RhiBindingLayoutEntry2D(1, "SpriteFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex),
                    new RhiBindingLayoutEntry2D(2, "SpriteMotionProfiles", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex),
                    new RhiBindingLayoutEntry2D(3, "uAnimationClips", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Vertex),
                    new RhiBindingLayoutEntry2D(4, "uAnimationStates", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Vertex)
                ],
                topology: RhiPrimitiveTopology2D.TriangleStrip,
                cullMode: RhiCullMode2D.None,
                blend: ResolveBlendState(blendMode),
                colorFormat: colorFormat,
                label: $"sprite-{shaderVariant}-{blendMode}-{colorFormat}"));
        }

        foreach (var colorFormat in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        foreach (var blendMode in Enum.GetValues<SpriteBlendMode2D>())
        foreach (var shaderVariant in Enum.GetValues<SpriteShaderVariant2D>())
        {
            var basePipeline = _pipelines[(int)blendMode, (int)colorFormat, (int)shaderVariant];
            var descriptor = resources.GetDescriptor<RhiRenderPipelineDescriptor2D>(basePipeline);
            _stencilPipelines[(int)blendMode, (int)colorFormat, (int)shaderVariant] = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                descriptor.VertexShader, descriptor.FragmentShader, descriptor.VertexBuffers, descriptor.Bindings, descriptor.Topology, descriptor.CullMode, descriptor.FrontFace, descriptor.Blend,
                Avalonia2D.Render2D.Clipping.ClipStack2D.CreateContentStencilState(), descriptor.ColorWriteMask, descriptor.ColorFormat, RhiTextureFormat2D.Depth24Stencil8,
                $"{descriptor.Label}-stencil", descriptor.TransformFeedbackVaryings));
        }

        if (Marshal.SizeOf<SpriteGpuInstance2D>() != SpriteGpuInstance2D.SizeInBytes)
            throw new InvalidOperationException($"Sprite GPU instance ABI mismatch: expected {SpriteGpuInstance2D.SizeInBytes}, actual {Marshal.SizeOf<SpriteGpuInstance2D>()}.");

        _sprites.Published += OnInvalidated;
        _scene.World.Published += OnInvalidated;
        _scene.CameraPublished += OnSceneCameraPublished;
        Textures.Changed += OnInvalidated;
        Textures.Destroying += OnTextureDestroying;
    }

    public event EventHandler? Invalidated;
    public SpriteTextureRegistry2D Textures { get; }
    public SpriteVisualMotionRegistry2D VisualMotions { get; }
    /// <summary>Optional production asset residency queue. GPU uploads are committed at the beginning of RecordFrame.</summary>
    public TextureAssetManager2D? TextureAssets { get; set; }
    public SpriteStore2D Sprites => _sprites;
    public SpriteRendererStatistics2D LastStatistics { get { lock (_statisticsGate) return _lastStatistics; } }
    public long DirtyTrackingCpuBytes => _retainedInstances.DirtyTrackingCpuBytes;
    public int RenderViewCount { get { var views = Volatile.Read(ref _views); return views.Length == 0 ? 1 : views.Length; } }

    public void SetRenderViews(ReadOnlySpan<SpriteRenderView2D> views)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (views.Length > _maximumViews)
            throw new ArgumentOutOfRangeException(nameof(views), $"At most {_maximumViews} render views are configured for this renderer.");
        var replacement = views.ToArray();
        var ids = new HashSet<int>();
        foreach (var view in replacement)
        {
            ArgumentNullException.ThrowIfNull(view);
            if (!ids.Add(view.ViewId)) throw new ArgumentException($"Duplicate sprite render view id {view.ViewId}.", nameof(views));
            ValidateRenderTarget(view.RenderTarget);
        }
        Volatile.Write(ref _views, replacement);
        RefreshViewCameraSubscriptions(replacement);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void ClearRenderViews()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Volatile.Write(ref _views, Array.Empty<SpriteRenderView2D>());
        RefreshViewCameraSubscriptions(Array.Empty<SpriteRenderView2D>());
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public bool TryPickWorldPoint(Vector2 worldPoint, out SpritePickHit2D hit, int viewSlot = 0, ISpriteAlphaHitTest2D? alphaHitTest = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_plannerGate) return _planner.TryPickWorldPoint(viewSlot, worldPoint, alphaHitTest, out hit);
    }

    public bool TrimRetainedMemory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Volatile.Read(ref _recordingState) != 0)
            throw new InvalidOperationException("Retained sprite memory cannot be compacted while a frame is being recorded.");
        var views = Volatile.Read(ref _views);
        // Stage 8.4 keeps one camera-independent retained world-order mirror shared by every view.
        _retainedInstances.ConfigureViewCount(1);
        return _retainedInstances.TrimExcess();
    }

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        var previousState = Interlocked.CompareExchange(ref _recordingState, 1, 0);
        if (previousState < 0) throw new ObjectDisposedException(nameof(SpriteRenderer2D));
        if (previousState != 0) throw new InvalidOperationException("SpriteRenderer2D.RecordFrame cannot execute concurrently.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context), "Framebuffer dimensions must be positive.");
            if (context.FrameNumber < 0) throw new ArgumentOutOfRangeException(nameof(context), "Frame number cannot be negative.");
            _retainedInstances.BeginFrame();
            TextureAssets?.ProcessGpuUploads();
            using var sceneSnapshot = _scene.AcquireSnapshot();
            using var spriteSnapshot = _sprites.AcquireSnapshot();
            var snapshotApplyStart = Stopwatch.GetTimestamp();
            var worldSnapshot = sceneSnapshot.World;
            lock (_plannerGate)
            {
                _planner.BeginFrame(in worldSnapshot);
                _planner.ApplySnapshot(spriteSnapshot);
            }
            RefreshVisualAnimationGpuResources();
            var snapshotApplyMilliseconds = ElapsedMilliseconds(snapshotApplyStart);
            Textures.RecordPendingMipmaps(encoder, context.ContextGeneration);

            var views = Volatile.Read(ref _views);
            var submitted = 0;
            var culled = 0;
            var reordered = 0;
            var batches = 0;
            var draws = 0;
            var textureTransitions = 0;
            var filterTransitions = 0;
            var blendTransitions = 0;
            var shaderTransitions = 0;
            var pipelineTransitions = 0;
            var uploadedBytes = 0;
            var uploadRanges = 0;
            var patchedInstances = 0;
            var spatialCandidates = 0;
            var viewPlanningMilliseconds = 0d;
            var spatialQueryMilliseconds = 0d;
            var orderingMilliseconds = 0d;
            var uploadPlanningMilliseconds = 0d;
            var retainedLogicalSprites = 0;
            var renderChunkCount = 0;
            var submittedRenderChunks = 0;
            var chunkTests = 0;
            var preparedLayerSpans = 0;
            var singletonBatches = 0;
            var largestBatchSize = 0;
            var chunkBoundsRefitLeaves = 0;
            var chunkBoundsRefitNodes = 0;
            var viewCount = views.Length == 0 ? 1 : views.Length;
            // Camera views share the same persistent master instance layout. Camera motion changes
            // only chunk draw spans, never the retained GPU instance mirror.
            _retainedInstances.ConfigureViewCount(1);

            if (views.Length == 0)
            {
                var viewport = new RhiViewport2D(0, 0, context.PixelWidth, context.PixelHeight);
                RecordView(
                    encoder, context, 0, sceneSnapshot.Camera, default, viewport, null,
                    RhiLoadOperation2D.Clear, RhiStoreOperation2D.Store, context.ClearColor, "sprite-main-pass",
                    ref submitted, ref culled, ref reordered, ref batches, ref draws, ref textureTransitions,
                    ref filterTransitions, ref blendTransitions, ref shaderTransitions, ref pipelineTransitions, ref uploadedBytes, ref uploadRanges, ref patchedInstances, ref spatialCandidates,
                    ref viewPlanningMilliseconds, ref spatialQueryMilliseconds, ref orderingMilliseconds, ref uploadPlanningMilliseconds,
                    ref retainedLogicalSprites, ref renderChunkCount, ref submittedRenderChunks, ref chunkTests,
                    ref preparedLayerSpans, ref singletonBatches, ref largestBatchSize, ref chunkBoundsRefitLeaves, ref chunkBoundsRefitNodes);
            }
            else
            {
                for (var viewIndex = 0; viewIndex < views.Length; viewIndex++)
                {
                    var view = views[viewIndex];
                    var dimensions = ResolveTargetDimensions(view.RenderTarget, context.PixelWidth, context.PixelHeight);
                    var viewport = view.Viewport ?? new RhiViewport2D(0, 0, dimensions.Width, dimensions.Height);
                    ValidateViewport(viewport, dimensions.Width, dimensions.Height);
                    if (view.Scissor is { } scissor) ValidateScissor(scissor, dimensions.Width, dimensions.Height);
                    // A custom view may deliberately reference the scene's primary Camera2D. In
                    // that case it must consume the exact camera snapshot acquired with this scene
                    // lease, not mutable simulation state. CameraSource identity is captured under
                    // the same publication lock, so a concurrent primary-camera replacement cannot
                    // make this test pair a snapshot with the wrong Camera2D object.
                    var camera = ReferenceEquals(view.Camera, sceneSnapshot.CameraSource)
                        ? sceneSnapshot.Camera
                        : view.Camera.CaptureSnapshot();
                    RecordView(
                        encoder, context, viewIndex, camera, view.RenderTarget,
                        viewport, view.Scissor, view.ColorLoadOperation, view.ColorStoreOperation, view.ClearColor, view.Label,
                        ref submitted, ref culled, ref reordered, ref batches, ref draws, ref textureTransitions,
                        ref filterTransitions, ref blendTransitions, ref shaderTransitions, ref pipelineTransitions, ref uploadedBytes, ref uploadRanges, ref patchedInstances, ref spatialCandidates,
                        ref viewPlanningMilliseconds, ref spatialQueryMilliseconds, ref orderingMilliseconds, ref uploadPlanningMilliseconds,
                        ref retainedLogicalSprites, ref renderChunkCount, ref submittedRenderChunks, ref chunkTests,
                        ref preparedLayerSpans, ref singletonBatches, ref largestBatchSize, ref chunkBoundsRefitLeaves, ref chunkBoundsRefitNodes);
                }
            }

            SetStatistics(new SpriteRendererStatistics2D(
                submitted,
                submitted,
                culled,
                reordered,
                batches,
                draws,
                textureTransitions,
                filterTransitions,
                blendTransitions,
                shaderTransitions,
                pipelineTransitions,
                SpriteGpuInstance2D.SizeInBytes,
                uploadedBytes,
                uploadRanges,
                _retainedInstances.RetainedGpuBytes,
                viewCount,
                spriteSnapshot.PublicationVersion,
                worldSnapshot.PublicationVersion,
                _planner.LastWorldLookupSlotCount,
                _planner.LastWorldLookupFullScan,
                patchedInstances,
                spatialCandidates,
                _planner.SpatialFineCellCount,
                _planner.SpatialCoarseCellCount,
                _planner.SpatialLargeObjectCount,
                _planner.LastSpriteChangeRecordCount,
                _planner.LastSpriteChangedSlotCount,
                _planner.LastSpriteSkippedPublications,
                _planner.LastSpriteHistoryGap,
                _planner.LastSpriteFullRebuild,
                snapshotApplyMilliseconds,
                viewPlanningMilliseconds,
                spatialQueryMilliseconds,
                orderingMilliseconds,
                uploadPlanningMilliseconds,
                retainedLogicalSprites,
                renderChunkCount,
                submittedRenderChunks,
                chunkTests,
                _visualAnimationsGpu.UploadedStateBytes,
                _visualAnimationsGpu.UploadedStateRanges,
                _visualAnimationsGpu.ActiveStateHighWater,
                preparedLayerSpans,
                singletonBatches,
                largestBatchSize,
                chunkBoundsRefitLeaves,
                chunkBoundsRefitNodes));
        }
        finally
        {
            Interlocked.CompareExchange(ref _recordingState, 0, 1);
        }
    }

    internal void PrepareLayeredFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context, bool preparePrimaryView = true)
    {
        using var sceneSnapshot = _scene.AcquireSnapshot();
        PrepareLayeredFrame(encoder, context, in sceneSnapshot, preparePrimaryView);
    }

    internal void PrepareLayeredFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context, in SceneSnapshotLease2D sceneSnapshot, bool preparePrimaryView = true)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        var previousState = Interlocked.CompareExchange(ref _recordingState, 1, 0);
        if (previousState < 0) throw new ObjectDisposedException(nameof(SpriteRenderer2D));
        if (previousState != 0) throw new InvalidOperationException("SpriteRenderer2D cannot prepare a layered frame concurrently.");
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context));
            if (context.FrameNumber < 0) throw new ArgumentOutOfRangeException(nameof(context));

            _retainedInstances.BeginFrame();
            _layeredElapsedSeconds = _sprites.VisualAnimations.CurrentTimeSeconds;
            // Stage 8.4/9.4: every camera reuses the same camera-independent retained master mirror.
            _retainedInstances.ConfigureViewCount(1);
            TextureAssets?.ProcessGpuUploads();
            using var spriteSnapshot = _sprites.AcquireSnapshot();
            var applyStart = Stopwatch.GetTimestamp();
            var worldSnapshot = sceneSnapshot.World;
            lock (_plannerGate)
            {
                _planner.BeginFrame(in worldSnapshot);
                _planner.ApplySnapshot(spriteSnapshot);
            }
            RefreshVisualAnimationGpuResources();
            _layeredSnapshotApplyMilliseconds = ElapsedMilliseconds(applyStart);
            Textures.RecordPendingMipmaps(encoder, context.ContextGeneration);

            _layeredSpritePublication = spriteSnapshot.PublicationVersion;
            _layeredWorldPublication = worldSnapshot.PublicationVersion;
            _layeredSubmitted = _layeredBatches = _layeredDraws = 0;
            _layeredTextureTransitions = _layeredFilterTransitions = _layeredBlendTransitions = 0;
            _layeredShaderTransitions = _layeredPipelineTransitions = 0;
            _layeredViewCount = _layeredCulled = _layeredReordered = 0;
            _layeredPatchedInstances = _layeredSpatialCandidates = 0;
            _layeredUploadedBytes = _layeredUploadRanges = 0;
            _layeredRetainedLogicalSprites = _layeredRenderChunkCount = 0;
            _layeredSubmittedRenderChunks = _layeredChunkTests = 0;
            _layeredPreparedLayerSpans = _layeredSingletonBatches = _layeredLargestBatchSize = 0;
            _layeredChunkBoundsRefitLeaves = _layeredChunkBoundsRefitNodes = 0;
            _layeredViewPlanningMilliseconds = _layeredUploadPlanningMilliseconds = 0d;
            _layeredSpatialQueryMilliseconds = _layeredOrderingMilliseconds = 0d;
            _layeredPrepared = true;

            if (preparePrimaryView)
            {
                PrepareLayeredView(
                    0,
                    sceneSnapshot.Camera,
                    default,
                    new RhiViewport2D(0, 0, context.PixelWidth, context.PixelHeight),
                    null,
                    context.FrameNumber);
            }
        }
        catch
        {
            _layeredPrepared = false;
            Interlocked.CompareExchange(ref _recordingState, 0, 1);
            throw;
        }
    }

    /// <summary>
    /// Selects the next camera-stack view while reusing the same retained world-order GPU mirror.
    /// Only camera visibility spans/uniform state are view-specific.
    /// </summary>
    internal void PrepareLayeredView(
        int viewSlot,
        in CameraSnapshot2D camera,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        long frameNumber,
        uint stencilReference = 0)
    {
        if (!_layeredPrepared) throw new InvalidOperationException("Call PrepareLayeredFrame before selecting a sprite render view.");
        if ((uint)viewSlot >= (uint)_maximumViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        if (frameNumber < 0) throw new ArgumentOutOfRangeException(nameof(frameNumber));
        ValidateRenderTarget(renderTarget);
        viewport.Validate();
        if (viewport.Width <= 0f || viewport.Height <= 0f) throw new ArgumentOutOfRangeException(nameof(viewport));
        scissor?.Validate();

        _layeredRenderTarget = renderTarget;
        _layeredViewport = viewport;
        _layeredScissor = scissor;
        _layeredStencilReference = stencilReference;

        var cameraView = camera.CreateView(new Vector2(viewport.Width, viewport.Height), 1f);
        var pixelToClip = Matrix3x2.CreateScale(2f / viewport.Width, -2f / viewport.Height) * Matrix3x2.CreateTranslation(-1f, 1f);
        var worldToClip = cameraView.WorldToPixels * pixelToClip;
        var uniform = new SpriteFrameUniform2D(
            new Vector4(worldToClip.M11, worldToClip.M21, worldToClip.M31, 0f),
            new Vector4(worldToClip.M12, worldToClip.M22, worldToClip.M32, 0f),
            new Vector4(viewport.Width, viewport.Height, 1f / viewport.Width, 1f / viewport.Height),
            new Vector4((float)_layeredElapsedSeconds, 0f, 0f, 0f));
        var frameSlot = (int)(frameNumber % _framesInFlight);
        _layeredUniformIndex = checked(viewSlot * _framesInFlight + frameSlot);
        _resources.WriteBuffer(_uniformBuffers[_layeredUniformIndex], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));

        var planningStart = Stopwatch.GetTimestamp();
        lock (_plannerGate) _layeredPlan = _planner.BuildView(viewSlot, cameraView, Textures.White);
        _layeredViewPlanningMilliseconds += ElapsedMilliseconds(planningStart);
        var uploadStart = Stopwatch.GetTimestamp();
        _layeredUpload = _retainedInstances.Prepare(
            0,
            frameNumber,
            _layeredPlan.Instances.AsSpan(0, _layeredPlan.RetainedInstanceCount),
            _layeredPlan.PatchIndices.AsSpan(0, _layeredPlan.PatchCount),
            _layeredPlan.PatchCount,
            _layeredPlan.PlanVersion,
            _layeredPlan.StructureVersion);
        _layeredUploadPlanningMilliseconds += ElapsedMilliseconds(uploadStart);
        PrepareLayeredDrawSignatures();
        _layeredPassStateValid = false;

        _layeredViewCount++;
        _layeredCulled = checked(_layeredCulled + _layeredPlan.CulledCount);
        _layeredReordered = checked(_layeredReordered + _layeredPlan.ReorderedCount);
        _layeredPatchedInstances = Math.Max(_layeredPatchedInstances, _layeredPlan.PatchedInstanceCount);
        _layeredSpatialCandidates = checked(_layeredSpatialCandidates + _layeredPlan.SpatialCandidateCount);
        _layeredUploadedBytes = checked(_layeredUploadedBytes + _layeredUpload.UploadedBytes);
        _layeredUploadRanges = checked(_layeredUploadRanges + _layeredUpload.UploadRangeCount);
        _layeredRetainedLogicalSprites = Math.Max(_layeredRetainedLogicalSprites, _layeredPlan.RetainedInstanceCount);
        _layeredRenderChunkCount = Math.Max(_layeredRenderChunkCount, _layeredPlan.RenderChunkCount);
        _layeredSubmittedRenderChunks = checked(_layeredSubmittedRenderChunks + _layeredPlan.SubmittedRenderChunkCount);
        _layeredChunkTests = checked(_layeredChunkTests + _layeredPlan.ChunkTests);
        _layeredPreparedLayerSpans = Math.Max(_layeredPreparedLayerSpans, _layeredPlan.LayerSpanCount);
        _layeredChunkBoundsRefitLeaves = Math.Max(_layeredChunkBoundsRefitLeaves, _layeredPlan.ChunkBoundsRefitLeaves);
        _layeredChunkBoundsRefitNodes = Math.Max(_layeredChunkBoundsRefitNodes, _layeredPlan.ChunkBoundsRefitNodes);
        _layeredSpatialQueryMilliseconds += _layeredPlan.SpatialQueryMilliseconds;
        _layeredOrderingMilliseconds += _layeredPlan.OrderingMilliseconds;
    }

    internal void CollectPreparedLayers(HashSet<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!_layeredPrepared || _layeredViewCount == 0) throw new InvalidOperationException("Prepare a sprite render view before collecting layers.");
        for (var index = 0; index < _layeredPlan.LayerSpanCount; index++) destination.Add(_layeredPlan.LayerSpans[index].Layer);
    }

    internal int PreparedLayerCount => _layeredPrepared && _layeredViewCount != 0 ? _layeredPlan.LayerSpanCount : 0;

    internal int GetPreparedLayer(int index)
    {
        if (!_layeredPrepared || _layeredViewCount == 0) throw new InvalidOperationException("Prepare a sprite render view before reading layers.");
        if ((uint)index >= (uint)_layeredPlan.LayerSpanCount) throw new ArgumentOutOfRangeException(nameof(index));
        return _layeredPlan.LayerSpans[index].Layer;
    }

    internal bool RecordPreparedLayer(
        RhiCommandEncoder2D encoder,
        int layer,
        RhiLoadOperation2D loadOperation,
        RhiStoreOperation2D storeOperation,
        ColorRgba2D clearColor)
    {
        if (!_layeredPrepared || _layeredViewCount == 0) throw new InvalidOperationException("Prepare a sprite render view before recording layers.");
        if (!TryFindPreparedLayerSpan(layer, out var span)) return false;
        var useStencil = _layeredStencilReference != 0;
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(_layeredRenderTarget, loadOperation, storeOperation, clearColor,
            useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard, useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard, label: $"sprite-layer-{layer}"));
        _layeredPassStateValid = false;
        RecordPreparedBatchRange(pass, span.FirstBatch, span.FirstBatch + span.BatchCount);
        return true;
    }

    /// <summary>Compatibility layer-addressed entry point. Unified rendering uses ordinal O(1) dispatch below.</summary>
    internal bool RecordPreparedLayer(RhiRenderPassEncoder2D pass, int layer)
    {
        if (!_layeredPrepared || _layeredViewCount == 0) throw new InvalidOperationException("Prepare a sprite render view before recording layers.");
        if (!TryFindPreparedLayerSpan(layer, out var span)) return false;
        _layeredPassStateValid = false;
        RecordPreparedBatchRange(pass, span.FirstBatch, span.FirstBatch + span.BatchCount);
        return true;
    }

    /// <summary>Stage 11.3 canonical direct prepared-layer ordinal -> batch span entry point.</summary>
    internal bool RecordPreparedLayerAt(RhiRenderPassEncoder2D pass, int preparedLayerIndex, bool preserveSpritePassState)
        => RecordPreparedLayerRun(pass, preparedLayerIndex, 1, preserveSpritePassState);

    /// <summary>
    /// Records a consecutive run of prepared sprite layers without re-entering layer lookup. The unified queue
    /// uses this for adjacent sprite-only layers, allowing compatible cross-layer batches to collapse into one draw.
    /// </summary>
    internal bool RecordPreparedLayerRun(RhiRenderPassEncoder2D pass, int firstPreparedLayerIndex, int layerCount, bool preserveSpritePassState)
    {
        if (!_layeredPrepared || _layeredViewCount == 0) throw new InvalidOperationException("Prepare a sprite render view before recording layers.");
        if (layerCount <= 0 || (uint)firstPreparedLayerIndex >= (uint)_layeredPlan.LayerSpanCount) return false;
        var endLayerIndex = checked(firstPreparedLayerIndex + layerCount);
        if (endLayerIndex > _layeredPlan.LayerSpanCount) return false;
        if (!preserveSpritePassState) _layeredPassStateValid = false;

        var firstSpan = _layeredPlan.LayerSpans[firstPreparedLayerIndex];
        var lastSpan = _layeredPlan.LayerSpans[endLayerIndex - 1];
        var firstBatch = firstSpan.FirstBatch;
        var lastBatch = checked(lastSpan.FirstBatch + lastSpan.BatchCount);
        RecordPreparedBatchRange(pass, firstBatch, lastBatch);
        return true;
    }

    private bool TryFindPreparedLayerSpan(int layer, out SpriteLayerBatchSpan2D span)
    {
        // Compatibility callers address a layer by value. Keep this logarithmic and allocation-free;
        // the canonical UnifiedRenderQueue2D carries the layer ordinal and never enters this search.
        var lo = 0;
        var hi = _layeredPlan.LayerSpanCount - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            var candidate = _layeredPlan.LayerSpans[mid];
            if (candidate.Layer < layer) lo = mid + 1;
            else if (candidate.Layer > layer) hi = mid - 1;
            else { span = candidate; return true; }
        }
        span = default;
        return false;
    }

    private void PrepareLayeredDrawSignatures()
    {
        if (_layeredPreparedDraws.Length < _layeredPlan.BatchCount)
        {
            var capacity = Math.Max(16, _layeredPreparedDraws.Length);
            while (capacity < _layeredPlan.BatchCount) capacity = checked(capacity * 2);
            Array.Resize(ref _layeredPreparedDraws, capacity);
        }
        var colorFormat = ResolveTargetFormat(_layeredRenderTarget);
        var useStencil = _layeredStencilReference != 0;
        for (var batchIndex = 0; batchIndex < _layeredPlan.BatchCount; batchIndex++)
        {
            var batch = _layeredPlan.Batches[batchIndex];
            _layeredPreparedDraws[batchIndex] = new PreparedSpriteDraw2D(
                batch,
                GetPipeline(batch.BlendMode, batch.ShaderVariant, colorFormat, useStencil),
                GetBindGroup(batch.Texture, batch.Sampling, _layeredUniformIndex),
                checked(_layeredUpload.BaseOffset + batch.Start * SpriteGpuInstance2D.SizeInBytes),
                checked(batch.Count * SpriteGpuInstance2D.SizeInBytes));
        }
    }

    private void RecordPreparedBatchRange(RhiRenderPassEncoder2D pass, int first, int last)
    {
        var useStencil = _layeredStencilReference != 0;
        if (!_layeredPassStateValid)
        {
            pass.SetViewport(_layeredViewport);
            if (_layeredScissor is { } scissor) pass.SetScissorRect(scissor); else pass.DisableScissor();
            if (useStencil) pass.SetStencilReference(_layeredStencilReference);
        }

        var currentPipeline = _layeredPassStateValid ? _layeredRecordedPipeline : RhiResourceHandle2D.Invalid;
        var currentBindGroup = _layeredPassStateValid ? _layeredRecordedBindGroup : RhiResourceHandle2D.Invalid;
        var previousBatch = _layeredPassStateValid ? _layeredRecordedPreviousBatch : null;
        var batchIndex = first;
        while (batchIndex < last)
        {
            ref readonly var prepared = ref _layeredPreparedDraws[batchIndex];
            var batch = prepared.Batch;
            var runEnd = batchIndex + 1;
            var instanceCount = batch.Count;
            var instanceByteSize = prepared.InstanceByteSize;
            while (runEnd < last)
            {
                ref readonly var next = ref _layeredPreparedDraws[runEnd];
                if (!CanMergePreparedDraws(prepared, next, prepared.InstanceByteOffset, instanceByteSize)) break;
                instanceCount = checked(instanceCount + next.Batch.Count);
                instanceByteSize = checked(instanceByteSize + next.InstanceByteSize);
                runEnd++;
            }

            if (prepared.Pipeline != currentPipeline)
            {
                pass.SetPipeline(prepared.Pipeline);
                pass.SetVertexBuffer(0, _quadBuffer, 0, 4 * Marshal.SizeOf<UnitQuadVertex2D>());
                currentPipeline = prepared.Pipeline;
                currentBindGroup = RhiResourceHandle2D.Invalid;
                _layeredPipelineTransitions++;
            }
            pass.SetVertexBuffer(1, _layeredUpload.Buffer, prepared.InstanceByteOffset, instanceByteSize);
            if (prepared.BindGroup != currentBindGroup)
            {
                pass.SetBindGroup(prepared.BindGroup);
                currentBindGroup = prepared.BindGroup;
            }
            if (previousBatch is { } previous)
            {
                if (previous.Texture != batch.Texture) _layeredTextureTransitions++;
                if (previous.Sampling != batch.Sampling) _layeredFilterTransitions++;
                if (previous.BlendMode != batch.BlendMode) _layeredBlendTransitions++;
                if (previous.ShaderVariant != batch.ShaderVariant) _layeredShaderTransitions++;
            }
            previousBatch = _layeredPreparedDraws[runEnd - 1].Batch;
            pass.Draw(4, instanceCount);
            _layeredSubmitted = checked(_layeredSubmitted + instanceCount);
            if (instanceCount == 1) _layeredSingletonBatches++;
            _layeredLargestBatchSize = Math.Max(_layeredLargestBatchSize, instanceCount);
            _layeredBatches++;
            _layeredDraws++;
            batchIndex = runEnd;
        }

        _layeredRecordedPipeline = currentPipeline;
        _layeredRecordedBindGroup = currentBindGroup;
        _layeredRecordedPreviousBatch = previousBatch;
        _layeredPassStateValid = true;
    }

    private static bool CanMergePreparedDraws(
        in PreparedSpriteDraw2D first,
        in PreparedSpriteDraw2D next,
        int runByteOffset,
        int runByteSize)
        => first.Pipeline == next.Pipeline &&
           first.BindGroup == next.BindGroup &&
           next.InstanceByteOffset == checked(runByteOffset + runByteSize);

    internal void EndLayeredFrame()
    {
        if (!_layeredPrepared) return;
        _layeredPrepared = false;
        try
        {
            SetStatistics(new SpriteRendererStatistics2D(
                _layeredSubmitted,
                _layeredSubmitted,
                _layeredCulled,
                _layeredReordered,
                _layeredBatches,
                _layeredDraws,
                _layeredTextureTransitions,
                _layeredFilterTransitions,
                _layeredBlendTransitions,
                _layeredShaderTransitions,
                _layeredPipelineTransitions,
                SpriteGpuInstance2D.SizeInBytes,
                _layeredUploadedBytes,
                _layeredUploadRanges,
                _retainedInstances.RetainedGpuBytes,
                _layeredViewCount,
                _layeredSpritePublication,
                _layeredWorldPublication,
                _planner.LastWorldLookupSlotCount,
                _planner.LastWorldLookupFullScan,
                _layeredPatchedInstances,
                _layeredSpatialCandidates,
                _planner.SpatialFineCellCount,
                _planner.SpatialCoarseCellCount,
                _planner.SpatialLargeObjectCount,
                _planner.LastSpriteChangeRecordCount,
                _planner.LastSpriteChangedSlotCount,
                _planner.LastSpriteSkippedPublications,
                _planner.LastSpriteHistoryGap,
                _planner.LastSpriteFullRebuild,
                _layeredSnapshotApplyMilliseconds,
                _layeredViewPlanningMilliseconds,
                _layeredSpatialQueryMilliseconds,
                _layeredOrderingMilliseconds,
                _layeredUploadPlanningMilliseconds,
                _layeredRetainedLogicalSprites,
                _layeredRenderChunkCount,
                _layeredSubmittedRenderChunks,
                _layeredChunkTests,
                _visualAnimationsGpu.UploadedStateBytes,
                _visualAnimationsGpu.UploadedStateRanges,
                _visualAnimationsGpu.ActiveStateHighWater,
                _layeredPreparedLayerSpans,
                _layeredSingletonBatches,
                _layeredLargestBatchSize,
                _layeredChunkBoundsRefitLeaves,
                _layeredChunkBoundsRefitNodes));
        }
        finally
        {
            Interlocked.CompareExchange(ref _recordingState, 0, 1);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        var previousState = Interlocked.CompareExchange(ref _recordingState, -1, 0);
        if (previousState < 0) return;
        if (previousState != 0)
            throw new InvalidOperationException("SpriteRenderer2D cannot be disposed while a frame is being recorded.");
        _disposed = true;
        _sprites.Published -= OnInvalidated;
        _scene.World.Published -= OnInvalidated;
        _scene.CameraPublished -= OnSceneCameraPublished;
        ClearViewCameraSubscriptions();
        Textures.Changed -= OnInvalidated;
        Textures.Destroying -= OnTextureDestroying;
        foreach (var bindGroup in _bindGroups.Values)
            if (_resources.IsAlive(bindGroup)) _resources.Destroy(bindGroup);
        _bindGroups.Clear();
        VisualMotions.Dispose();
        _visualAnimationsGpu.Dispose();
        _retainedInstances.Dispose();
        foreach (var pipeline in _pipelines)
            if (_resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
        foreach (var fragmentShader in _fragmentShaders)
            if (_resources.IsAlive(fragmentShader)) _resources.Destroy(fragmentShader);
        foreach (var uniformBuffer in _uniformBuffers)
            if (_resources.IsAlive(uniformBuffer)) _resources.Destroy(uniformBuffer);
        if (_resources.IsAlive(_quadBuffer)) _resources.Destroy(_quadBuffer);
        if (_ownsTextures) Textures.Dispose();
        Invalidated = null;
    }

    private void RecordView(
        RhiCommandEncoder2D encoder,
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        RhiLoadOperation2D loadOperation,
        RhiStoreOperation2D storeOperation,
        ColorRgba2D clearColor,
        string label,
        ref int submitted,
        ref int culled,
        ref int reordered,
        ref int batches,
        ref int draws,
        ref int textureTransitions,
        ref int filterTransitions,
        ref int blendTransitions,
        ref int shaderTransitions,
        ref int pipelineTransitions,
        ref int uploadedBytes,
        ref int uploadRanges,
        ref int patchedInstances,
        ref int spatialCandidates,
        ref double viewPlanningMilliseconds,
        ref double spatialQueryMilliseconds,
        ref double orderingMilliseconds,
        ref double uploadPlanningMilliseconds,
        ref int retainedLogicalSprites,
        ref int renderChunkCount,
        ref int submittedRenderChunks,
        ref int chunkTests,
        ref int preparedLayerSpans,
        ref int singletonBatches,
        ref int largestBatchSize,
        ref int chunkBoundsRefitLeaves,
        ref int chunkBoundsRefitNodes)
    {
        var cameraView = camera.CreateView(new Vector2(viewport.Width, viewport.Height), 1f);
        var pixelToClip = Matrix3x2.CreateScale(2f / viewport.Width, -2f / viewport.Height)
                        * Matrix3x2.CreateTranslation(-1f, 1f);
        var worldToClip = cameraView.WorldToPixels * pixelToClip;
        var uniform = new SpriteFrameUniform2D(
            new Vector4(worldToClip.M11, worldToClip.M21, worldToClip.M31, 0f),
            new Vector4(worldToClip.M12, worldToClip.M22, worldToClip.M32, 0f),
            new Vector4(viewport.Width, viewport.Height, 1f / viewport.Width, 1f / viewport.Height),
            new Vector4((float)_sprites.VisualAnimations.CurrentTimeSeconds, 0f, 0f, 0f));
        var frameSlot = (int)(context.FrameNumber % _framesInFlight);
        var uniformIndex = checked(viewSlot * _framesInFlight + frameSlot);
        _resources.WriteBuffer(_uniformBuffers[uniformIndex], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));

        var viewPlanStart = Stopwatch.GetTimestamp();
        SpriteRenderPlan2D plan;
        lock (_plannerGate) plan = _planner.BuildView(viewSlot, cameraView, Textures.White);
        viewPlanningMilliseconds += ElapsedMilliseconds(viewPlanStart);
        spatialQueryMilliseconds += plan.SpatialQueryMilliseconds;
        orderingMilliseconds += plan.OrderingMilliseconds;
        retainedLogicalSprites = Math.Max(retainedLogicalSprites, plan.RetainedInstanceCount);
        renderChunkCount = Math.Max(renderChunkCount, plan.RenderChunkCount);
        submittedRenderChunks = checked(submittedRenderChunks + plan.SubmittedRenderChunkCount);
        chunkTests = checked(chunkTests + plan.ChunkTests);
        preparedLayerSpans = Math.Max(preparedLayerSpans, plan.LayerSpanCount);
        singletonBatches = checked(singletonBatches + plan.SingletonBatchCount);
        largestBatchSize = Math.Max(largestBatchSize, plan.LargestBatchSize);
        chunkBoundsRefitLeaves = Math.Max(chunkBoundsRefitLeaves, plan.ChunkBoundsRefitLeaves);
        chunkBoundsRefitNodes = Math.Max(chunkBoundsRefitNodes, plan.ChunkBoundsRefitNodes);
        var uploadPlanStart = Stopwatch.GetTimestamp();
        var upload = _retainedInstances.Prepare(
            0,
            context.FrameNumber,
            plan.Instances.AsSpan(0, plan.RetainedInstanceCount),
            plan.PatchIndices.AsSpan(0, plan.PatchCount),
            plan.PatchCount,
            plan.PlanVersion,
            plan.StructureVersion);
        uploadPlanningMilliseconds += ElapsedMilliseconds(uploadPlanStart);
        patchedInstances = Math.Max(patchedInstances, plan.PatchedInstanceCount);
        spatialCandidates = checked(spatialCandidates + plan.SpatialCandidateCount);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
            renderTarget,
            loadOperation,
            storeOperation,
            clearColor,
            label: label));
        pass.SetViewport(viewport);
        if (scissor is { } scissorRect) pass.SetScissorRect(scissorRect);
        else pass.DisableScissor();

        if (plan.InstanceCount > 0)
        {
            var colorFormat = ResolveTargetFormat(renderTarget);
            var currentPipeline = RhiResourceHandle2D.Invalid;
            var currentBindGroup = RhiResourceHandle2D.Invalid;
            for (var batchIndex = 0; batchIndex < plan.BatchCount; batchIndex++)
            {
                var batch = plan.Batches[batchIndex];
                var pipeline = GetPipeline(batch.BlendMode, batch.ShaderVariant, colorFormat);
                if (pipeline != currentPipeline)
                {
                    pass.SetPipeline(pipeline);
                    pass.SetVertexBuffer(0, _quadBuffer, 0, 4 * Marshal.SizeOf<UnitQuadVertex2D>());
                    currentPipeline = pipeline;
                    currentBindGroup = RhiResourceHandle2D.Invalid;
                    pipelineTransitions++;
                }
                var byteOffset = checked(upload.BaseOffset + batch.Start * SpriteGpuInstance2D.SizeInBytes);
                var byteSize = checked(batch.Count * SpriteGpuInstance2D.SizeInBytes);
                pass.SetVertexBuffer(1, upload.Buffer, byteOffset, byteSize);
                var bindGroup = GetBindGroup(batch.Texture, batch.Sampling, uniformIndex);
                if (bindGroup != currentBindGroup)
                {
                    pass.SetBindGroup(bindGroup);
                    currentBindGroup = bindGroup;
                }
                pass.Draw(4, batch.Count);
            }
        }

        submitted = checked(submitted + plan.InstanceCount);
        culled = checked(culled + plan.CulledCount);
        reordered = checked(reordered + plan.ReorderedCount);
        batches = checked(batches + plan.BatchCount);
        draws = checked(draws + plan.BatchCount);
        textureTransitions = checked(textureTransitions + plan.TextureTransitions);
        filterTransitions = checked(filterTransitions + plan.FilterTransitions);
        blendTransitions = checked(blendTransitions + plan.BlendTransitions);
        shaderTransitions = checked(shaderTransitions + plan.ShaderTransitions);
        uploadedBytes = checked(uploadedBytes + upload.UploadedBytes);
        uploadRanges = checked(uploadRanges + upload.UploadRangeCount);
    }

    private (int Width, int Height) ResolveTargetDimensions(RhiResourceHandle2D renderTarget, int surfaceWidth, int surfaceHeight)
    {
        if (!renderTarget.IsValid) return (surfaceWidth, surfaceHeight);
        ValidateRenderTarget(renderTarget);
        var target = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(renderTarget);
        var color = _resources.GetDescriptor<RhiTextureDescriptor2D>(target.ColorTexture);
        ValidateSpriteColorFormat(color.Format);
        return (color.Width, color.Height);
    }

    private RhiTextureFormat2D ResolveTargetFormat(RhiResourceHandle2D renderTarget)
    {
        if (!renderTarget.IsValid) return RhiTextureFormat2D.Rgba8Unorm;
        var target = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(renderTarget);
        var format = _resources.GetDescriptor<RhiTextureDescriptor2D>(target.ColorTexture).Format;
        ValidateSpriteColorFormat(format);
        return format;
    }

    private RhiResourceHandle2D GetPipeline(SpriteBlendMode2D blendMode, SpriteShaderVariant2D shaderVariant, RhiTextureFormat2D colorFormat, bool stencil = false)
    {
        ValidateSpriteColorFormat(colorFormat);
        if (!Enum.IsDefined(shaderVariant)) throw new ArgumentOutOfRangeException(nameof(shaderVariant));
        var pipeline = (stencil ? _stencilPipelines : _pipelines)[(int)blendMode, (int)colorFormat, (int)shaderVariant];
        if (!pipeline.IsValid) throw new InvalidOperationException($"Sprite pipeline is unavailable for {shaderVariant}/{blendMode}/{colorFormat}.");
        return pipeline;
    }

    private static void ValidateSpriteColorFormat(RhiTextureFormat2D format)
    {
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException($"SpriteRenderer2D supports Rgba8Unorm and Rgba8UnormSrgb color targets; received {format}.");
    }

    private static RhiBlendState2D ResolveBlendState(SpriteBlendMode2D mode) => mode switch
    {
        SpriteBlendMode2D.PremultipliedAlpha => RhiBlendState2D.PremultipliedAlpha,
        SpriteBlendMode2D.Opaque => RhiBlendState2D.Opaque,
        SpriteBlendMode2D.Cutout => RhiBlendState2D.Opaque,
        SpriteBlendMode2D.Additive => RhiBlendState2D.Additive,
        SpriteBlendMode2D.Multiply => RhiBlendState2D.Multiply,
        SpriteBlendMode2D.Screen => RhiBlendState2D.Screen,
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private void ValidateRenderTarget(RhiResourceHandle2D renderTarget)
    {
        if (!renderTarget.IsValid) return;
        if (renderTarget.Kind != RhiResourceKind2D.RenderTarget || !_resources.IsAlive(renderTarget))
            throw new InvalidOperationException($"Sprite render target is stale or invalid: {renderTarget}.");
    }

    private static void ValidateViewport(in RhiViewport2D viewport, int targetWidth, int targetHeight)
    {
        viewport.Validate();
        if (viewport.Width <= 0f || viewport.Height <= 0f || viewport.X < 0f || viewport.Y < 0f ||
            viewport.X + viewport.Width > targetWidth || viewport.Y + viewport.Height > targetHeight)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Sprite render viewport must be positive and fully contained in the target.");
    }

    private static void ValidateScissor(in RhiScissorRect2D scissor, int targetWidth, int targetHeight)
    {
        scissor.Validate();
        if (scissor.Width <= 0 || scissor.Height <= 0 || scissor.Width > targetWidth || scissor.Height > targetHeight ||
            scissor.X > targetWidth - scissor.Width || scissor.Y > targetHeight - scissor.Height)
            throw new ArgumentOutOfRangeException(nameof(scissor), "Sprite scissor must be positive and fully contained in the target.");
    }

    private RhiResourceHandle2D GetBindGroup(SpriteTextureHandle2D texture, SpriteSampling2D sampling, int uniformIndex)
    {
        if (!texture.IsValid) texture = Textures.White;
        var key = new BindGroupKey(texture, sampling, uniformIndex);
        if (_bindGroups.TryGetValue(key, out var existing) && _resources.IsAlive(existing)) return existing;
        var group = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, Textures.ResolveTexture(texture), Textures.ResolveSampler(sampling)),
             new RhiTextureBinding2D(3, _visualAnimationsGpu.ClipTexture, Textures.ResolveSampler(SpriteSampling2D.Nearest)),
             new RhiTextureBinding2D(4, _visualAnimationsGpu.StateTexture, Textures.ResolveSampler(SpriteSampling2D.Nearest))],
            [new RhiUniformBufferBinding2D(1, _uniformBuffers[uniformIndex], 0, Marshal.SizeOf<SpriteFrameUniform2D>()),
             new RhiUniformBufferBinding2D(2, VisualMotions.Buffer, 0, SpriteVisualMotionRegistry2D.MaximumProfiles * SpriteVisualMotionGpuProfile2D.SizeInBytes)],
            $"sprite-bind-{texture.Index}-{sampling}-{uniformIndex}"));
        _bindGroups[key] = group;
        return group;
    }

    private void RefreshVisualAnimationGpuResources()
    {
        if (!_visualAnimationsGpu.Flush()) return;
        // Bind groups capture concrete texture handles. Clip-bank or state-texture growth is a cold-path
        // resource change, so retire the old groups once instead of paying dynamic lookup/branching per draw.
        foreach (var bindGroup in _bindGroups.Values)
            if (_resources.IsAlive(bindGroup)) _resources.Destroy(bindGroup);
        _bindGroups.Clear();
        _visualAnimationsGpu.ReleaseSupersededResources();
    }

    private void OnTextureDestroying(SpriteTextureHandle2D texture)
    {
        if (_disposed) return;
        if (Volatile.Read(ref _recordingState) != 0)
            throw new InvalidOperationException("Sprite textures cannot be destroyed while a frame is being recorded or the renderer is being disposed.");
        var keys = new List<BindGroupKey>();
        foreach (var pair in _bindGroups)
            if (pair.Key.Texture == texture) keys.Add(pair.Key);
        foreach (var key in keys)
        {
            var handle = _bindGroups[key];
            if (_resources.IsAlive(handle)) _resources.Destroy(handle);
            _bindGroups.Remove(key);
        }
    }

    private void RefreshViewCameraSubscriptions(ReadOnlySpan<SpriteRenderView2D> current)
    {
        // SetRenderViews and primary-camera replacement are cold paths. Keeping the actual
        // subscription set avoids the old identity-inference bug where a camera that used to be
        // primary became an independent custom-view camera but never acquired Changed tracking.
        lock (_viewCameraSubscriptionGate)
        {
            var sceneCamera = _scene.Camera;
            var desired = new HashSet<Camera2D>();
            for (var index = 0; index < current.Length; index++)
                if (!ReferenceEquals(current[index].Camera, sceneCamera)) desired.Add(current[index].Camera);

            foreach (var camera in _viewCameraSubscriptions)
                if (!desired.Contains(camera)) camera.Changed -= OnInvalidated;
            foreach (var camera in desired)
                if (!_viewCameraSubscriptions.Contains(camera)) camera.Changed += OnInvalidated;

            _viewCameraSubscriptions.Clear();
            foreach (var camera in desired) _viewCameraSubscriptions.Add(camera);
            Volatile.Write(ref _viewSubscriptionSceneCamera, sceneCamera);
        }
    }

    private void ClearViewCameraSubscriptions()
    {
        lock (_viewCameraSubscriptionGate)
        {
            foreach (var camera in _viewCameraSubscriptions) camera.Changed -= OnInvalidated;
            _viewCameraSubscriptions.Clear();
        }
    }

    private void OnSceneCameraPublished(object? sender, EventArgs e)
    {
        // CameraPublished is hot while the primary camera moves, so do not rebuild a HashSet on
        // ordinary publications. Reconcile subscriptions only when primary-camera identity changed.
        var sceneCamera = _scene.Camera;
        if (!ReferenceEquals(sceneCamera, Volatile.Read(ref _viewSubscriptionSceneCamera)))
            RefreshViewCameraSubscriptions(Volatile.Read(ref _views));
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    private void SetStatistics(SpriteRendererStatistics2D value) { lock (_statisticsGate) _lastStatistics = value; }

    private readonly record struct PreparedSpriteDraw2D(
        SpriteBatch2D Batch,
        RhiResourceHandle2D Pipeline,
        RhiResourceHandle2D BindGroup,
        int InstanceByteOffset,
        int InstanceByteSize);

    private readonly record struct BindGroupKey(SpriteTextureHandle2D Texture, SpriteSampling2D Sampling, int UniformIndex);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct UnitQuadVertex2D(float x, float y)
    {
        public readonly float X = x;
        public readonly float Y = y;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SpriteFrameUniform2D(Vector4 clipRowX, Vector4 clipRowY, Vector4 viewport, Vector4 time)
    {
        public Vector4 ClipRowX = clipRowX;
        public Vector4 ClipRowY = clipRowY;
        public Vector4 Viewport = viewport;
        public Vector4 Time = time;
    }

    private const string VertexShaderSource = """
        #version 300 es
        precision highp float;
        precision highp int;
        layout(location=0) in vec2 aCorner;
        layout(location=1) in vec3 iRowX;
        layout(location=2) in vec3 iRowY;
        layout(location=3) in vec4 iUvRect;
        layout(location=4) in vec4 iColor;
        layout(location=5) in uint iFlags;
        layout(location=6) in float iAlphaCutoff;
        layout(location=7) in uint iTextureLayerMotion;
        layout(location=8) in uint iVisualAnimationState;
        layout(std140) uniform SpriteFrame {
            vec4 uClipRowX;
            vec4 uClipRowY;
            vec4 uViewport;
            vec4 uTime;
        };
        struct SpriteMotionProfile {
            vec4 Translation;
            vec4 RotationScale;
            vec4 ScaleFrequency;
        };
        layout(std140) uniform SpriteMotionProfiles {
            SpriteMotionProfile uMotionProfiles[8];
        };
        uniform highp sampler2DArray uAnimationClips;
        uniform highp sampler2DArray uAnimationStates;
        out vec2 vUv;
        out vec4 vColor;
        out float vAlphaCutoff;
        flat out uint vTextureLayer;

        const uint A2D_POSITION = 1u << 0u;
        const uint A2D_SIZE = 1u << 1u;
        const uint A2D_ROTATION = 1u << 2u;
        const uint A2D_OPACITY = 1u << 3u;
        const uint A2D_TINT = 1u << 4u;
        const uint A2D_UV = 1u << 5u;
        const uint A2D_PIVOT = 1u << 6u;
        const uint A2D_TRANSFORM = A2D_POSITION | A2D_SIZE | A2D_ROTATION | A2D_PIVOT;
        const int A2D_STATE_TEXELS = 5;

        struct A2dPose {
            vec2 position;
            vec2 size;
            float rotation;
            vec2 pivot;
            vec4 uv;
            vec4 tint;
            float opacity;
            uint sourceMask;
        };

        vec4 a2dSamplePreparedRow(int layer, int row, int x0, int x1, float fraction, uint stepMask, uint propertyBit) {
            vec4 a = texelFetch(uAnimationClips, ivec3(x0, row, layer), 0);
            if (x0 == x1 || fraction <= 0.000001 || (stepMask & propertyBit) != 0u) return a;
            vec4 b = texelFetch(uAnimationClips, ivec3(x1, row, layer), 0);
            return mix(a, b, fraction);
        }

        float a2dLocalTime(float clockStart, float localStart, float speed, float playing) {
            return localStart + (playing > 0.5 ? max(0.0, uTime.x - clockStart) * speed : 0.0);
        }

        A2dPose a2dSamplePose(int layer, float localTime, A2dPose basePose) {
            vec4 meta = texelFetch(uAnimationClips, ivec3(0, 6, layer), 0);
            float duration = max(meta.x, 0.000001);
            bool looped = meta.y > 0.5;
            uint packedMask = uint(meta.z + 0.5);
            uint mask = packedMask & 255u;
            uint stepMask = packedMask >> 8u;
            int sampleCount = max(int(meta.w + 0.5), 1);
            float t = looped ? mod(max(localTime, 0.0), duration) : clamp(localTime, 0.0, duration);
            float samplePosition = t / duration * float(max(sampleCount - 1, 0));
            int x0 = clamp(int(floor(samplePosition)), 0, sampleCount - 1);
            int x1 = min(x0 + 1, sampleCount - 1);
            float fraction = fract(samplePosition);

            A2dPose pose = basePose;
            pose.sourceMask = mask;
            if ((mask & A2D_POSITION) != 0u) pose.position = a2dSamplePreparedRow(layer, 0, x0, x1, fraction, stepMask, A2D_POSITION).xy;
            if ((mask & A2D_SIZE) != 0u) pose.size = max(a2dSamplePreparedRow(layer, 1, x0, x1, fraction, stepMask, A2D_SIZE).xy, vec2(0.000001));
            if ((mask & (A2D_ROTATION | A2D_PIVOT)) != 0u) {
                vec4 a = texelFetch(uAnimationClips, ivec3(x0, 2, layer), 0);
                bool interpolateRotation = (mask & A2D_ROTATION) != 0u && (stepMask & A2D_ROTATION) == 0u;
                bool interpolatePivot = (mask & A2D_PIVOT) != 0u && (stepMask & A2D_PIVOT) == 0u;
                vec4 b = a;
                if (x0 != x1 && fraction > 0.000001 && (interpolateRotation || interpolatePivot))
                    b = texelFetch(uAnimationClips, ivec3(x1, 2, layer), 0);
                if ((mask & A2D_ROTATION) != 0u) pose.rotation = mix(a.x, b.x, interpolateRotation ? fraction : 0.0);
                if ((mask & A2D_PIVOT) != 0u) pose.pivot = mix(a.yz, b.yz, interpolatePivot ? fraction : 0.0);
            }
            if ((mask & A2D_UV) != 0u) pose.uv = a2dSamplePreparedRow(layer, 3, x0, x1, fraction, stepMask, A2D_UV);
            if ((mask & A2D_TINT) != 0u) pose.tint = a2dSamplePreparedRow(layer, 4, x0, x1, fraction, stepMask, A2D_TINT);
            if ((mask & A2D_OPACITY) != 0u) pose.opacity = clamp(a2dSamplePreparedRow(layer, 5, x0, x1, fraction, stepMask, A2D_OPACITY).x, 0.0, 1.0);
            return pose;
        }

        A2dPose a2dBlendPose(A2dPose a, A2dPose b, float weight, uint mask) {
            A2dPose r = a;
            if ((mask & A2D_POSITION) != 0u) r.position = mix(a.position, b.position, weight);
            if ((mask & A2D_SIZE) != 0u) r.size = mix(a.size, b.size, weight);
            if ((mask & A2D_ROTATION) != 0u) r.rotation = mix(a.rotation, b.rotation, weight);
            if ((mask & A2D_PIVOT) != 0u) r.pivot = mix(a.pivot, b.pivot, weight);
            if ((mask & A2D_UV) != 0u) r.uv = mix(a.uv, b.uv, weight);
            if ((mask & A2D_TINT) != 0u) r.tint = mix(a.tint, b.tint, weight);
            if ((mask & A2D_OPACITY) != 0u) r.opacity = mix(a.opacity, b.opacity, weight);
            r.sourceMask = a.sourceMask | (b.sourceMask & mask);
            return r;
        }

        vec2 a2dMapAnimatedCornerPrepared(
            vec2 corner, A2dPose pose, vec2 poseCosSin, vec2 basePosition, vec2 baseSize, vec2 baseCosSin, vec2 basePivot) {
            vec2 local = (corner - pose.pivot) * pose.size;
            vec2 animated = vec2(
                local.x * poseCosSin.x - local.y * poseCosSin.y,
                local.x * poseCosSin.y + local.y * poseCosSin.x) + pose.position;
            vec2 d = animated - basePosition;
            vec2 unrotated = vec2(
                d.x * baseCosSin.x + d.y * baseCosSin.y,
                -d.x * baseCosSin.y + d.y * baseCosSin.x);
            vec2 baseCorner = unrotated / max(baseSize, vec2(0.000001)) + basePivot;
            vec3 p = vec3(baseCorner, 1.0);
            return vec2(dot(p, iRowX), dot(p, iRowY));
        }

        void main() {
            vec3 corner = vec3(aCorner, 1.0);
            vec2 world = vec2(dot(corner, iRowX), dot(corner, iRowY));
            vec2 transformedOrigin = vec2(iRowX.z, iRowY.z);
            vec4 animatedUv = iUvRect;
            vec4 animatedColor = iColor;
            bool visualAnimated = iVisualAnimationState != 0u;
            bool visualTransformAnimated = false;
            bool pixelSnapped = (iFlags & 8u) != 0u;
            A2dPose visualPose;
            vec2 visualPoseCosSin = vec2(1.0, 0.0);
            vec2 baseCosSin = vec2(1.0, 0.0);
            vec2 basePosition = vec2(0.0);
            vec2 baseSize = vec2(1.0);
            float baseRotation = 0.0;
            vec2 basePivot = vec2(0.0);
            if (visualAnimated) {
                int stateZero = int(iVisualAnimationState - 1u);
                ivec3 stateTextureSize = textureSize(uAnimationStates, 0);
                int statesPerRow = max(stateTextureSize.x / A2D_STATE_TEXELS, 1);
                int stateRow = stateZero / statesPerRow;
                int stateLayer = stateRow / max(stateTextureSize.y, 1);
                int stateY = stateRow - stateLayer * stateTextureSize.y;
                int stateX = (stateZero - stateRow * statesPerRow) * A2D_STATE_TEXELS;
                ivec3 stateAddress = ivec3(stateX, stateY, stateLayer);
                vec4 s0 = texelFetch(uAnimationStates, stateAddress + ivec3(0, 0, 0), 0);
                vec4 s1 = texelFetch(uAnimationStates, stateAddress + ivec3(1, 0, 0), 0);
                vec4 s2 = texelFetch(uAnimationStates, stateAddress + ivec3(2, 0, 0), 0);
                vec4 s3 = texelFetch(uAnimationStates, stateAddress + ivec3(3, 0, 0), 0);
                vec4 s4 = texelFetch(uAnimationStates, stateAddress + ivec3(4, 0, 0), 0);
                basePosition = s0.xy;
                baseSize = max(s0.zw, vec2(0.000001));
                baseRotation = s1.x;
                basePivot = s1.yz;
                A2dPose basePose;
                basePose.position = basePosition;
                basePose.size = baseSize;
                basePose.rotation = baseRotation;
                basePose.pivot = basePivot;
                basePose.uv = iUvRect;
                basePose.tint = vec4(iColor.rgb, s1.w);
                basePose.opacity = s2.x;
                basePose.sourceMask = 0u;

                int primaryLayer = max(int(s3.x + 0.5), 0);
                float primaryPlayback = s2.w;
                float primarySpeed = max(abs(primaryPlayback) - 1.0, 0.0);
                float primaryPlaying = primaryPlayback > 0.0 ? 1.0 : 0.0;
                int secondaryPacked = int(floor(s3.y + 0.5));
                int secondaryLayer = secondaryPacked >= 0 ? (secondaryPacked & 255) : -1;
                uint transitionMask = secondaryPacked >= 0 ? (uint(secondaryPacked) >> 8u) : 0u;
                float secondaryPlayback = s3.z;
                float secondarySpeed = max(abs(secondaryPlayback) - 1.0, 0.0);
                float secondaryPlaying = secondaryPlayback > 0.0 ? 1.0 : 0.0;
                float transitionWeight = secondaryLayer >= 0 && s4.z > 0.0
                    ? clamp((uTime.x - s4.y) / s4.z, 0.0, 1.0)
                    : 0.0;
                if (transitionWeight >= 1.0) {
                    float secondaryTime = a2dLocalTime(s3.w, s4.x, secondarySpeed, secondaryPlaying);
                    visualPose = a2dSamplePose(secondaryLayer, secondaryTime, basePose);
                } else {
                    float primaryTime = a2dLocalTime(s2.y, s2.z, primarySpeed, primaryPlaying);
                    visualPose = a2dSamplePose(primaryLayer, primaryTime, basePose);
                    if (transitionWeight > 0.0) {
                        float secondaryTime = a2dLocalTime(s3.w, s4.x, secondarySpeed, secondaryPlaying);
                        A2dPose secondaryPose = a2dSamplePose(secondaryLayer, secondaryTime, basePose);
                        visualPose = a2dBlendPose(visualPose, secondaryPose, transitionWeight, transitionMask);
                    }
                }
                visualTransformAnimated = (visualPose.sourceMask & A2D_TRANSFORM) != 0u;
                if (visualTransformAnimated) {
                    visualPoseCosSin = vec2(cos(visualPose.rotation), sin(visualPose.rotation));
                    baseCosSin = vec2(cos(baseRotation), sin(baseRotation));
                    world = a2dMapAnimatedCornerPrepared(aCorner, visualPose, visualPoseCosSin, basePosition, baseSize, baseCosSin, basePivot);
                    if (pixelSnapped)
                        transformedOrigin = a2dMapAnimatedCornerPrepared(vec2(0.0), visualPose, visualPoseCosSin, basePosition, baseSize, baseCosSin, basePivot);
                }
                animatedUv = visualPose.uv;
                animatedColor = vec4(visualPose.tint.rgb, clamp(visualPose.tint.a * visualPose.opacity, 0.0, 1.0));
            }

            uint motionPacked = iTextureLayerMotion >> 16u;
            uint motionIndex = motionPacked & 15u;
            if (motionIndex != 0u) {
                int profileIndex = int(motionIndex - 1u);
                float phase = float((motionPacked >> 4u) & 4095u) * (6.283185307179586 / 4095.0);
                SpriteMotionProfile motion = uMotionProfiles[profileIndex];
                vec2 center = visualTransformAnimated
                    ? a2dMapAnimatedCornerPrepared(vec2(0.5), visualPose, visualPoseCosSin, basePosition, baseSize, baseCosSin, basePivot)
                    : vec2(dot(vec3(0.5, 0.5, 1.0), iRowX), dot(vec3(0.5, 0.5, 1.0), iRowY));
                vec2 local = world - center;
                vec2 originLocal = pixelSnapped ? transformedOrigin - center : vec2(0.0);
                float scaleWave = sin(uTime.x * motion.ScaleFrequency.x + phase);
                vec2 motionScale = vec2(
                    max(0.001, 1.0 + scaleWave * motion.RotationScale.z),
                    max(0.001, 1.0 + scaleWave * motion.RotationScale.w));
                local *= motionScale;
                if (pixelSnapped) originLocal *= motionScale;
                float angle = sin(uTime.x * motion.RotationScale.y + phase) * motion.RotationScale.x;
                float c = cos(angle);
                float sn = sin(angle);
                mat2 motionRotation = mat2(c, sn, -sn, c);
                local = motionRotation * local;
                if (pixelSnapped) originLocal = motionRotation * originLocal;
                vec2 motionTranslation = vec2(
                    sin(uTime.x * motion.Translation.z + phase) * motion.Translation.x,
                    cos(uTime.x * motion.Translation.w + phase) * motion.Translation.y);
                world = center + local + motionTranslation;
                if (pixelSnapped) transformedOrigin = center + originLocal + motionTranslation;
            }
            vec3 worldPoint = vec3(world, 1.0);
            vec2 clip = vec2(dot(worldPoint, uClipRowX.xyz), dot(worldPoint, uClipRowY.xyz));
            if (pixelSnapped) {
                vec3 originPoint = vec3(transformedOrigin, 1.0);
                vec2 originClip = vec2(dot(originPoint, uClipRowX.xyz), dot(originPoint, uClipRowY.xyz));
                vec2 originPixel = vec2((originClip.x * 0.5 + 0.5) * uViewport.x, (0.5 - originClip.y * 0.5) * uViewport.y);
                originPixel = floor(originPixel + vec2(0.5));
                vec2 snappedOriginClip = vec2(originPixel.x * uViewport.z * 2.0 - 1.0, 1.0 - originPixel.y * uViewport.w * 2.0);
                clip += snappedOriginClip - originClip;
            }
            vec2 uvCorner = aCorner;
            if ((iFlags & 2u) != 0u) uvCorner.x = 1.0 - uvCorner.x;
            if ((iFlags & 4u) != 0u) uvCorner.y = 1.0 - uvCorner.y;
            vUv = mix(animatedUv.xy, animatedUv.zw, uvCorner);
            vColor = animatedColor;
            vAlphaCutoff = iAlphaCutoff;
            vTextureLayer = iTextureLayerMotion & 65535u;
            gl_Position = vec4(clip, 0.0, 1.0);
        }
        """;

    private const string TexturedFragmentShaderSource = """
        #version 300 es
        precision highp float;
        uniform highp sampler2DArray uSpriteTexture;
        in vec2 vUv;
        in vec4 vColor;
        in float vAlphaCutoff;
        flat in uint vTextureLayer;
        out vec4 outColor;
        void main() {
            vec4 sampled = texture(uSpriteTexture, vec3(vUv, float(vTextureLayer)));
            float alpha = sampled.a * vColor.a;
            if (vAlphaCutoff > 0.0) {
                if (alpha < vAlphaCutoff) discard;
                vec3 straightRgb = sampled.rgb / max(sampled.a, 0.000001);
                outColor = vec4(straightRgb * vColor.rgb, 1.0);
                return;
            }
            outColor = vec4(sampled.rgb * vColor.rgb * vColor.a, alpha);
        }
        """;

    private const string GrayscaleFragmentShaderSource = """
        #version 300 es
        precision highp float;
        uniform highp sampler2DArray uSpriteTexture;
        in vec2 vUv;
        in vec4 vColor;
        in float vAlphaCutoff;
        flat in uint vTextureLayer;
        out vec4 outColor;
        void main() {
            vec4 sampled = texture(uSpriteTexture, vec3(vUv, float(vTextureLayer)));
            float alpha = sampled.a * vColor.a;
            if (vAlphaCutoff > 0.0) {
                if (alpha < vAlphaCutoff) discard;
                vec3 straightRgb = (sampled.rgb / max(sampled.a, 0.000001)) * vColor.rgb;
                float straightLuminance = dot(straightRgb, vec3(0.2126, 0.7152, 0.0722));
                outColor = vec4(vec3(straightLuminance), 1.0);
                return;
            }
            vec3 tinted = sampled.rgb * vColor.rgb;
            float luminance = dot(tinted, vec3(0.2126, 0.7152, 0.0722));
            outColor = vec4(vec3(luminance) * vColor.a, alpha);
        }
        """;
}
