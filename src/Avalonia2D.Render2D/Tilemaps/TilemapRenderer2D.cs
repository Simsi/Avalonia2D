using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Math;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Tilemaps;

public sealed class TilemapRenderer2D : IRhiFrameSource2D, IDisposable
{
    private readonly Tilemap2D _tilemap;
    private readonly Camera2D _camera;
    private readonly Scene2D? _scene;
    private readonly NodeHandle2D _node;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteTextureRegistry2D _textures;
    private readonly Dictionary<ChunkKey, ChunkGpuCache> _chunks = new();
    private readonly Dictionary<BindKey, RhiResourceHandle2D> _bindGroups = new();
    private readonly Dictionary<int, TileDefinition2D> _definitions = new();
    // Reverse dependency index: a TileSet mutation dirties only chunk caches that actually use that tile ID.
    private readonly Dictionary<int, HashSet<ChunkKey>> _tileUsers = new();
    private TileSetChange2D[] _tileSetChanges = new TileSetChange2D[32];
    private readonly LinkedList<ChunkKey> _chunkLru = new();
    private long _retainedChunkBytes;
    private readonly RhiResourceHandle2D _quadBuffer;
    private readonly RhiResourceHandle2D[] _uniformBuffers;
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D _fragmentShader;
    private readonly RhiResourceHandle2D[] _pipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _stencilPipelines = new RhiResourceHandle2D[3];
    private readonly int _framesInFlight;
    private readonly int _maximumViews;
    private long _definitionsVersion = -1;
    private TilemapRendererStatistics2D _statistics;
    private PreparedTileBatch[] _preparedBatches = Array.Empty<PreparedTileBatch>();
    private int _preparedBatchCount;
    private RhiResourceHandle2D _preparedRenderTarget;
    private RhiViewport2D _preparedViewport;
    private RhiScissorRect2D? _preparedScissor;
    private uint _preparedStencilReference;
    private int _preparedUniformIndex;
    private bool _preparedView;
    private int _recording;
    private bool _disposed;

