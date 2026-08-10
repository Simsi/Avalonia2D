using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Text;

/// <summary>
/// Retained GPU SDF text renderer. Value-only text publications patch only changed blocks; ordering
/// publications rebuild metadata while preserving compatible shaped/layout state. World-only node
/// publications patch glyph instances owned by changed node slots. No CPU raster fallback exists.
/// </summary>
public sealed class TextRenderer2D : IRhiFrameSource2D, IDisposable
{
    private const int FramesInFlight = 3;
    private const int MaximumViews = 32;
    private const int MaximumDirtyUploadRanges = 256;
    private readonly Scene2D _scene;
    private readonly TextScene2D _text;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteTextureRegistry2D _textures;
    private readonly bool _ownsAtlas;
    private readonly RhiResourceHandle2D _quadBuffer;
    private readonly RhiResourceHandle2D[] _uniformBuffers = new RhiResourceHandle2D[FramesInFlight * MaximumViews];
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D _fragmentShader;
    private readonly RhiResourceHandle2D[] _pipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _stencilPipelines = new RhiResourceHandle2D[3];
    private readonly Dictionary<BindKey, RhiResourceHandle2D> _bindGroups = new();
    private int[] _nodeHeadBySlot = Array.Empty<int>();
    private readonly DirtyIndexSet2D _dirtyInstances = new();
    private DirtyIndexRange2D[] _dirtyRanges = new DirtyIndexRange2D[32];
    private RhiBufferUploadRange2D[] _bulkUploadRanges = new RhiBufferUploadRange2D[32];
    private int[] _worldChangedSlots = new int[256];
    private RhiResourceHandle2D _instanceBuffer;
    private int _instanceCapacity;
    private TextGpuInstance2D[] _cpuInstances = Array.Empty<TextGpuInstance2D>();
    private Matrix3x2[] _localWorlds = Array.Empty<Matrix3x2>();
    private uint[] _baseColors = Array.Empty<uint>();
    private uint[] _outlineColors = Array.Empty<uint>();
    private uint[] _shadowColors = Array.Empty<uint>();
    private Vector4[] _effectParameters = Array.Empty<Vector4>();
    private TextBlockState?[] _statesBySlot = Array.Empty<TextBlockState?>();
    private TextBlockState[] _orderedStates = Array.Empty<TextBlockState>();
    private int[] _activeLayers = Array.Empty<int>();
    private int _activeLayerCount;
    private int _arenaHighWater;
    private int _instanceCount;
    private int _batchCount;
    private int _blockCount;
    private long _textPublication = -1;
    private long _textOrderingPublication = -1;
    private RetainedSceneChange2D<TextBlockHandle2D>[] _textChanges = new RetainedSceneChange2D<TextBlockHandle2D>[256];
    private long _worldPublication = -1;
    private int _rebuiltLayouts;
    private ITextShaper2D _shaper = OpenTypeTextShaper2D.Default;
    private long _observedShaperRevision;
    private IReadOnlyList<FontAsset2D>? _fallbackFonts;
    private bool _fullGpuDirty = true;
    private bool _prepared;
    private int _preparedFrameSlot;
    private RhiResourceHandle2D _preparedRenderTarget;
    private RhiViewport2D _preparedViewport;
    private RhiScissorRect2D? _preparedScissor;
    private uint _preparedStencilReference;
    private int _preparedUploadedBytes;
    private int _preparedDraws;
    private bool _disposed;

    public TextRenderer2D(Scene2D scene, TextScene2D text, RhiResourceRegistry2D resources, SpriteTextureRegistry2D textures, GlyphAtlas2D? glyphAtlas = null)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _textures = textures ?? throw new ArgumentNullException(nameof(textures));
        if (!ReferenceEquals(textures.Resources, resources)) throw new ArgumentException("Texture registry must use the renderer RHI registry.", nameof(textures));
        GlyphAtlas = glyphAtlas ?? new GlyphAtlas2D(textures);
        _ownsAtlas = glyphAtlas is null;
        ShapingCache = new TextShapingCache2D();
        LayoutCache = new TextLayoutCache2D(ShapingCache);
        _observedShaperRevision = TextShapingContract2D.GetRevision(_shaper);