    public TilemapRenderer2D(Tilemap2D tilemap, Camera2D camera, RhiResourceRegistry2D resources, SpriteTextureRegistry2D textures, int framesInFlight = 3, int maximumViews = 8)
    {
        _tilemap = tilemap ?? throw new ArgumentNullException(nameof(tilemap));
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _textures = textures ?? throw new ArgumentNullException(nameof(textures));
        if (framesInFlight < 2 || framesInFlight > 8) throw new ArgumentOutOfRangeException(nameof(framesInFlight));
        if (maximumViews < 1 || maximumViews > 32) throw new ArgumentOutOfRangeException(nameof(maximumViews));
        if (!ReferenceEquals(textures.Resources, resources)) throw new ArgumentException("Tilemap textures must use the renderer RHI registry.", nameof(textures));
        _framesInFlight = framesInFlight;
        _maximumViews = maximumViews;

        var quad = new UnitQuadVertex2D[] { new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f) };
        _quadBuffer = resources.CreateBuffer(new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<UnitQuadVertex2D>(), RhiBufferUsage2D.Vertex, "tilemap-unit-quad"), MemoryMarshal.AsBytes(quad.AsSpan()));
        _uniformBuffers = new RhiResourceHandle2D[checked(framesInFlight * maximumViews)];
        for (var i = 0; i < _uniformBuffers.Length; i++)
            _uniformBuffers[i] = resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<TileFrameUniform2D>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"tilemap-frame-{i}"));
        _vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VertexShaderSource, "tilemap-vs"));
        _fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, FragmentShaderSource, "tilemap-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _pipelines[(int)format] = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                _vertexShader, _fragmentShader,
                [
                    new RhiVertexBufferLayout2D(0, Marshal.SizeOf<UnitQuadVertex2D>(), RhiVertexStepMode2D.Vertex,
                    [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]),
                    new RhiVertexBufferLayout2D(1, TileGpuInstance2D.SizeInBytes, RhiVertexStepMode2D.Instance,
                    [
                        new RhiVertexAttribute2D("iRowX", 1, RhiVertexFormat2D.Float3, 0),
                        new RhiVertexAttribute2D("iRowY", 2, RhiVertexFormat2D.Float3, 12),
                        new RhiVertexAttribute2D("iUvRect", 3, RhiVertexFormat2D.Float4, 24),
                        new RhiVertexAttribute2D("iColor", 4, RhiVertexFormat2D.UByte4Normalized, 40),
                        new RhiVertexAttribute2D("iTransform", 5, RhiVertexFormat2D.UInt, 44),
                        new RhiVertexAttribute2D("iTextureLayer", 6, RhiVertexFormat2D.UInt, 48),
                        new RhiVertexAttribute2D("iAnimation", 7, RhiVertexFormat2D.Float4, 52),
                        new RhiVertexAttribute2D("iAnimationMeta", 8, RhiVertexFormat2D.UInt, 68)
                    ])
                ],
                [
                    new RhiBindingLayoutEntry2D(0, "uTileTexture", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
                    new RhiBindingLayoutEntry2D(1, "TileFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)
                ],
                topology: RhiPrimitiveTopology2D.TriangleStrip,
                cullMode: RhiCullMode2D.None,
                blend: RhiBlendState2D.PremultipliedAlpha,
                colorFormat: format,
                label: $"tilemap-{format}"));
        }
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            var descriptor = resources.GetDescriptor<RhiRenderPipelineDescriptor2D>(_pipelines[(int)format]);
            _stencilPipelines[(int)format] = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
                descriptor.VertexShader, descriptor.FragmentShader, descriptor.VertexBuffers, descriptor.Bindings, descriptor.Topology, descriptor.CullMode, descriptor.FrontFace, descriptor.Blend,
                Avalonia2D.Render2D.Clipping.ClipStack2D.CreateContentStencilState(), descriptor.ColorWriteMask, descriptor.ColorFormat, RhiTextureFormat2D.Depth24Stencil8,
                $"{descriptor.Label}-stencil", descriptor.TransformFeedbackVaryings));
        }
        if (Marshal.SizeOf<TileGpuInstance2D>() != TileGpuInstance2D.SizeInBytes) throw new InvalidOperationException("Tile GPU instance ABI mismatch.");
        _tilemap.Changed += OnInvalidated;
        _tilemap.TileSet.Changed += OnInvalidated;
        _camera.Changed += OnInvalidated;
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    /// <summary>
    /// Scene-bound constructor. Rendering consumes only the camera snapshot published by Scene2D.Step;
    /// direct simulation-side camera mutations are not visible to this renderer mid-step.
    /// </summary>
    public TilemapRenderer2D(Tilemap2D tilemap, Scene2D scene, RhiResourceRegistry2D resources, SpriteTextureRegistry2D textures, int framesInFlight = 3, int maximumViews = 8)
        : this(tilemap, scene, NodeHandle2D.Invalid, resources, textures, framesInFlight, maximumViews)
    {
    }

    /// <summary>Scene-bound tilemap with an optional structural Node2D transform.</summary>
    public TilemapRenderer2D(Tilemap2D tilemap, Scene2D scene, NodeHandle2D node, RhiResourceRegistry2D resources, SpriteTextureRegistry2D textures, int framesInFlight = 3, int maximumViews = 8)
        : this(tilemap, (scene ?? throw new ArgumentNullException(nameof(scene))).Camera, resources, textures, framesInFlight, maximumViews)
    {
        _scene = scene;
        _node = node;
        _camera.Changed -= OnInvalidated;
        _scene.CameraPublished += OnInvalidated;
        _scene.World.Published += OnInvalidated;
    }

    public event EventHandler? Invalidated;
    public Tilemap2D Tilemap => _tilemap;
    public RhiLoadOperation2D ColorLoadOperation { get; set; } = RhiLoadOperation2D.Clear;
    public RhiStoreOperation2D ColorStoreOperation { get; set; } = RhiStoreOperation2D.Store;
    public ColorRgba2D ClearColor { get; set; } = ColorRgba2D.Transparent;
    public TilemapRendererStatistics2D LastStatistics => _statistics;
    public TextureAssetManager2D? TextureAssets { get; set; }
    public int MaximumResidentChunks { get; set; } = 1024;
    public long MaximumRetainedChunkBytes { get; set; } = 192L * 1024L * 1024L;

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ObjectDisposedException.ThrowIf(_disposed, this);
        CameraSnapshot2D camera;
        var nodeWorld = Matrix3x2.Identity;
        var nodeEnabled = true;
        if (_scene is null)
        {
            camera = _camera.CaptureSnapshot();
        }
        else
        {
            using var sceneSnapshot = _scene.AcquireSnapshot();
            camera = sceneSnapshot.Camera;
            var worldSnapshot = sceneSnapshot.World;
            ResolveNode(in worldSnapshot, ref nodeWorld, ref nodeEnabled);
        }
        RecordViewCore(
            encoder,
            context,
            0,
            camera,
            nodeWorld,
            nodeEnabled,
            default,
            new RhiViewport2D(0, 0, context.PixelWidth, context.PixelHeight),
            null,
            ColorLoadOperation,
            ColorStoreOperation,
            ClearColor,
            "tilemap-main");
    }

    /// <summary>
    /// Prepares visibility, retained chunk uploads and the frame uniform before the unified graphics
    /// pass is opened. RecordPreparedLayer performs draw commands only.
    /// </summary>
    internal void PrepareLayeredView(
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in WorldSnapshotLease2D world,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        uint stencilReference = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)viewSlot >= (uint)_maximumViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        var nodeWorld = Matrix3x2.Identity;
        var nodeEnabled = true;
        if (_scene is not null) ResolveNode(in world, ref nodeWorld, ref nodeEnabled);
        PrepareViewCore(context, viewSlot, camera, nodeWorld, nodeEnabled, renderTarget, viewport, scissor, stencilReference);
    }

    internal bool RecordPreparedLayer(RhiRenderPassEncoder2D pass)
    {
        if (!_preparedView) throw new InvalidOperationException("Call PrepareLayeredView before recording a tilemap into the unified pass.");
        var useStencil = _preparedStencilReference != 0;
        pass.SetViewport(_preparedViewport);
        if (_preparedScissor is { } scissorRect) pass.SetScissorRect(scissorRect); else pass.DisableScissor();
        pass.SetPipeline((useStencil ? _stencilPipelines : _pipelines)[(int)ResolveTargetFormat(_preparedRenderTarget)]);
        if (useStencil) pass.SetStencilReference(_preparedStencilReference);
        pass.SetVertexBuffer(0, _quadBuffer, 0, 4 * Marshal.SizeOf<UnitQuadVertex2D>());
        for (var index = 0; index < _preparedBatchCount; index++)
        {
            ref readonly var batch = ref _preparedBatches[index];
            pass.SetVertexBuffer(1, batch.Buffer, checked(batch.Start * TileGpuInstance2D.SizeInBytes), checked(batch.Count * TileGpuInstance2D.SizeInBytes));
            pass.SetBindGroup(GetBindGroup(batch.Texture, batch.Sampling, _preparedUniformIndex));
            pass.Draw(4, batch.Count);
        }
        return _preparedBatchCount != 0;
    }

    /// <summary>Records one engine camera-stack view while reusing retained chunk GPU buffers.</summary>
    internal void RecordLayeredView(
        RhiCommandEncoder2D encoder,
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in WorldSnapshotLease2D world,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        RhiLoadOperation2D load,
        RhiStoreOperation2D store,
        ColorRgba2D clearColor,
        string label,
        uint stencilReference = 0)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)viewSlot >= (uint)_maximumViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        var nodeWorld = Matrix3x2.Identity;
        var nodeEnabled = true;
        if (_scene is not null) ResolveNode(in world, ref nodeWorld, ref nodeEnabled);
        RecordViewCore(encoder, context, viewSlot, camera, nodeWorld, nodeEnabled, renderTarget, viewport, scissor, load, store, clearColor, label, stencilReference);
    }

    /// <summary>Records one tilemap view into an already-open unified graphics pass.</summary>
    internal void RecordLayeredView(
        RhiRenderPassEncoder2D pass,
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in WorldSnapshotLease2D world,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        uint stencilReference = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)viewSlot >= (uint)_maximumViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        var nodeWorld = Matrix3x2.Identity;
        var nodeEnabled = true;
        if (_scene is not null) ResolveNode(in world, ref nodeWorld, ref nodeEnabled);
        RecordViewCore(pass, context, viewSlot, camera, nodeWorld, nodeEnabled, renderTarget, viewport, scissor, stencilReference);
    }

    private void RecordViewCore(
        RhiCommandEncoder2D encoder,
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in Matrix3x2 nodeWorld,
        bool nodeEnabled,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        RhiLoadOperation2D load,
        RhiStoreOperation2D store,
        ColorRgba2D clearColor,
        string label,
        uint stencilReference = 0)
    {
        var useStencil = stencilReference != 0;
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(renderTarget, load, store, clearColor,
            useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
            useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
            label: label));
        RecordViewCore(pass, context, viewSlot, camera, nodeWorld, nodeEnabled, renderTarget, viewport, scissor, stencilReference);
    }

    private void RecordViewCore(
        RhiRenderPassEncoder2D pass,
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in Matrix3x2 nodeWorld,
        bool nodeEnabled,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        uint stencilReference = 0)
    {
        if (Interlocked.Exchange(ref _recording, 1) != 0) throw new InvalidOperationException("TilemapRenderer2D.RecordFrame cannot execute concurrently.");
        try
        {
            if (context.FrameNumber < 0) throw new ArgumentOutOfRangeException(nameof(context));
            if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget) throw new ArgumentException("Render target must be an RHI render-target handle.", nameof(renderTarget));
            viewport.Validate();
            if (viewport.Width <= 0f || viewport.Height <= 0f) throw new ArgumentOutOfRangeException(nameof(viewport));
            scissor?.Validate();
            TextureAssets?.ProcessGpuUploads();
            RefreshDefinitions();

            var view = camera.CreateView(new Vector2(viewport.Width, viewport.Height), 1f);
            var worldBounds = ComputeWorldBounds(view);
            var bounds = nodeEnabled ? TransformBoundsToLocal(worldBounds, nodeWorld) : new RectF2D(0f, 0f, 0f, 0f);
            using var snapshot = _tilemap.CaptureVisible(bounds);
            var pixelToClip = Matrix3x2.CreateScale(2f / viewport.Width, -2f / viewport.Height) * Matrix3x2.CreateTranslation(-1f, 1f);
            var worldToClip = nodeWorld * view.WorldToPixels * pixelToClip;
            var uniform = new TileFrameUniform2D(
                new Vector4(worldToClip.M11, worldToClip.M21, worldToClip.M31, 0f),
                new Vector4(worldToClip.M12, worldToClip.M22, worldToClip.M32, 0f),
                new Vector4((float)Math.Max(0d, context.ElapsedSeconds), 0f, 0f, 0f));
            var frameSlot = (int)(context.FrameNumber % _framesInFlight);
            var uniformIndex = checked(viewSlot * _framesInFlight + frameSlot);
            _resources.WriteBuffer(_uniformBuffers[uniformIndex], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));

            var rebuilt = 0;
            var visibleTiles = 0;
            var draws = 0;
            long uploaded = 0;
            var useStencil = stencilReference != 0;
            pass.SetViewport(viewport);
            if (scissor is { } scissorRect) pass.SetScissorRect(scissorRect); else pass.DisableScissor();
            var pipeline = (useStencil ? _stencilPipelines : _pipelines)[(int)ResolveTargetFormat(renderTarget)];
            pass.SetPipeline(pipeline);
            if (useStencil) pass.SetStencilReference(stencilReference);
            pass.SetVertexBuffer(0, _quadBuffer, 0, 4 * Marshal.SizeOf<UnitQuadVertex2D>());

            foreach (var chunkSnapshot in snapshot.Chunks)
            {
                if (!nodeEnabled) break;
                var key = new ChunkKey(chunkSnapshot.LayerId, chunkSnapshot.Coordinate);
                if (!_chunks.TryGetValue(key, out var cache))
                {
                    cache = new ChunkGpuCache(_resources);
                    _chunks.Add(key, cache);
                }
                if (cache.SourceVersion != chunkSnapshot.Version || cache.DefinitionDirty || cache.RenderOrigin != snapshot.RenderOrigin)
                {
                    uploaded = checked(uploaded + RebuildChunk(key, cache, in chunkSnapshot, in snapshot));
                    rebuilt++;
                }
                TouchChunkCache(key, cache, context.FrameNumber);
                visibleTiles = checked(visibleTiles + cache.InstanceCount);
                for (var batchIndex = 0; batchIndex < cache.BatchCount; batchIndex++)
                {
                    ref readonly var batch = ref cache.Batches[batchIndex];
                    if (batch.Count == 0) continue;
                    pass.SetVertexBuffer(1, cache.Buffer, checked(batch.Start * TileGpuInstance2D.SizeInBytes), checked(batch.Count * TileGpuInstance2D.SizeInBytes));
                    pass.SetBindGroup(GetBindGroup(batch.Texture, batch.Sampling, uniformIndex));
                    pass.Draw(4, batch.Count);
                    draws++;
                }
            }
            EvictColdChunks(context.FrameNumber);
            _statistics = new TilemapRendererStatistics2D(snapshot.Count, rebuilt, visibleTiles, draws, uploaded, _retainedChunkBytes, snapshot.Version, _definitionsVersion);
        }
        finally { Volatile.Write(ref _recording, 0); }
    }

    private void PrepareViewCore(
        in RhiFrameContext2D context,
        int viewSlot,
        in CameraSnapshot2D camera,
        in Matrix3x2 nodeWorld,
        bool nodeEnabled,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        uint stencilReference)
    {
        if (Interlocked.Exchange(ref _recording, 1) != 0) throw new InvalidOperationException("TilemapRenderer2D preparation cannot execute concurrently.");
        try
        {
            if (context.FrameNumber < 0) throw new ArgumentOutOfRangeException(nameof(context));
            if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget) throw new ArgumentException("Render target must be an RHI render-target handle.", nameof(renderTarget));
            viewport.Validate();
            if (viewport.Width <= 0f || viewport.Height <= 0f) throw new ArgumentOutOfRangeException(nameof(viewport));
            scissor?.Validate();
            TextureAssets?.ProcessGpuUploads();
            RefreshDefinitions();

            var view = camera.CreateView(new Vector2(viewport.Width, viewport.Height), 1f);
            var worldBounds = ComputeWorldBounds(view);
            var bounds = nodeEnabled ? TransformBoundsToLocal(worldBounds, nodeWorld) : new RectF2D(0f, 0f, 0f, 0f);
            using var snapshot = _tilemap.CaptureVisible(bounds);
            var pixelToClip = Matrix3x2.CreateScale(2f / viewport.Width, -2f / viewport.Height) * Matrix3x2.CreateTranslation(-1f, 1f);
            var worldToClip = nodeWorld * view.WorldToPixels * pixelToClip;
            var uniform = new TileFrameUniform2D(
                new Vector4(worldToClip.M11, worldToClip.M21, worldToClip.M31, 0f),
                new Vector4(worldToClip.M12, worldToClip.M22, worldToClip.M32, 0f),
                new Vector4((float)Math.Max(0d, context.ElapsedSeconds), 0f, 0f, 0f));
            var frameSlot = (int)(context.FrameNumber % _framesInFlight);
            _preparedUniformIndex = checked(viewSlot * _framesInFlight + frameSlot);
            _resources.WriteBuffer(_uniformBuffers[_preparedUniformIndex], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));

            _preparedBatchCount = 0;
            var rebuilt = 0;
            var visibleTiles = 0;
            long uploaded = 0;
            foreach (var chunkSnapshot in snapshot.Chunks)
            {
                if (!nodeEnabled) break;
                var key = new ChunkKey(chunkSnapshot.LayerId, chunkSnapshot.Coordinate);
                if (!_chunks.TryGetValue(key, out var cache))
                {
                    cache = new ChunkGpuCache(_resources);
                    _chunks.Add(key, cache);
                }
                if (cache.SourceVersion != chunkSnapshot.Version || cache.DefinitionDirty || cache.RenderOrigin != snapshot.RenderOrigin)
                {
                    uploaded = checked(uploaded + RebuildChunk(key, cache, in chunkSnapshot, in snapshot));
                    rebuilt++;
                }
                TouchChunkCache(key, cache, context.FrameNumber);
                visibleTiles = checked(visibleTiles + cache.InstanceCount);
                for (var batchIndex = 0; batchIndex < cache.BatchCount; batchIndex++)
                {
                    ref readonly var batch = ref cache.Batches[batchIndex];
                    if (batch.Count == 0) continue;
                    EnsurePreparedBatchCapacity(_preparedBatchCount + 1);
                    _preparedBatches[_preparedBatchCount++] = new PreparedTileBatch(cache.Buffer, batch.Start, batch.Count, batch.Texture, batch.Sampling);
                }
            }
            EvictColdChunks(context.FrameNumber);
            _statistics = new TilemapRendererStatistics2D(snapshot.Count, rebuilt, visibleTiles, _preparedBatchCount, uploaded, _retainedChunkBytes, snapshot.Version, _definitionsVersion);
            _preparedRenderTarget = renderTarget;
            _preparedViewport = viewport;
            _preparedScissor = scissor;
            _preparedStencilReference = stencilReference;
            _preparedView = true;
        }
        catch
        {
            _preparedView = false;
            throw;
        }
        finally { Volatile.Write(ref _recording, 0); }
    }

    private void EnsurePreparedBatchCapacity(int required)
    {
        if (_preparedBatches.Length >= required) return;
        var capacity = Math.Max(32, _preparedBatches.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _preparedBatches, capacity);
    }

    private void ResolveNode(in WorldSnapshotLease2D world, ref Matrix3x2 nodeWorld, ref bool nodeEnabled)
    {
        if (!_node.IsValid) return;
        if (!world.TryGet(_node, out var nodeSnapshot) || !nodeSnapshot.WorldEnabled) nodeEnabled = false;
        else nodeWorld = nodeSnapshot.WorldMatrix;
    }

    private RhiTextureFormat2D ResolveTargetFormat(RhiResourceHandle2D renderTarget)
    {
        if (!renderTarget.IsValid) return RhiTextureFormat2D.Rgba8Unorm;
        var target = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(renderTarget);
        var format = _resources.GetDescriptor<RhiTextureDescriptor2D>(target.ColorTexture).Format;
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException($"Tilemap target format {format} is unsupported.");
        return format;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (Volatile.Read(ref _recording) != 0) throw new InvalidOperationException("Cannot dispose TilemapRenderer2D while recording.");
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        _tilemap.Changed -= OnInvalidated;
        _tilemap.TileSet.Changed -= OnInvalidated;
        if (_scene is null) _camera.Changed -= OnInvalidated;
        else { _scene.CameraPublished -= OnInvalidated; _scene.World.Published -= OnInvalidated; }
        foreach (var cache in _chunks.Values) cache.Dispose();
        _chunks.Clear();
        _tileUsers.Clear();
        _chunkLru.Clear();
        _retainedChunkBytes = 0;
        foreach (var bind in _bindGroups.Values) if (_resources.IsAlive(bind)) _resources.Destroy(bind);
        _bindGroups.Clear();
        foreach (var pipeline in _pipelines) if (_resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var pipeline in _stencilPipelines) if (_resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
        if (_resources.IsAlive(_fragmentShader)) _resources.Destroy(_fragmentShader);
        foreach (var uniform in _uniformBuffers) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        if (_resources.IsAlive(_quadBuffer)) _resources.Destroy(_quadBuffer);
        Invalidated = null;
    }

    private long RebuildChunk(in ChunkKey chunkKey, ChunkGpuCache cache, in TilemapChunkSnapshot2D chunk, in TilemapRenderSnapshot2D snapshot)
    {
        RemoveChunkDependencies(chunkKey, cache);
        cache.BatchMap.Clear();
        cache.BatchCount = 0;
        cache.InstanceCount = 0;
        cache.UsedTileIds.Clear();
        Array.Clear(cache.BatchCounts);
        var cells = chunk.Cells;
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (cell.IsEmpty || !_definitions.TryGetValue(cell.TileId, out var definition)) continue;
            cache.UsedTileIds.Add(cell.TileId);
            var key = new TileBatchKey(definition.Texture, definition.Sampling);
            if (!cache.BatchMap.TryGetValue(key, out var batch))
            {
                batch = cache.BatchCount++;
                cache.EnsureBatchCapacity(cache.BatchCount);
                cache.BatchMap.Add(key, batch);
                cache.Batches[batch] = new TileBatch(0, 0, definition.Texture, definition.Sampling);
            }
            cache.BatchCounts[batch]++;
            cache.InstanceCount++;
        }
        var cursor = 0;
        for (var b = 0; b < cache.BatchCount; b++)
        {
            var batch = cache.Batches[b];
            cache.Batches[b] = batch with { Start = cursor, Count = cache.BatchCounts[b] };
            cache.BatchCursors[b] = cursor;
            cursor += cache.BatchCounts[b];
        }
        cache.EnsureCpuCapacity(cache.InstanceCount);
        for (var i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            if (cell.IsEmpty || !_definitions.TryGetValue(cell.TileId, out var definition)) continue;
            var batch = cache.BatchMap[new TileBatchKey(definition.Texture, definition.Sampling)];
            var localX = i % snapshot.ChunkSize;
            var localY = i / snapshot.ChunkSize;
            var globalTileX = checked(chunk.Coordinate.X * snapshot.ChunkSize + localX);
            var globalTileY = checked(chunk.Coordinate.Y * snapshot.ChunkSize + localY);
            var tilePosition = TilemapProjection2D.TileToLocal(new TileCoordinate2D(globalTileX, globalTileY), snapshot.RenderOrigin, snapshot.TileSize, snapshot.Projection, snapshot.ProjectionParameters);
            var world = Matrix3x2.CreateScale(snapshot.TileSize) * Matrix3x2.CreateTranslation(tilePosition);
            cache.CpuInstances[cache.BatchCursors[batch]++] = new TileGpuInstance2D(world, definition.UvRect, PackColor(definition.Tint), cell.Transform, definition.TextureLayer, definition.Animation);
        }
        var byteCount = checked(cache.InstanceCount * TileGpuInstance2D.SizeInBytes);
        if (byteCount > 0)
        {
            var previousCapacity = cache.BufferCapacityBytes;
            cache.EnsureGpuCapacity(cache.InstanceCount, chunk.Mode);
            _retainedChunkBytes = checked(_retainedChunkBytes + cache.BufferCapacityBytes - previousCapacity);
            _resources.WriteBuffer(cache.Buffer, 0, MemoryMarshal.AsBytes(cache.CpuInstances.AsSpan(0, cache.InstanceCount)));
        }
        AddChunkDependencies(chunkKey, cache);
        cache.SourceVersion = chunk.Version;
        cache.DefinitionDirty = false;
        cache.RenderOrigin = snapshot.RenderOrigin;
        return byteCount;
    }

    private void AddChunkDependencies(in ChunkKey key, ChunkGpuCache cache)
    {
        foreach (var tileId in cache.UsedTileIds)
        {
            if (!_tileUsers.TryGetValue(tileId, out var users)) _tileUsers.Add(tileId, users = new HashSet<ChunkKey>());
            users.Add(key);
        }
    }

    private void RemoveChunkDependencies(in ChunkKey key, ChunkGpuCache cache)
    {
        foreach (var tileId in cache.UsedTileIds)
        {
            if (!_tileUsers.TryGetValue(tileId, out var users)) continue;
            users.Remove(key);
            if (users.Count == 0) _tileUsers.Remove(tileId);
        }
    }

    private void TouchChunkCache(in ChunkKey key, ChunkGpuCache cache, long frameNumber)
    {
        cache.LastSeenFrame = frameNumber;
        if (cache.LruNode is { } existing) _chunkLru.Remove(existing);
        cache.LruNode = _chunkLru.AddLast(key);
    }

    private void EvictColdChunks(long frameNumber)
    {
        if (MaximumResidentChunks < 1) throw new InvalidOperationException("MaximumResidentChunks must be positive.");
        if (MaximumRetainedChunkBytes < 1) throw new InvalidOperationException("MaximumRetainedChunkBytes must be positive.");
        while (_chunks.Count > MaximumResidentChunks || _retainedChunkBytes > MaximumRetainedChunkBytes)
        {
            var node = _chunkLru.First;
            if (node is null) break;
            if (!_chunks.TryGetValue(node.Value, out var cache)) { _chunkLru.RemoveFirst(); continue; }
            // Never evict a chunk that participated in the current view/frame.
            if (cache.LastSeenFrame == frameNumber) break;
            _chunkLru.Remove(node);
            cache.LruNode = null;
            _retainedChunkBytes = Math.Max(0, _retainedChunkBytes - cache.BufferCapacityBytes);
            RemoveChunkDependencies(node.Value, cache);
            cache.Dispose();
            _chunks.Remove(node.Value);
        }
    }

    private void RefreshDefinitions()
    {
        var version = _tilemap.TileSet.Version;
        if (version == _definitionsVersion) return;
        if (_definitionsVersion < 0)
        {
            FullRefreshDefinitions();
            return;
        }

        var read = _tilemap.TileSet.ReadChanges(_definitionsVersion, _tileSetChanges);
        if (!read.HistoryGap && read.RequiredCount > _tileSetChanges.Length)
        {
            var capacity = _tileSetChanges.Length;
            while (capacity < read.RequiredCount) capacity = checked(capacity * 2);
            Array.Resize(ref _tileSetChanges, capacity);
            read = _tilemap.TileSet.ReadChanges(_definitionsVersion, _tileSetChanges);
        }
        if (read.HistoryGap)
        {
            FullRefreshDefinitions();
            return;
        }

        for (var index = 0; index < read.Count; index++)
        {
            ref readonly var change = ref _tileSetChanges[index];
            if (change.Kind == TileSetChangeKind2D.Remove) _definitions.Remove(change.TileId);
            else
            {
                var definition = _tilemap.TileSet.Get(change.TileId);
                ValidateDefinitionTextureRange(definition);
                _definitions[change.TileId] = definition;
            }
            if (_tileUsers.TryGetValue(change.TileId, out var users))
            {
                foreach (var key in users)
                    if (_chunks.TryGetValue(key, out var cache)) cache.DefinitionDirty = true;
            }
        }
        _definitionsVersion = read.CurrentVersion;
    }

    private void FullRefreshDefinitions()
    {
        _definitions.Clear();
        var definitions = _tilemap.TileSet.CaptureDefinitions(out var version);
        foreach (var definition in definitions)
        {
            ValidateDefinitionTextureRange(definition);
            _definitions.Add(definition.TileId, definition);
        }
        foreach (var cache in _chunks.Values) cache.DefinitionDirty = true;
        _definitionsVersion = version;
    }

    private void ValidateDefinitionTextureRange(TileDefinition2D definition)
    {
        var texture = _resources.GetDescriptor<RhiTextureDescriptor2D>(_textures.ResolveTexture(definition.Texture));
        var minLayer = definition.TextureLayer;
        var maxLayer = definition.TextureLayer;
        if (definition.Animation is { } animation)
        {
            var final = checked(definition.TextureLayer + animation.TextureLayerStep * (animation.FrameCount - 1));
            minLayer = Math.Min(minLayer, final);
            maxLayer = Math.Max(maxLayer, final);
        }
        if (minLayer < 0 || maxLayer >= texture.ArrayLayers)
            throw new InvalidOperationException($"Tile {definition.TileId} addresses texture-array layers {minLayer}..{maxLayer}, but texture {definition.Texture} has {texture.ArrayLayers} layers.");
    }

    private RhiResourceHandle2D GetBindGroup(SpriteTextureHandle2D texture, SpriteSampling2D sampling, int frameSlot)
    {
        var key = new BindKey(texture, sampling, frameSlot);
        if (_bindGroups.TryGetValue(key, out var group) && _resources.IsAlive(group)) return group;
        group = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, _textures.ResolveTexture(texture), _textures.ResolveSampler(sampling))],
            [new RhiUniformBufferBinding2D(1, _uniformBuffers[frameSlot], 0, Marshal.SizeOf<TileFrameUniform2D>())],
            $"tilemap-bind-{texture.Index}-{sampling}-{frameSlot}"));
        _bindGroups[key] = group;
        return group;
    }


    private static RectF2D TransformBoundsToLocal(in RectF2D worldBounds, in Matrix3x2 nodeWorld)
    {
        if (!Matrix3x2.Invert(nodeWorld, out var inverse)) return new RectF2D(0f, 0f, 0f, 0f);
        var a = Vector2.Transform(new Vector2(worldBounds.Left, worldBounds.Top), inverse);
        var b = Vector2.Transform(new Vector2(worldBounds.Right, worldBounds.Top), inverse);
        var c = Vector2.Transform(new Vector2(worldBounds.Left, worldBounds.Bottom), inverse);
        var d = Vector2.Transform(new Vector2(worldBounds.Right, worldBounds.Bottom), inverse);
        var minX = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X));
        var minY = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y));
        var maxX = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
        var maxY = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
        return new RectF2D(minX, minY, maxX - minX, maxY - minY);
    }

    private static RectF2D ComputeWorldBounds(in CameraView2D view)
    {
        var rect = view.LogicalContentRect;
        var a = view.LogicalToWorldPoint(new Vector2(rect.Left, rect.Top));
        var b = view.LogicalToWorldPoint(new Vector2(rect.Right, rect.Top));
        var c = view.LogicalToWorldPoint(new Vector2(rect.Left, rect.Bottom));
        var d = view.LogicalToWorldPoint(new Vector2(rect.Right, rect.Bottom));
        var minX = MathF.Min(MathF.Min(a.X, b.X), MathF.Min(c.X, d.X));
        var minY = MathF.Min(MathF.Min(a.Y, b.Y), MathF.Min(c.Y, d.Y));
        var maxX = MathF.Max(MathF.Max(a.X, b.X), MathF.Max(c.X, d.X));
        var maxY = MathF.Max(MathF.Max(a.Y, b.Y), MathF.Max(c.Y, d.Y));
        return new RectF2D(minX, minY, maxX - minX, maxY - minY);
    }

    private static uint PackColor(ColorRgba2D color)
    {
        color = color.Clamped();
        static int B(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
        return (uint)(B(color.R) | (B(color.G) << 8) | (B(color.B) << 16) | (B(color.A) << 24));
    }

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        foreach (var cache in _chunks.Values)
        {
            cache.SourceVersion = -1;
            cache.DefinitionDirty = true;
        }
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private readonly record struct PreparedTileBatch(RhiResourceHandle2D Buffer, int Start, int Count, SpriteTextureHandle2D Texture, SpriteSampling2D Sampling);
    private readonly record struct ChunkKey(int LayerId, TileChunkCoordinate2D Coordinate);
    private readonly record struct BindKey(SpriteTextureHandle2D Texture, SpriteSampling2D Sampling, int FrameSlot);
    private readonly record struct TileBatchKey(SpriteTextureHandle2D Texture, SpriteSampling2D Sampling);
    internal readonly record struct TileBatch(int Start, int Count, SpriteTextureHandle2D Texture, SpriteSampling2D Sampling);

    private sealed class ChunkGpuCache : IDisposable
    {
        private readonly RhiResourceRegistry2D _resources;
        public ChunkGpuCache(RhiResourceRegistry2D resources)
        {
            _resources = resources;
            CpuInstances = new TileGpuInstance2D[64];
            Batches = new TileBatch[8];
            BatchCounts = new int[8];
            BatchCursors = new int[8];
        }
        public RhiResourceHandle2D Buffer;
        public int BufferCapacityBytes;
        public int GpuInstanceCapacity;
        public long LastSeenFrame = -1;
        public TileGpuInstance2D[] CpuInstances;
        public TileBatch[] Batches;
        public int[] BatchCounts;
        public int[] BatchCursors;
        public Dictionary<TileBatchKey, int> BatchMap = new();
        public int BatchCount;
        public int InstanceCount;
        public long SourceVersion = -1;
        public bool DefinitionDirty = true;
        public HashSet<int> UsedTileIds = new();
        public LinkedListNode<ChunkKey>? LruNode;
        public TileCoordinate2D RenderOrigin;
        public TileChunkMode2D BufferMode;
        public void EnsureGpuCapacity(int requiredInstances, TileChunkMode2D mode)
        {
            if (GpuInstanceCapacity >= requiredInstances && Buffer.IsValid && BufferMode == mode) return;
            var capacity = Math.Max(64, GpuInstanceCapacity);
            while (capacity < requiredInstances) capacity = checked(capacity * 2);
            var replacementBytes = checked(capacity * TileGpuInstance2D.SizeInBytes);
            var usage = RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination;
            if (mode == TileChunkMode2D.DynamicInstanced) usage |= RhiBufferUsage2D.Dynamic;
            var replacement = _resources.CreateBuffer(new RhiBufferDescriptor2D(replacementBytes, usage, $"tilemap-chunk-{mode}"));
            if (Buffer.IsValid && _resources.IsAlive(Buffer)) _resources.Destroy(Buffer);
            Buffer = replacement; GpuInstanceCapacity = capacity; BufferCapacityBytes = replacementBytes; BufferMode = mode;
        }
        public void EnsureCpuCapacity(int required)
        {
            if (CpuInstances.Length >= required) return;
            var capacity = CpuInstances.Length;
            while (capacity < required) capacity = checked(capacity * 2);
            Array.Resize(ref CpuInstances, capacity);
        }
        public void EnsureBatchCapacity(int required)
        {
            if (Batches.Length >= required) return;
            var capacity = Batches.Length * 2;
            while (capacity < required) capacity *= 2;
            Array.Resize(ref Batches, capacity);
            Array.Resize(ref BatchCounts, capacity);
            Array.Resize(ref BatchCursors, capacity);
        }
        public void Dispose() { if (Buffer.IsValid && _resources.IsAlive(Buffer)) _resources.Destroy(Buffer); Buffer = default; BufferCapacityBytes = 0; GpuInstanceCapacity = 0; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct UnitQuadVertex2D(float x, float y) { public readonly float X = x; public readonly float Y = y; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal readonly struct TileGpuInstance2D
    {
        public const int SizeInBytes = 72;
        public TileGpuInstance2D(Matrix3x2 world, SpriteUvRect2D uv, uint color, TileTransformFlags2D transform, int textureLayer, TileAnimation2D? animation)
        {
            RowX0 = world.M11; RowX1 = world.M21; RowX2 = world.M31;
            RowY0 = world.M12; RowY1 = world.M22; RowY2 = world.M32;
            U0 = uv.U0; V0 = uv.V0; U1 = uv.U1; V1 = uv.V1;
            PackedColor = color; Transform = (uint)transform; TextureLayer = checked((uint)textureLayer);
            if (animation is { } value)
            {
                AnimationFps = value.FramesPerSecond;
                AnimationUvX = value.UvOffsetPerFrame.X;
                AnimationUvY = value.UvOffsetPerFrame.Y;
                AnimationReserved = 0f;
                AnimationMeta = (uint)value.FrameCount | ((uint)value.StartFrame << 8) | ((uint)(ushort)(short)value.TextureLayerStep << 16);
            }
            else
            {
                AnimationFps = 0f; AnimationUvX = 0f; AnimationUvY = 0f; AnimationReserved = 0f; AnimationMeta = 1u;
            }
        }
        public readonly float RowX0, RowX1, RowX2, RowY0, RowY1, RowY2;
        public readonly float U0, V0, U1, V1;
        public readonly uint PackedColor;
        public readonly uint Transform;
        public readonly uint TextureLayer;
        public readonly float AnimationFps, AnimationUvX, AnimationUvY, AnimationReserved;
        public readonly uint AnimationMeta;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TileFrameUniform2D(Vector4 clipRowX, Vector4 clipRowY, Vector4 frameData)
    {
        public Vector4 ClipRowX = clipRowX;
        public Vector4 ClipRowY = clipRowY;
        public Vector4 FrameData = frameData;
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
        layout(location=5) in uint iTransform;
        layout(location=6) in uint iTextureLayer;
        layout(location=7) in vec4 iAnimation;
        layout(location=8) in uint iAnimationMeta;
        layout(std140) uniform TileFrame { vec4 uClipRowX; vec4 uClipRowY; vec4 uFrameData; };
        out vec2 vUv;
        out vec4 vColor;
        flat out uint vTextureLayer;
        void main() {
            vec3 corner = vec3(aCorner, 1.0);
            vec2 world = vec2(dot(corner, iRowX), dot(corner, iRowY));
            vec3 p = vec3(world, 1.0);
            vec2 clip = vec2(dot(p, uClipRowX.xyz), dot(p, uClipRowY.xyz));
            vec2 uvCorner = aCorner;
            if ((iTransform & 4u) != 0u) uvCorner = vec2(1.0 - uvCorner.y, 1.0 - uvCorner.x);
            if ((iTransform & 1u) != 0u) uvCorner.x = 1.0 - uvCorner.x;
            if ((iTransform & 2u) != 0u) uvCorner.y = 1.0 - uvCorner.y;
            uint frameCount = max(1u, iAnimationMeta & 255u);
            uint startFrame = (iAnimationMeta >> 8u) & 255u;
            uint frame = frameCount <= 1u ? 0u : (uint(floor(uFrameData.x * iAnimation.x)) + startFrame) % frameCount;
            vUv = mix(iUvRect.xy, iUvRect.zw, uvCorner) + float(frame) * iAnimation.yz;
            int layerStep = int((iAnimationMeta >> 16u) & 65535u);
            if (layerStep >= 32768) layerStep -= 65536;
            vTextureLayer = uint(int(iTextureLayer) + int(frame) * layerStep);
            vColor = iColor;
            gl_Position = vec4(clip, 0.0, 1.0);
        }
        """;

    private const string FragmentShaderSource = """
        #version 300 es
        precision highp float;
        uniform highp sampler2DArray uTileTexture;
        in vec2 vUv;
        in vec4 vColor;
        flat in uint vTextureLayer;
        out vec4 outColor;
        void main() {
            vec4 sampled = texture(uTileTexture, vec3(vUv, float(vTextureLayer)));
            outColor = vec4(sampled.rgb * vColor.rgb * vColor.a, sampled.a * vColor.a);
        }
        """;
}