        var quad = new UnitQuadVertex2D[] { new(0f, 0f), new(1f, 0f), new(0f, 1f), new(1f, 1f) };
        _quadBuffer = resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<UnitQuadVertex2D>() * quad.Length, RhiBufferUsage2D.Vertex, "text-unit-quad"), MemoryMarshal.AsBytes(quad.AsSpan()));
        for (var index = 0; index < _uniformBuffers.Length; index++)
            _uniformBuffers[index] = resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<TextFrameUniform2D>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"text-frame-{index}"));

        _vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VertexShaderSource, "text-sdf-vs"));
        _fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, FragmentShaderSource, "text-sdf-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _pipelines[(int)format] = CreatePipeline(format, false);
            _stencilPipelines[(int)format] = CreatePipeline(format, true);
        }
        if (Marshal.SizeOf<TextGpuInstance2D>() != TextGpuInstance2D.SizeInBytes)
            throw new InvalidOperationException($"Text GPU instance ABI mismatch: expected {TextGpuInstance2D.SizeInBytes}, actual {Marshal.SizeOf<TextGpuInstance2D>()}.");
        EnsureCapacity(256);

        _text.Published += OnInvalidated;
        _scene.CameraPublished += OnInvalidated;
        _scene.World.Published += OnInvalidated;
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public event EventHandler? Invalidated;
    public GlyphAtlas2D GlyphAtlas { get; }
    public TextShapingCache2D ShapingCache { get; }
    public TextLayoutCache2D LayoutCache { get; }
    public ITextShaper2D Shaper
    {
        get => _shaper;
        set { ArgumentNullException.ThrowIfNull(value); if(ReferenceEquals(_shaper,value)) return; _shaper=value; _observedShaperRevision=TextShapingContract2D.GetRevision(value); InvalidateLayoutCaches(); }
    }
    public IReadOnlyList<FontAsset2D>? FallbackFonts
    {
        get => _fallbackFonts;
        set { var copy=value?.ToArray(); if(FallbackSequenceEquals(_fallbackFonts,copy)) return; _fallbackFonts=copy; InvalidateLayoutCaches(); }
    }
    public ColorRgba2D ClearColor { get; set; } = ColorRgba2D.Transparent;
    public RhiLoadOperation2D LoadOperation { get; set; } = RhiLoadOperation2D.Load;
    public RhiStoreOperation2D StoreOperation { get; set; } = RhiStoreOperation2D.Store;
    public RhiResourceHandle2D RenderTarget { get; set; }
    public TextRendererStatistics2D Statistics { get; private set; }
    public int UploadedBytes => Statistics.UploadedBytes;
    public long DirtyTrackingCpuBytes => _dirtyInstances.AllocatedBytes + (long)_dirtyRanges.Length * 8L + (long)_bulkUploadRanges.Length * 12L + (long)_statesBySlot.Length * IntPtr.Size;

    public bool TrimRetainedMemory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared) throw new InvalidOperationException("Text retained memory cannot be compacted while a frame is prepared.");
        CompactArena();
        var target = Math.Max(16, RoundCapacity(Math.Max(1, _arenaHighWater)));
        if (target >= _instanceCapacity) return false;
        RecreateInstanceBuffer(target);
        return true;
    }

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        PrepareLayeredFrame(context);
        try
        {
            if (_blockCount > 0)
            {
                var useStencil = _preparedStencilReference != 0;
                using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
                    _preparedRenderTarget, LoadOperation, StoreOperation, ClearColor,
                    useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
                    useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
                    label: "gpu-sdf-text"));
                RecordStateRange(pass, 0, _blockCount);
            }
        }
        finally { EndLayeredFrame(); }
    }

    internal void PrepareLayeredFrame(in RhiFrameContext2D context, bool preparePrimaryView = true)
    {
        using var sceneSnapshot = _scene.AcquireSnapshot();
        PrepareLayeredFrame(context, in sceneSnapshot, preparePrimaryView);
    }

    internal void PrepareLayeredFrame(in RhiFrameContext2D context, in SceneSnapshotLease2D sceneSnapshot, bool preparePrimaryView = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared) throw new InvalidOperationException("TextRenderer2D layered frame is already prepared.");
        if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context));
        _prepared = true;
        _preparedUploadedBytes = 0;
        _preparedDraws = 0;
        try
        {
            var currentShaperRevision = TextShapingContract2D.GetRevision(_shaper);
            if (currentShaperRevision != _observedShaperRevision) { _observedShaperRevision = currentShaperRevision; InvalidateLayoutCaches(); }
            var world = sceneSnapshot.World;
            var textPublication = _text.PublicationVersion;
            var orderingPublication = _text.OrderingPublicationVersion;
            if (_textPublication < 0 || orderingPublication != _textOrderingPublication)
                SynchronizeOrdering(_text.CaptureSnapshot(), in world, initialWorldSync: _textPublication < 0);
            else if (textPublication != _textPublication)
                PatchTextPublication(in world);

            if (world.PublicationVersion != _worldPublication)
                PatchWorld(in world);

            UploadDirtyInstances();
            if (preparePrimaryView)
            {
                var targetSize = ResolveTargetSize(RenderTarget, context.PixelWidth, context.PixelHeight);
                PrepareLayeredView(0, sceneSnapshot.Camera, RenderTarget, new RhiViewport2D(0, 0, targetSize.Width, targetSize.Height), null, context.FrameNumber);
            }
        }
        catch
        {
            _prepared = false;
            throw;
        }
    }

    internal void PrepareLayeredView(
        int viewSlot,
        in CameraSnapshot2D camera,
        RhiResourceHandle2D renderTarget,
        in RhiViewport2D viewport,
        RhiScissorRect2D? scissor,
        long frameNumber,
        uint stencilReference = 0)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before preparing a text view.");
        if ((uint)viewSlot >= MaximumViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget) throw new ArgumentException("Render target must be an RHI render-target handle.", nameof(renderTarget));
        viewport.Validate();
        if (viewport.Width <= 0f || viewport.Height <= 0f) throw new ArgumentOutOfRangeException(nameof(viewport));
        scissor?.Validate();
        _preparedRenderTarget = renderTarget;
        _preparedViewport = viewport;
        _preparedScissor = scissor;
        _preparedStencilReference = stencilReference;
        var view = camera.CreateView(new Vector2(viewport.Width, viewport.Height), 1f);
        var pixelToClip = Matrix3x2.CreateScale(2f / viewport.Width, -2f / viewport.Height) * Matrix3x2.CreateTranslation(-1f, 1f);
        var worldToClip = view.WorldToPixels * pixelToClip;
        var uniform = new TextFrameUniform2D(new Vector4(worldToClip.M11, worldToClip.M21, worldToClip.M31, 0f), new Vector4(worldToClip.M12, worldToClip.M22, worldToClip.M32, 0f));
        var frameSlot = (int)(frameNumber % FramesInFlight);
        _preparedFrameSlot = checked(viewSlot * FramesInFlight + frameSlot);
        _resources.WriteBuffer(_uniformBuffers[_preparedFrameSlot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));
    }

    internal void CollectPreparedLayers(HashSet<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before collecting text layers.");
        for (var index = 0; index < _activeLayerCount; index++) destination.Add(_activeLayers[index]);
    }

    internal int PreparedLayerCount => _prepared ? _activeLayerCount : 0;

    internal int GetPreparedLayer(int index)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before reading text layers.");
        if ((uint)index >= (uint)_activeLayerCount) throw new ArgumentOutOfRangeException(nameof(index));
        return _activeLayers[index];
    }

    internal bool RecordPreparedLayer(RhiCommandEncoder2D encoder, int layer, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clearColor)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording text layers.");
        var first = LowerBoundLayer(layer);
        if (first >= _blockCount || _orderedStates[first].Descriptor!.Layer != layer) return false;
        var last = UpperBoundLayer(layer, first);
        var useStencil = _preparedStencilReference != 0;
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
            _preparedRenderTarget, load, store, clearColor,
            useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
            useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
            label: $"text-layer-{layer}"));
        RecordStateRange(pass, first, last - first);
        return true;
    }

    /// <summary>Records text batches into an already-open unified render pass.</summary>
    internal bool RecordPreparedLayer(RhiRenderPassEncoder2D pass, int layer)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording text layers.");
        var first = LowerBoundLayer(layer);
        if (first >= _blockCount || _orderedStates[first].Descriptor!.Layer != layer) return false;
        var last = UpperBoundLayer(layer, first);
        RecordStateRange(pass, first, last - first);
        return true;
    }

    internal void EndLayeredFrame()
    {
        if (!_prepared) return;
        _prepared = false;
        var atlasStats = GlyphAtlas.Statistics;
        Statistics = new TextRendererStatistics2D(_blockCount, _instanceCount, _batchCount, _preparedDraws, atlasStats.PageCount, atlasStats.ArrayPoolCount, _rebuiltLayouts, LayoutCache.Hits, LayoutCache.Misses, ShapingCache.Hits, ShapingCache.Misses, _preparedUploadedBytes, (long)_instanceCapacity * TextGpuInstance2D.SizeInBytes);
        _rebuiltLayouts = 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        _text.Published -= OnInvalidated;
        _scene.CameraPublished -= OnInvalidated;
        _scene.World.Published -= OnInvalidated;
        foreach (var group in _bindGroups.Values) if (_resources.IsAlive(group)) _resources.Destroy(group);
        _bindGroups.Clear();
        if (_resources.IsAlive(_instanceBuffer)) _resources.Destroy(_instanceBuffer);
        foreach (var pipeline in _pipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var pipeline in _stencilPipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_fragmentShader)) _resources.Destroy(_fragmentShader);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
        foreach (var uniform in _uniformBuffers) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        if (_resources.IsAlive(_quadBuffer)) _resources.Destroy(_quadBuffer);
        if (_ownsAtlas) GlyphAtlas.Dispose();
        Invalidated = null;
    }

    private void SynchronizeOrdering(in TextSceneSnapshot2D snapshot, in WorldSnapshotLease2D world, bool initialWorldSync)
    {
        EnsureOrderedCapacity(Math.Max(1, snapshot.Blocks.Length));
        for (var slot = 0; slot < _statesBySlot.Length; slot++) if (_statesBySlot[slot] is { } state) state.Seen = false;
        _blockCount = _instanceCount = _batchCount = _activeLayerCount = 0;
        foreach (ref readonly var block in snapshot.Span)
        {
            EnsureSceneSlotCapacity(block.Handle.Index + 1);
            var state = _statesBySlot[block.Handle.Index];
            if (state is null || state.Handle != block.Handle)
            {
                if (state is not null) DetachNode(state);
                state = new TextBlockState(block.Handle); _statesBySlot[block.Handle.Index] = state;
                RebuildState(state, block, in world);
            }
            else ApplySnapshot(state, block, in world, initialWorldSync);
            state.Seen = true;
            if (!block.Descriptor.Visible) continue;
            _orderedStates[_blockCount++] = state; _instanceCount = checked(_instanceCount + state.InstanceCount); _batchCount = checked(_batchCount + state.BatchCount);
            if (_activeLayerCount == 0 || _activeLayers[_activeLayerCount - 1] != block.Descriptor.Layer) { EnsureActiveLayerCapacity(_activeLayerCount + 1); _activeLayers[_activeLayerCount++] = block.Descriptor.Layer; }
        }
        for (var slot=0;slot<_statesBySlot.Length;slot++){var state=_statesBySlot[slot];if(state is null||state.Seen)continue;DetachNode(state);_statesBySlot[slot]=null;}
        _textPublication=snapshot.PublicationVersion;_textOrderingPublication=_text.OrderingPublicationVersion;if(initialWorldSync)_worldPublication=world.PublicationVersion;
    }

    private void PatchTextPublication(in WorldSnapshotLease2D world)
    {
        while(true)
        {
            var read=_text.ReadChangesSince(_textPublication,_textChanges);
            if(read.HasGap){SynchronizeOrdering(_text.CaptureSnapshot(),in world,false);return;}
            if(read.Truncated){Array.Resize(ref _textChanges,checked(_textChanges.Length*2));continue;}
            for(var i=0;i<read.Count;i++)
            {
                ref readonly var change=ref _textChanges[i];
                if((change.Kind&(RetainedSceneChangeKind2D.Created|RetainedSceneChangeKind2D.Destroyed))!=0){SynchronizeOrdering(_text.CaptureSnapshot(),in world,false);return;}
                if(!_text.TryCapturePublished(change.Handle,out var snapshot)){SynchronizeOrdering(_text.CaptureSnapshot(),in world,false);return;}
                var slot=change.Handle.Index;if((uint)slot>=(uint)_statesBySlot.Length||_statesBySlot[slot] is not { } state||state.Handle!=change.Handle){SynchronizeOrdering(_text.CaptureSnapshot(),in world,false);return;}
                if(state.OrderingRevision!=snapshot.OrderingRevision){SynchronizeOrdering(_text.CaptureSnapshot(),in world,false);return;}
                var oldInstances=state.InstanceCount;var oldBatches=state.BatchCount;ApplySnapshot(state,snapshot,in world,false);_instanceCount=checked(_instanceCount+state.InstanceCount-oldInstances);_batchCount=checked(_batchCount+state.BatchCount-oldBatches);
            }
            _textPublication=read.LatestPublicationVersion;return;
        }
    }

    private void ApplySnapshot(TextBlockState state, in TextBlockSnapshot2D snapshot, in WorldSnapshotLease2D world, bool forceWorldPatch)
    {
        if(!state.LayoutInitialized||state.ContentRevision!=snapshot.ContentRevision){RebuildState(state,snapshot,in world);return;}
        var old=state.Descriptor!;var d=snapshot.Descriptor;var nodeChanged=old.Node!=d.Node;var transformChanged=state.TransformRevision!=snapshot.TransformRevision;var styleChanged=state.StyleRevision!=snapshot.StyleRevision;var becameVisible=!old.Visible&&d.Visible;
        if(nodeChanged)DetachNode(state);state.Descriptor=d;if(nodeChanged)AttachNode(state);
        state.ContentRevision=snapshot.ContentRevision;state.StyleRevision=snapshot.StyleRevision;state.TransformRevision=snapshot.TransformRevision;state.OrderingRevision=snapshot.OrderingRevision;
        if(transformChanged&&old.Position!=d.Position&&state.InstanceCount!=0)TranslateLocalInstances(state,d.Position-old.Position);
        if(styleChanged&&state.InstanceCount!=0)PatchStateStyle(state);
        if(d.Visible&&(transformChanged||styleChanged||becameVisible||forceWorldPatch))PatchStateWorld(state,in world);
    }

    private void RebuildState(TextBlockState state, in TextBlockSnapshot2D snapshot, in WorldSnapshotLease2D world)
    {
        var previous=state.Descriptor;var d=snapshot.Descriptor;if(previous is not null&&previous.Node!=d.Node)DetachNode(state);state.Descriptor=d;if(previous is null||previous.Node!=d.Node)AttachNode(state);
        state.ContentRevision=snapshot.ContentRevision;state.StyleRevision=snapshot.StyleRevision;state.TransformRevision=snapshot.TransformRevision;state.OrderingRevision=snapshot.OrderingRevision;
        if(!d.Visible){state.LayoutInitialized=false;return;}
        var misses=LayoutCache.Misses;var layout=LayoutCache.GetOrCreate(d,_fallbackFonts,_shaper);if(LayoutCache.Misses!=misses)_rebuiltLayouts++;state.Layout=layout;state.LayoutInitialized=true;
        EnsureStateInstanceCapacity(state,layout.Glyphs.Length);state.InstanceCount=layout.Glyphs.Length;state.BatchCount=0;EnsureStateBatchCapacity(state,Math.Max(1,state.InstanceCount));if(state.InstanceCount==0)return;
        var nodeWorld=ResolveNodeWorld(d.Node,in world,out var enabled);SpriteTextureHandle2D currentTexture=default;var batchStart=state.StartInstance;var hasBatch=false;var write=0;
        foreach(var glyph in layout.Glyphs)
        {
            var region=GlyphAtlas.GetOrAdd(glyph.Font,glyph.Glyph);var absolute=state.StartInstance+write;
            if(hasBatch&&region.PageTexture!=currentTexture){state.Batches[state.BatchCount++]=new TextBatch2D(batchStart,absolute-batchStart,currentTexture);batchStart=absolute;}currentTexture=region.PageTexture;hasBatch=true;
            var local=Matrix3x2.CreateScale(glyph.Size)*Matrix3x2.CreateTranslation(glyph.Position+d.Position);var color=PackColor(ResolveSpanColor(d,glyph.SpanIndex));var outline=PackColor(d.Effect.OutlineColor);var shadow=PackColor(d.Effect.ShadowColor);var effect=BuildEffectParameters(d,glyph.Size,region.UvRect);
            _localWorlds[absolute]=local;_baseColors[absolute]=color;_outlineColors[absolute]=outline;_shadowColors[absolute]=shadow;_effectParameters[absolute]=effect;_cpuInstances[absolute]=new TextGpuInstance2D(local*nodeWorld,region.UvRect,color,region.TextureLayer,outline,shadow,effect,enabled);
            write++;
        }
        if(hasBatch)state.Batches[state.BatchCount++]=new TextBatch2D(batchStart,state.StartInstance+state.InstanceCount-batchStart,currentTexture);_dirtyInstances.AddRange(state.StartInstance,state.InstanceCount);
    }

    private void PatchStateStyle(TextBlockState state)
    {
        var d=state.Descriptor!;var layout=state.Layout;
        for(var i=0;i<state.InstanceCount;i++){var absolute=state.StartInstance+i;var glyph=layout.Glyphs[i];var color=PackColor(ResolveSpanColor(d,glyph.SpanIndex));var outline=PackColor(d.Effect.OutlineColor);var shadow=PackColor(d.Effect.ShadowColor);var uv=new SpriteUvRect2D(_cpuInstances[absolute].U0,_cpuInstances[absolute].V0,_cpuInstances[absolute].U1,_cpuInstances[absolute].V1);var effect=BuildEffectParameters(d,glyph.Size,uv);_baseColors[absolute]=color;_outlineColors[absolute]=outline;_shadowColors[absolute]=shadow;_effectParameters[absolute]=effect;_cpuInstances[absolute]=_cpuInstances[absolute].WithStyle(color,outline,shadow,effect);}
        _dirtyInstances.AddRange(state.StartInstance,state.InstanceCount);
    }

    private void TranslateLocalInstances(TextBlockState state, Vector2 delta)
    {
        if(delta==Vector2.Zero)return;for(var i=state.StartInstance;i<state.StartInstance+state.InstanceCount;i++)_localWorlds[i]*=Matrix3x2.CreateTranslation(delta);
    }

    private static ColorRgba2D ResolveSpanColor(TextBlockDescriptor2D descriptor,int spanIndex)=> (uint)spanIndex<(uint)descriptor.Spans.Count?descriptor.Spans[spanIndex].Color:ColorRgba2D.White;
    private static Vector4 BuildEffectParameters(TextBlockDescriptor2D descriptor,Vector2 glyphSize,SpriteUvRect2D uv)
    {
        var scale=MathF.Max(1f,MathF.Max(glyphSize.X,glyphSize.Y));
        var uvWidth=uv.U1-uv.U0;var uvHeight=uv.V1-uv.V0;
        return new Vector4(
            descriptor.Effect.OutlineWidthPixels/scale,
            descriptor.Effect.ShadowOffsetPixels.X/MathF.Max(1f,glyphSize.X)*uvWidth,
            descriptor.Effect.ShadowOffsetPixels.Y/MathF.Max(1f,glyphSize.Y)*uvHeight,
            descriptor.Effect.ShadowSoftnessPixels/scale);
    }

    private void PatchWorld(in WorldSnapshotLease2D world)
    {
        if (_worldPublication < 0)
        {
            for (var index = 0; index < _blockCount; index++) PatchStateWorld(_orderedStates[index], in world);
            _worldPublication = world.PublicationVersion;
            return;
        }

        var read = world.ReadChangedSlotsSince(_worldPublication, _worldChangedSlots);
        if (read.HasGap || read.Truncated)
        {
            if (read.Truncated && _worldChangedSlots.Length < world.Count)
                Array.Resize(ref _worldChangedSlots, RoundCapacity(world.Count));
            for (var index = 0; index < _blockCount; index++) PatchStateWorld(_orderedStates[index], in world);
            _worldPublication = world.PublicationVersion;
            return;
        }

        for (var change = 0; change < read.Count; change++)
        {
            var nodeSlot = _worldChangedSlots[change];
            if ((uint)nodeSlot >= (uint)_nodeHeadBySlot.Length) continue;
            for (var sceneSlot = _nodeHeadBySlot[nodeSlot]; sceneSlot >= 0;)
            {
                var state = _statesBySlot[sceneSlot]!;
                var next = state.NextNodeSlot;
                if (state.Descriptor is { Visible: true }) PatchStateWorld(state, in world);
                sceneSlot = next;
            }
        }
        _worldPublication = read.LatestPublicationVersion;
    }

    private void PatchStateWorld(TextBlockState state, in WorldSnapshotLease2D world)
    {
        var descriptor = state.Descriptor;
        if (descriptor is null || !descriptor.Visible || state.InstanceCount == 0) return;
        var nodeWorld = ResolveNodeWorld(descriptor.Node, in world, out var enabled);
        for (var instance = state.StartInstance; instance < state.StartInstance + state.InstanceCount; instance++)
            _cpuInstances[instance] = _cpuInstances[instance].WithWorld(_localWorlds[instance] * nodeWorld, _baseColors[instance], _outlineColors[instance], _shadowColors[instance], _effectParameters[instance], enabled);
        _dirtyInstances.AddRange(state.StartInstance, state.InstanceCount);
    }

    private static Matrix3x2 ResolveNodeWorld(NodeHandle2D node, in WorldSnapshotLease2D world, out bool enabled)
    {
        enabled = true;
        if (!node.IsValid) return Matrix3x2.Identity;
        if (!world.TryGet(node, out var snapshot) || !snapshot.WorldEnabled)
        {
            enabled = false;
            return Matrix3x2.Identity;
        }
        return snapshot.WorldMatrix;
    }

    private void UploadDirtyInstances()
    {
        if (_arenaHighWater == 0)
        {
            _fullGpuDirty = false;
            _dirtyInstances.Clear();
            return;
        }
        if (_fullGpuDirty)
        {
            var bytes = MemoryMarshal.AsBytes(_cpuInstances.AsSpan(0, _arenaHighWater));
            _resources.WriteBuffer(_instanceBuffer, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
            _fullGpuDirty = false;
            _dirtyInstances.Clear();
            return;
        }

        var count = _dirtyInstances.BuildRanges(ref _dirtyRanges, 1, MaximumDirtyUploadRanges);
        if (count > MaximumDirtyUploadRanges)
        {
            var bytes = MemoryMarshal.AsBytes(_cpuInstances.AsSpan(0, _arenaHighWater));
            _resources.WriteBuffer(_instanceBuffer, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
        }
        else
        {
            EnsureBulkUploadRangeCapacity(count);
            var allBytes = MemoryMarshal.AsBytes(_cpuInstances.AsSpan(0, _arenaHighWater));
            for (var index = 0; index < count; index++)
            {
                var range = _dirtyRanges[index];
                var byteOffset = checked(range.Start * TextGpuInstance2D.SizeInBytes);
                var byteLength = checked(range.Count * TextGpuInstance2D.SizeInBytes);
                _bulkUploadRanges[index] = new RhiBufferUploadRange2D(byteOffset, byteOffset, byteLength);
                _preparedUploadedBytes = checked(_preparedUploadedBytes + byteLength);
            }
            _resources.WriteBufferRanges(_instanceBuffer, allBytes, _bulkUploadRanges.AsSpan(0, count));
        }
        _dirtyInstances.Clear();
    }

    private void EnsureBulkUploadRangeCapacity(int required)
    {
        if (_bulkUploadRanges.Length >= required) return;
        var next = _bulkUploadRanges.Length;
        while (next < required) next = checked(next * 2);
        Array.Resize(ref _bulkUploadRanges, next);
    }

    private void RecordStateRange(RhiRenderPassEncoder2D pass, int firstState, int stateCount)
    {
        if (stateCount <= 0) return;
        var useStencil = _preparedStencilReference != 0;
        pass.SetViewport(_preparedViewport);
        if (_preparedScissor is { } scissor) pass.SetScissorRect(scissor); else pass.DisableScissor();
        pass.SetPipeline((useStencil ? _stencilPipelines : _pipelines)[(int)ResolveTargetFormat(_preparedRenderTarget)]);
        if (useStencil) pass.SetStencilReference(_preparedStencilReference);
        pass.SetVertexBuffer(0, _quadBuffer, 0, Marshal.SizeOf<UnitQuadVertex2D>() * 4);

        var end = firstState + stateCount;
        var currentBindGroup = RhiResourceHandle2D.Invalid;
        for (var stateIndex = firstState; stateIndex < end; stateIndex++)
        {
            var state = _orderedStates[stateIndex];
            for (var batchIndex = 0; batchIndex < state.BatchCount; batchIndex++)
            {
                var batch = state.Batches[batchIndex];
                if (batch.Count <= 0) continue;
                pass.SetVertexBuffer(1, _instanceBuffer, checked(batch.Start * TextGpuInstance2D.SizeInBytes), checked(batch.Count * TextGpuInstance2D.SizeInBytes));
                var bindGroup = GetBindGroup(batch.Texture, _preparedFrameSlot);
                if (bindGroup != currentBindGroup)
                {
                    pass.SetBindGroup(bindGroup);
                    currentBindGroup = bindGroup;
                }
                pass.Draw(4, batch.Count);
                _preparedDraws++;
            }
        }
    }

    private int LowerBoundLayer(int layer)
    {
        var lo = 0; var hi = _blockCount;
        while (lo < hi) { var mid = lo + ((hi - lo) >> 1); if (_orderedStates[mid].Descriptor!.Layer < layer) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private int UpperBoundLayer(int layer, int start)
    {
        var lo = start; var hi = _blockCount;
        while (lo < hi) { var mid = lo + ((hi - lo) >> 1); if (_orderedStates[mid].Descriptor!.Layer <= layer) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private RhiResourceHandle2D CreatePipeline(RhiTextureFormat2D format, bool stencil)
        => _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            _vertexShader, _fragmentShader,
            [
                new RhiVertexBufferLayout2D(0, Marshal.SizeOf<UnitQuadVertex2D>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]),
                new RhiVertexBufferLayout2D(1, TextGpuInstance2D.SizeInBytes, RhiVertexStepMode2D.Instance,
                [
                    new RhiVertexAttribute2D("iRowX", 1, RhiVertexFormat2D.Float3, 0),
                    new RhiVertexAttribute2D("iRowY", 2, RhiVertexFormat2D.Float3, 12),
                    new RhiVertexAttribute2D("iUvRect", 3, RhiVertexFormat2D.Float4, 24),
                    new RhiVertexAttribute2D("iColor", 4, RhiVertexFormat2D.UByte4Normalized, 40),
                    new RhiVertexAttribute2D("iTextureLayer", 5, RhiVertexFormat2D.UInt, 44),
                    new RhiVertexAttribute2D("iOutlineColor", 6, RhiVertexFormat2D.UByte4Normalized, 48),
                    new RhiVertexAttribute2D("iShadowColor", 7, RhiVertexFormat2D.UByte4Normalized, 52),
                    new RhiVertexAttribute2D("iEffect", 8, RhiVertexFormat2D.Float4, 56)
                ])
            ],
            [
                new RhiBindingLayoutEntry2D(0, "uGlyphAtlas", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
                new RhiBindingLayoutEntry2D(1, "TextFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)
            ],
            topology: RhiPrimitiveTopology2D.TriangleStrip, blend: RhiBlendState2D.PremultipliedAlpha, depthStencil: stencil ? Avalonia2D.Render2D.Clipping.ClipStack2D.CreateContentStencilState() : null, colorFormat: format, depthStencilFormat: stencil ? RhiTextureFormat2D.Depth24Stencil8 : null, label: stencil ? $"text-sdf-stencil-{format}" : $"text-sdf-{format}"));

    private RhiResourceHandle2D GetBindGroup(SpriteTextureHandle2D texture, int frameSlot)
    {
        var key = new BindKey(texture, frameSlot);
        if (_bindGroups.TryGetValue(key, out var existing) && _resources.IsAlive(existing)) return existing;
        var group = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, _textures.ResolveTexture(texture), _textures.ResolveSampler(SpriteSampling2D.Linear))],
            [new RhiUniformBufferBinding2D(1, _uniformBuffers[frameSlot], 0, Marshal.SizeOf<TextFrameUniform2D>())],
            $"text-bind-{texture.Index}-{frameSlot}"));
        _bindGroups[key] = group;
        return group;
    }

    private void EnsureStateInstanceCapacity(TextBlockState state, int required)
    {
        if (required == 0) return;
        if (state.StartInstance >= 0 && required <= state.InstanceCapacity) return;
        var reservation = RoundCapacity(Math.Max(4, required));
        var start = _arenaHighWater;
        var end = checked(start + reservation);
        EnsureCapacity(end);
        state.StartInstance = start;
        state.InstanceCapacity = reservation;
        _arenaHighWater = end;
    }

    private void EnsureCapacity(int required)
    {
        if (_instanceCapacity >= required) return;
        var capacity = Math.Max(256, _instanceCapacity);
        while (capacity < required) capacity = checked(capacity * 2);
        RecreateInstanceBuffer(capacity);
    }

    private void RecreateInstanceBuffer(int capacity)
    {
        if (_instanceBuffer.IsValid && _resources.IsAlive(_instanceBuffer)) _resources.Destroy(_instanceBuffer);
        _instanceBuffer = _resources.CreateBuffer(new RhiBufferDescriptor2D(capacity * TextGpuInstance2D.SizeInBytes, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, "text-glyph-instances"));
        Array.Resize(ref _cpuInstances, capacity);
        Array.Resize(ref _localWorlds, capacity);
        Array.Resize(ref _baseColors, capacity);
        Array.Resize(ref _outlineColors, capacity);
        Array.Resize(ref _shadowColors, capacity);
        Array.Resize(ref _effectParameters, capacity);
        _dirtyInstances.EnsureCapacity(capacity);
        _instanceCapacity = capacity;
        _fullGpuDirty = true;
    }

    private void EnsureOrderedCapacity(int required)
    {
        if (_orderedStates.Length >= required) return;
        var capacity = Math.Max(32, _orderedStates.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _orderedStates, capacity);
    }

    private void EnsureSceneSlotCapacity(int required)
    {
        if (_statesBySlot.Length >= required) return;
        var capacity = Math.Max(64, _statesBySlot.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _statesBySlot, capacity);
    }

    private static void EnsureStateBatchCapacity(TextBlockState state, int required)
    {
        if (state.Batches.Length >= required) return;
        var capacity = Math.Max(4, state.Batches.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref state.Batches, capacity);
    }

    private void EnsureActiveLayerCapacity(int required)
    {
        if (_activeLayers.Length >= required) return;
        var capacity = Math.Max(8, _activeLayers.Length);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _activeLayers, capacity);
    }

    private void EnsureNodeSlotCapacity(int required)
    {
        if (_nodeHeadBySlot.Length >= required) return;
        var oldLength = _nodeHeadBySlot.Length;
        var capacity = Math.Max(64, oldLength);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _nodeHeadBySlot, capacity);
        Array.Fill(_nodeHeadBySlot, -1, oldLength, capacity - oldLength);
    }

    private void AttachNode(TextBlockState state)
    {
        state.NextNodeSlot = -1;
        state.PreviousNodeSlot = -1;
        var node = state.Descriptor?.Node ?? default;
        if (!node.IsValid) return;
        EnsureNodeSlotCapacity(node.Index + 1);
        var head = _nodeHeadBySlot[node.Index];
        state.NextNodeSlot = head;
        if (head >= 0 && _statesBySlot[head] is { } headState) headState.PreviousNodeSlot = state.Handle.Index;
        _nodeHeadBySlot[node.Index] = state.Handle.Index;
    }

    private void DetachNode(TextBlockState state)
    {
        var node = state.Descriptor?.Node ?? default;
        if (!node.IsValid) { state.NextNodeSlot = state.PreviousNodeSlot = -1; return; }
        var previous = state.PreviousNodeSlot;
        var next = state.NextNodeSlot;
        if (previous >= 0 && _statesBySlot[previous] is { } previousState) previousState.NextNodeSlot = next;
        else if ((uint)node.Index < (uint)_nodeHeadBySlot.Length && _nodeHeadBySlot[node.Index] == state.Handle.Index) _nodeHeadBySlot[node.Index] = next;
        if (next >= 0 && _statesBySlot[next] is { } nextState) nextState.PreviousNodeSlot = previous;
        state.NextNodeSlot = state.PreviousNodeSlot = -1;
    }

    private void CompactArena()
    {
        var cursor = 0;
        for (var stateIndex = 0; stateIndex < _blockCount; stateIndex++)
        {
            var state = _orderedStates[stateIndex];
            if (state.InstanceCount == 0) { state.StartInstance = -1; state.InstanceCapacity = 0; continue; }
            var reservation = RoundCapacity(Math.Max(4, state.InstanceCount));
            var oldStart = state.StartInstance;
            if (oldStart != cursor)
            {
                Array.Copy(_cpuInstances, oldStart, _cpuInstances, cursor, state.InstanceCount);
                Array.Copy(_localWorlds, oldStart, _localWorlds, cursor, state.InstanceCount);
                Array.Copy(_baseColors, oldStart, _baseColors, cursor, state.InstanceCount);
                Array.Copy(_outlineColors, oldStart, _outlineColors, cursor, state.InstanceCount);
                Array.Copy(_shadowColors, oldStart, _shadowColors, cursor, state.InstanceCount);
                Array.Copy(_effectParameters, oldStart, _effectParameters, cursor, state.InstanceCount);
                var delta = cursor - oldStart;
                for (var batch = 0; batch < state.BatchCount; batch++) state.Batches[batch] = state.Batches[batch] with { Start = state.Batches[batch].Start + delta };
            }
            state.StartInstance = cursor;
            state.InstanceCapacity = reservation;
            cursor = checked(cursor + reservation);
        }
        for (var slot = 0; slot < _statesBySlot.Length; slot++)
        {
            var state = _statesBySlot[slot];
            if (state is null || state.Descriptor is { Visible: true }) continue;
            state.StartInstance = -1;
            state.InstanceCapacity = 0;
            state.InstanceCount = 0;
            state.BatchCount = 0;
        }
        _arenaHighWater = cursor;
        _fullGpuDirty = true;
        _dirtyInstances.Clear();
    }

    private (int Width, int Height) ResolveTargetSize(RhiResourceHandle2D target, int surfaceWidth, int surfaceHeight)
    {
        if (!target.IsValid) return (surfaceWidth, surfaceHeight);
        var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target);
        var texture = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture);
        return (texture.Width, texture.Height);
    }

    private RhiTextureFormat2D ResolveTargetFormat(RhiResourceHandle2D target)
    {
        if (!target.IsValid) return RhiTextureFormat2D.Rgba8Unorm;
        var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target);
        var format = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture).Format;
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb)) throw new NotSupportedException($"Text target format {format} is unsupported.");
        return format;
    }

    private void InvalidateLayoutCaches()
    {
        ShapingCache.Clear(); LayoutCache.Clear();
        for(var i=0;i<_statesBySlot.Length;i++) if(_statesBySlot[i] is { } state) state.LayoutInitialized=false;
        _textPublication=-1; Invalidated?.Invoke(this,EventArgs.Empty);
    }

    private static bool FallbackSequenceEquals(IReadOnlyList<FontAsset2D>? a,IReadOnlyList<FontAsset2D>? b)
    {
        var ac=a?.Count??0;var bc=b?.Count??0;if(ac!=bc)return false;for(var i=0;i<ac;i++)if(!ReferenceEquals(a![i],b![i]))return false;return true;
    }

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        _fullGpuDirty = true;
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private static uint PackColor(ColorRgba2D color)
    {
        color = color.Clamped();
        static int B(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
        return (uint)(B(color.R) | B(color.G) << 8 | B(color.B) << 16 | B(color.A) << 24);
    }

    private static int RoundCapacity(int required) { var value = 16; while (value < required) value = checked(value * 2); return value; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct UnitQuadVertex2D(float x, float y) { public readonly float X = x; public readonly float Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TextFrameUniform2D(Vector4 rowX, Vector4 rowY) { public Vector4 ClipRowX = rowX; public Vector4 ClipRowY = rowY; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct TextGpuInstance2D
    {
        public const int SizeInBytes = 72;
        public TextGpuInstance2D(Matrix3x2 world, SpriteUvRect2D uv, uint color, int textureLayer, uint outlineColor, uint shadowColor, Vector4 effect, bool enabled=true)
        {
            RowX0=world.M11;RowX1=world.M21;RowX2=world.M31;RowY0=world.M12;RowY1=world.M22;RowY2=world.M32;U0=uv.U0;V0=uv.V0;U1=uv.U1;V1=uv.V1;TextureLayer=checked((uint)textureLayer);Effect=effect;
            Color=enabled?color:color&0x00FF_FFFFu;OutlineColor=enabled?outlineColor:outlineColor&0x00FF_FFFFu;ShadowColor=enabled?shadowColor:shadowColor&0x00FF_FFFFu;
        }
        public readonly float RowX0,RowX1,RowX2,RowY0,RowY1,RowY2,U0,V0,U1,V1; public readonly uint Color; public readonly uint TextureLayer; public readonly uint OutlineColor; public readonly uint ShadowColor; public readonly Vector4 Effect;
        public TextGpuInstance2D WithWorld(Matrix3x2 world,uint color,uint outline,uint shadow,Vector4 effect,bool enabled)=>new(world,new SpriteUvRect2D(U0,V0,U1,V1),color,checked((int)TextureLayer),outline,shadow,effect,enabled);
        public TextGpuInstance2D WithStyle(uint color,uint outline,uint shadow,Vector4 effect)=>new(new Matrix3x2(RowX0,RowY0,RowX1,RowY1,RowX2,RowY2),new SpriteUvRect2D(U0,V0,U1,V1),color,checked((int)TextureLayer),outline,shadow,effect,true);
    }

    private sealed class TextBlockState
    {
        public TextBlockState(TextBlockHandle2D handle) { Handle = handle; }
        public TextBlockHandle2D Handle { get; }
        public TextBlockDescriptor2D? Descriptor { get; set; }
        public int StartInstance { get; set; } = -1;
        public int InstanceCount { get; set; }
        public int InstanceCapacity { get; set; }
        public TextBatch2D[] Batches = Array.Empty<TextBatch2D>();
        public int BatchCount { get; set; }
        public int NextNodeSlot { get; set; } = -1;
        public int PreviousNodeSlot { get; set; } = -1;
        public bool Seen { get; set; }
        public bool LayoutInitialized { get; set; }
        public TextLayoutResult2D Layout { get; set; }
        public long ContentRevision { get; set; }
        public long StyleRevision { get; set; }
        public long TransformRevision { get; set; }
        public long OrderingRevision { get; set; }
    }
    private readonly record struct TextBatch2D(int Start, int Count, SpriteTextureHandle2D Texture);
    private readonly record struct BindKey(SpriteTextureHandle2D Texture, int FrameSlot);

    private const string VertexShaderSource = """
        #version 300 es
        precision highp float; precision highp int;
        layout(location=0) in vec2 aCorner; layout(location=1) in vec3 iRowX; layout(location=2) in vec3 iRowY; layout(location=3) in vec4 iUvRect;
        layout(location=4) in vec4 iColor; layout(location=5) in uint iTextureLayer; layout(location=6) in vec4 iOutlineColor; layout(location=7) in vec4 iShadowColor; layout(location=8) in vec4 iEffect;
        layout(std140) uniform TextFrame { vec4 uClipRowX; vec4 uClipRowY; };
        out vec2 vUv; out vec4 vColor; out vec4 vOutlineColor; out vec4 vShadowColor; out vec4 vEffect; flat out uint vTextureLayer;
        void main(){vec3 c=vec3(aCorner,1.0);vec2 world=vec2(dot(c,iRowX),dot(c,iRowY));vec3 p=vec3(world,1.0);gl_Position=vec4(dot(p,uClipRowX.xyz),dot(p,uClipRowY.xyz),0.0,1.0);vUv=mix(iUvRect.xy,iUvRect.zw,aCorner);vColor=iColor;vOutlineColor=iOutlineColor;vShadowColor=iShadowColor;vEffect=iEffect;vTextureLayer=iTextureLayer;}
        """;
    private const string FragmentShaderSource = """
        #version 300 es
        precision highp float; precision highp int;
        uniform highp sampler2DArray uGlyphAtlas;
        in vec2 vUv; in vec4 vColor; in vec4 vOutlineColor; in vec4 vShadowColor; in vec4 vEffect; flat in uint vTextureLayer; out vec4 outColor;
        float median3(vec3 s){return max(min(s.r,s.g),min(max(s.r,s.g),s.b));}
        vec4 over(vec4 front,vec4 back){return front + back*(1.0-front.a);}
        void main(){
            float sd=median3(texture(uGlyphAtlas,vec3(vUv,float(vTextureLayer))).rgb); float aa=max(fwidth(sd)*0.85,0.0025);
            float fill=smoothstep(0.5-aa,0.5+aa,sd); float outline=smoothstep(0.5-vEffect.x-aa,0.5-vEffect.x+aa,sd);
            vec2 suv=vUv-vec2(vEffect.y,vEffect.z); float ssd=median3(texture(uGlyphAtlas,vec3(suv,float(vTextureLayer))).rgb); float saa=max(aa+vEffect.w,0.0025); float shadow=smoothstep(0.5-saa,0.5+saa,ssd);
            vec4 shadowPx=vec4(vShadowColor.rgb*vShadowColor.a*shadow,vShadowColor.a*shadow); vec4 outlinePx=vec4(vOutlineColor.rgb*vOutlineColor.a*outline,vOutlineColor.a*outline); vec4 fillPx=vec4(vColor.rgb*vColor.a*fill,vColor.a*fill); outColor=over(fillPx,over(outlinePx,shadowPx));
        }
        """;
}
