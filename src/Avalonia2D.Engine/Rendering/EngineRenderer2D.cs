using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Engine.Rendering;

/// <summary>
/// Unified GPU frame coordinator. Every built-in primitive family participates in one monotonically
/// ordered global layer stream instead of a hard-coded sprite/tilemap/shape/text pass sequence.
/// Within the same layer the deterministic tie order is Sprite, Tilemap, Shape, Vector, Text.
/// </summary>
public sealed class EngineRenderer2D : IRhiFrameSource2D, IDisposable
{
    private readonly Engine2D _engine;
    private readonly RhiResourceRegistry2D _resources;
    private readonly SpriteRendererOptions2D _spriteOptions;
    private TilemapRenderer2D[] _tilemaps = Array.Empty<TilemapRenderer2D>();
    private NodeHandle2D[] _tilemapNodes = Array.Empty<NodeHandle2D>();
    private int[] _tilemapLayers = Array.Empty<int>();
    private long[] _tilemapLayerVersions = Array.Empty<long>();
    private int[] _tilemapOrder = Array.Empty<int>();
    private EngineTilemapBinding2D[] _tilemapBindingScratch = Array.Empty<EngineTilemapBinding2D>();
    private readonly UnifiedRenderQueue2D _renderQueue = new();
    private RenderFeature2D[] _renderFeatures = Array.Empty<RenderFeature2D>();
    private long _appliedTilemapTopologyVersion = -1;
    private EngineRenderView2D[] _views = Array.Empty<EngineRenderView2D>();
    private readonly HashSet<Camera2D> _viewCameras = new();
    private bool _disposed;

    internal EngineRenderer2D(Engine2D engine, RhiResourceRegistry2D resources, SpriteRendererOptions2D spriteOptions, IReadOnlyList<Func<RenderFeature2D>> renderFeatureFactories)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _spriteOptions = spriteOptions ?? throw new ArgumentNullException(nameof(spriteOptions));
        ArgumentNullException.ThrowIfNull(renderFeatureFactories);

        SpriteRenderer2D? sprites = null;
        ShapeRenderer2D? shapes = null;
        VectorMeshRenderer2D? vectors = null;
        TextRenderer2D? text = null;
        var subscribed = false;
        try
        {
            sprites = new SpriteRenderer2D(engine.Advanced.Scene, engine.Advanced.Sprites, resources, options: spriteOptions);
            shapes = new ShapeRenderer2D(engine.Advanced.Scene, engine.Advanced.Shapes, resources);
            vectors = new VectorMeshRenderer2D(engine.Advanced.Scene, engine.Advanced.Vectors, resources);
            text = new TextRenderer2D(engine.Advanced.Scene, engine.Advanced.Text, resources, sprites.Textures);

            Sprites = sprites;
            Shapes = shapes;
            Vectors = vectors;
            Text = text;
            _renderFeatures = CreateRenderFeatures(renderFeatureFactories);

            Sprites.Invalidated += OnInvalidated;
            Shapes.Invalidated += OnInvalidated;
            Vectors.Invalidated += OnInvalidated;
            Text.Invalidated += OnInvalidated;
            for (var index = 0; index < _renderFeatures.Length; index++) _renderFeatures[index].Invalidated += OnInvalidated;
            _engine.TilemapTopologyChanged += OnTilemapTopologyChanged;
            subscribed = true;
            RefreshTilemapRenderers();
        }
        catch (Exception constructionError)
        {
            var rollbackErrors = new List<Exception>();
            if (subscribed)
            {
                _engine.TilemapTopologyChanged -= OnTilemapTopologyChanged;
                if (sprites is not null) sprites.Invalidated -= OnInvalidated;
                if (shapes is not null) shapes.Invalidated -= OnInvalidated;
                if (vectors is not null) vectors.Invalidated -= OnInvalidated;
                if (text is not null) text.Invalidated -= OnInvalidated;
                for (var index = 0; index < _renderFeatures.Length; index++) _renderFeatures[index].Invalidated -= OnInvalidated;
            }

            CollectDisposeError(rollbackErrors, DisposeRenderFeatures);
            CollectDisposeError(rollbackErrors, DisposeTilemaps);
            if (text is not null) CollectDisposeError(rollbackErrors, text.Dispose);
            if (vectors is not null) CollectDisposeError(rollbackErrors, vectors.Dispose);
            if (shapes is not null) CollectDisposeError(rollbackErrors, shapes.Dispose);
            if (sprites is not null) CollectDisposeError(rollbackErrors, sprites.Dispose);

            if (rollbackErrors.Count != 0)
            {
                rollbackErrors.Insert(0, constructionError);
                throw new AggregateException("EngineRenderer2D construction failed and renderer rollback was incomplete.", rollbackErrors);
            }
            throw;
        }
    }

    public event EventHandler? Invalidated;
    public SpriteRenderer2D Sprites { get; }
    public ShapeRenderer2D Shapes { get; }
    public VectorMeshRenderer2D Vectors { get; }
    public TextRenderer2D Text { get; }
    public SpriteTextureRegistry2D Textures => Sprites.Textures;
    public ReadOnlySpan<TilemapRenderer2D> Tilemaps => _tilemaps;
    public ReadOnlySpan<RenderFeature2D> RenderFeatures => _renderFeatures;
    public UnifiedRenderStatistics2D Statistics { get; private set; }
    public int RenderViewCount
    {
        get
        {
            var views = Volatile.Read(ref _views);
            return views.Length == 0 ? 1 : views.Length;
        }
    }

    /// <summary>
    /// Replaces the engine camera stack. An empty stack restores the primary published scene camera.
    /// All views share retained geometry; only visibility spans, camera uniforms and target state differ.
    /// </summary>
    public void SetRenderViews(IEnumerable<EngineRenderView2D> views)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(views);
        var replacement = views.ToArray();
        if (replacement.Length > _spriteOptions.MaximumViews)
            throw new ArgumentOutOfRangeException(nameof(views), $"At most {_spriteOptions.MaximumViews} engine render views are configured for this renderer.");
        var ids = new HashSet<int>();
        foreach (var view in replacement)
        {
            ArgumentNullException.ThrowIfNull(view);
            if (!ids.Add(view.ViewId)) throw new ArgumentException($"Duplicate engine render view id {view.ViewId}.", nameof(views));
            ValidateCanvas(view.Canvas);
        }
        ReplaceViewCameraSubscriptions(replacement);
        Volatile.Write(ref _views, replacement);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void ClearRenderViews() => SetRenderViews(Array.Empty<EngineRenderView2D>());

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(encoder);
        if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context));
        if (_appliedTilemapTopologyVersion != _engine.TilemapTopologyVersion)
            RefreshTilemapRenderers();
        RefreshTilemapLayerVersions();

        var configuredViews = Volatile.Read(ref _views);
        var viewCount = configuredViews.Length == 0 ? 1 : configuredViews.Length;
        var spritesPrepared = false;
        var shapesPrepared = false;
        var vectorsPrepared = false;
        var textPrepared = false;
        var passCount = 0;
        var renderPacketCount = 0;
        var spriteLayers = 0;
        var tilemapLayers = 0;
        var shapeLayers = 0;
        var vectorLayers = 0;
        var textLayers = 0;
        var customFeaturePackets = 0;
        var customFeatureDraws = 0;
        var tilemapViewDraws = 0;
        long tilemapViewUploadedBytes = 0;
        var frameLayerCount = 0;

        try
        {
            // One immutable Scene snapshot is shared by every built-in renderer in this visual frame.
            // All uploads/preparation happen before the graphics pass so the pass itself is draw-only.
            using var sceneSnapshot = _engine.Advanced.Scene.AcquireSnapshot();
            var worldSnapshot = sceneSnapshot.World;
            Sprites.PrepareLayeredFrame(encoder, context, in sceneSnapshot, preparePrimaryView: false);
            spritesPrepared = true;
            Shapes.PrepareLayeredFrame(context, in sceneSnapshot, preparePrimaryView: false);
            shapesPrepared = true;
            Vectors.PrepareLayeredFrame(context, in sceneSnapshot, preparePrimaryView: false);
            vectorsPrepared = true;
            Text.PrepareLayeredFrame(context, in sceneSnapshot, preparePrimaryView: false);
            textPrepared = true;

            for (var viewIndex = 0; viewIndex < viewCount; viewIndex++)
            {
                var isPrimary = configuredViews.Length == 0;
                var configured = isPrimary ? null : configuredViews[viewIndex];
                var target = configured?.Canvas.RenderTarget ?? default;
                var dimensions = ResolveTargetDimensions(target, context.PixelWidth, context.PixelHeight);
                var viewport = configured?.Canvas.Viewport ?? new RhiViewport2D(0, 0, dimensions.Width, dimensions.Height);
                var scissor = configured?.Canvas.Scissor;
                var stencilReference = configured?.Canvas.StencilReference ?? 0u;
                ValidateViewport(viewport, dimensions.Width, dimensions.Height);
                if (scissor is { } scissorRect) ValidateScissor(scissorRect, dimensions.Width, dimensions.Height);
                var cameraSource = isPrimary ? sceneSnapshot.CameraSource : configured!.Camera;
                var camera = ReferenceEquals(cameraSource, sceneSnapshot.CameraSource)
                    ? sceneSnapshot.Camera
                    : cameraSource.CaptureSnapshot();
                camera = ResolveStructuralCamera(cameraSource, camera, in worldSnapshot);
                var initialLoad = configured?.ColorLoadOperation ?? RhiLoadOperation2D.Clear;
                var finalStore = configured?.ColorStoreOperation ?? RhiStoreOperation2D.Store;
                var clearColor = configured?.ClearColor ?? context.ClearColor;
                var viewLabel = configured?.Label ?? "engine-primary";

                Sprites.PrepareLayeredView(viewIndex, camera, target, viewport, scissor, context.FrameNumber, stencilReference);
                Shapes.PrepareLayeredView(viewIndex, camera, target, viewport, scissor, context.FrameNumber, stencilReference);
                Vectors.PrepareLayeredView(viewIndex, camera, target, viewport, scissor, context.FrameNumber, stencilReference);
                Text.PrepareLayeredView(viewIndex, camera, target, viewport, scissor, context.FrameNumber, stencilReference);
                for (var tilemapIndex = 0; tilemapIndex < _tilemaps.Length; tilemapIndex++)
                    _tilemaps[tilemapIndex].PrepareLayeredView(context, viewIndex, camera, in worldSnapshot, target, viewport, scissor, stencilReference);

                var featureContext = new RenderFeatureViewContext2D(
                    context, camera, target, viewport, scissor, stencilReference, viewIndex, configured?.ViewId ?? 0, viewLabel);
                for (var featureIndex = 0; featureIndex < _renderFeatures.Length; featureIndex++)
                    _renderFeatures[featureIndex].PrepareCore(featureContext);

                // Merge already-sorted retained producer streams and custom features into one allocation-stable render queue.
                _renderQueue.Build(Sprites, Shapes, Vectors, Text, _tilemapOrder, _tilemapLayers, _renderFeatures);
                frameLayerCount = Math.Max(frameLayerCount, _renderQueue.LayerCount);
                renderPacketCount = checked(renderPacketCount + _renderQueue.Count);

                var useStencil = stencilReference != 0;
                using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
                    target, initialLoad, finalStore, clearColor,
                    useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
                    useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
                    label: $"{viewLabel}-unified"));
                pass.SetViewport(viewport);
                if (scissor is { } rect) pass.SetScissorRect(rect); else pass.DisableScissor();
                if (useStencil) pass.SetStencilReference(stencilReference);
                passCount++;

                var previousPacketWasSprite = false;
                for (var packetIndex = 0; packetIndex < _renderQueue.Count; packetIndex++)
                {
                    ref readonly var packet = ref _renderQueue[packetIndex];
                    switch (packet.Family)
                    {
                        case UnifiedRenderFamily2D.Sprite:
                        {
                            var runCount = 1;
                            while (packetIndex + runCount < _renderQueue.Count)
                            {
                                ref readonly var nextPacket = ref _renderQueue[packetIndex + runCount];
                                if (nextPacket.Family != UnifiedRenderFamily2D.Sprite ||
                                    nextPacket.SourceIndex != packet.SourceIndex + runCount) break;
                                runCount++;
                            }
                            if (Sprites.RecordPreparedLayerRun(pass, packet.SourceIndex, runCount, previousPacketWasSprite))
                                spriteLayers = checked(spriteLayers + runCount);
                            packetIndex += runCount - 1;
                            previousPacketWasSprite = true;
                            continue;
                        }
                        case UnifiedRenderFamily2D.Tilemap:
                        {
                            var tilemap = _tilemaps[packet.SourceIndex];
                            if (tilemap.RecordPreparedLayer(pass)) tilemapLayers++;
                            tilemapViewDraws = checked(tilemapViewDraws + tilemap.LastStatistics.DrawCalls);
                            tilemapViewUploadedBytes = checked(tilemapViewUploadedBytes + tilemap.LastStatistics.UploadedBytes);
                            break;
                        }
                        case UnifiedRenderFamily2D.Shape:
                            if (Shapes.RecordPreparedLayer(pass, packet.Layer)) shapeLayers++;
                            break;
                        case UnifiedRenderFamily2D.Vector:
                            if (Vectors.RecordPreparedLayer(pass, packet.Layer)) vectorLayers++;
                            break;
                        case UnifiedRenderFamily2D.Text:
                            if (Text.RecordPreparedLayer(pass, packet.Layer)) textLayers++;
                            break;
                        case UnifiedRenderFamily2D.CustomFeature:
                        {
                            var drawsBefore = encoder.RecordedDrawCallCount;
                            _renderFeatures[packet.SourceIndex].RecordCore(pass, featureContext);
                            customFeatureDraws = checked(customFeatureDraws + encoder.RecordedDrawCallCount - drawsBefore);
                            customFeaturePackets++;
                            break;
                        }
                        default:
                            throw new InvalidOperationException($"Unknown unified render family {packet.Family}.");
                    }
                    // Any non-sprite producer may change pipeline/bind/vertex state in the shared pass.
                    // The next sprite packet must conservatively re-establish its compiled state.
                    previousPacketWasSprite = false;
                }
            }
        }
        finally
        {
            if (textPrepared) Text.EndLayeredFrame();
            if (vectorsPrepared) Vectors.EndLayeredFrame();
            if (shapesPrepared) Shapes.EndLayeredFrame();
            if (spritesPrepared) Sprites.EndLayeredFrame();
        }

        long tilemapGpuBytes = 0;
        for (var index = 0; index < _tilemaps.Length; index++)
            tilemapGpuBytes = checked(tilemapGpuBytes + _tilemaps[index].LastStatistics.RetainedGpuBytes);
        var spriteStats = Sprites.LastStatistics;
        Statistics = new UnifiedRenderStatistics2D(
            frameLayerCount,
            passCount,
            renderPacketCount,
            spriteLayers,
            tilemapLayers,
            shapeLayers,
            vectorLayers,
            textLayers,
            checked(spriteStats.RetainedInstanceBytes + Shapes.Statistics.RetainedGpuBytes + Vectors.Statistics.RetainedGpuBytes + Text.Statistics.RetainedGpuBytes + tilemapGpuBytes),
            checked(Sprites.DirtyTrackingCpuBytes + Shapes.DirtyTrackingCpuBytes + Vectors.DirtyTrackingCpuBytes + Text.DirtyTrackingCpuBytes),
            checked((long)spriteStats.UploadedInstanceBytes + Shapes.Statistics.UploadedBytes + Vectors.Statistics.UploadedBytes + Text.Statistics.UploadedBytes + tilemapViewUploadedBytes),
            checked(spriteStats.DrawCallCount + Shapes.Statistics.DrawCalls + Vectors.Statistics.DrawCalls + Text.Statistics.DrawCalls + tilemapViewDraws + customFeatureDraws),
            checked(spriteStats.BatchCount + Text.Statistics.BatchCount + Shapes.Statistics.DrawCalls + Vectors.Statistics.DrawCalls + tilemapViewDraws + customFeatureDraws),
            spriteStats.PipelineTransitions,
            spriteStats.TextureTransitions,
            customFeaturePackets,
            customFeatureDraws);
    }

    /// <summary>Compacts retained sprite/shape/vector/text GPU capacity to the current logical working set.</summary>
    public bool TrimRetainedMemory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var changed = Sprites.TrimRetainedMemory();
        changed |= Shapes.TrimRetainedMemory();
        changed |= Vectors.TrimRetainedMemory();
        changed |= Text.TrimRetainedMemory();
        return changed;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _engine.TilemapTopologyChanged -= OnTilemapTopologyChanged;
        Sprites.Invalidated -= OnInvalidated;
        Shapes.Invalidated -= OnInvalidated;
        Vectors.Invalidated -= OnInvalidated;
        Text.Invalidated -= OnInvalidated;
        for (var index = 0; index < _renderFeatures.Length; index++) _renderFeatures[index].Invalidated -= OnInvalidated;
        ClearViewCameraSubscriptions();

        var errors = new List<Exception>();
        CollectDisposeError(errors, DisposeRenderFeatures);
        CollectDisposeError(errors, DisposeTilemaps);
        CollectDisposeError(errors, Text.Dispose);
        CollectDisposeError(errors, Vectors.Dispose);
        CollectDisposeError(errors, Shapes.Dispose);
        CollectDisposeError(errors, Sprites.Dispose);
        Invalidated = null;

        if (errors.Count != 0)
            throw new AggregateException("EngineRenderer2D disposal encountered one or more renderer cleanup failures.", errors);
    }

    private RenderFeature2D[] CreateRenderFeatures(IReadOnlyList<Func<RenderFeature2D>> factories)
    {
        if (factories.Count == 0) return Array.Empty<RenderFeature2D>();
        var features = new RenderFeature2D[factories.Count];
        var initialized = 0;
        try
        {
            var initialization = new RenderFeatureInitializationContext2D(_engine, _resources, Sprites.Textures);
            for (var index = 0; index < factories.Count; index++)
            {
                var feature = factories[index]() ?? throw new InvalidOperationException($"Render feature factory {index} returned null.");
                features[index] = feature;
                feature.InitializeCore(initialization);
                initialized++;
            }
            // Cold-path stable insertion sort preserves registration order for exact schedule ties.
            for (var index = 1; index < features.Length; index++)
            {
                var value = features[index];
                var cursor = index - 1;
                while (cursor >= 0 && CompareFeatureSchedule(features[cursor], value) > 0)
                {
                    features[cursor + 1] = features[cursor];
                    cursor--;
                }
                features[cursor + 1] = value;
            }
            return features;
        }
        catch
        {
            for (var index = initialized - 1; index >= 0; index--)
                try { features[index]?.Dispose(); } catch { }
            throw;
        }
    }

    private static int CompareFeatureSchedule(RenderFeature2D left, RenderFeature2D right)
    {
        var result = left.Layer.CompareTo(right.Layer);
        if (result != 0) return result;
        result = left.InsertionPoint.CompareTo(right.InsertionPoint);
        return result != 0 ? result : left.OrderInLayer.CompareTo(right.OrderInLayer);
    }

    private void DisposeRenderFeatures()
    {
        var current = _renderFeatures;
        _renderFeatures = Array.Empty<RenderFeature2D>();
        List<Exception>? errors = null;
        for (var index = current.Length - 1; index >= 0; index--)
        {
            try { current[index].Dispose(); }
            catch (Exception error) { (errors ??= new List<Exception>()).Add(error); }
        }
        if (errors is not null) throw new AggregateException("One or more render features failed to dispose.", errors);
    }

    private void RefreshTilemapLayerVersions()
    {
        var orderChanged = false;
        for (var index = 0; index < _tilemaps.Length; index++)
        {
            var tilemap = _tilemaps[index].Tilemap;
            var version = tilemap.RenderLayerVersion;
            if (_tilemapLayerVersions[index] == version) continue;
            _tilemapLayerVersions[index] = version;
            _tilemapLayers[index] = tilemap.RenderLayer;
            orderChanged = true;
        }
        if (orderChanged) RebuildTilemapLayerOrder();
    }

    private void RefreshTilemapRenderers()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var bindingCount = _engine.CopyTilemapBindings(ref _tilemapBindingScratch);
        if (bindingCount == 0)
        {
            var removedTilemaps = _tilemaps;
            _tilemaps = Array.Empty<TilemapRenderer2D>();
            _tilemapNodes = Array.Empty<NodeHandle2D>();
            _tilemapLayers = Array.Empty<int>();
            _tilemapLayerVersions = Array.Empty<long>();
            _tilemapOrder = Array.Empty<int>();
            _appliedTilemapTopologyVersion = _engine.TilemapTopologyVersion;
            DisposeTilemapArray(removedTilemaps);
            return;
        }

        var replacements = new TilemapRenderer2D[bindingCount];
        var nodes = new NodeHandle2D[bindingCount];
        var layers = new int[bindingCount];
        var layerVersions = new long[bindingCount];
        var reused = new bool[_tilemaps.Length];
        try
        {
            for (var index = 0; index < bindingCount; index++)
            {
                var binding = _tilemapBindingScratch[index];
                var match = FindReusableTilemap(binding, reused);
                TilemapRenderer2D renderer;
                if (match >= 0)
                {
                    renderer = _tilemaps[match];
                    reused[match] = true;
                }
                else
                {
                    renderer = new TilemapRenderer2D(binding.Tilemap, _engine.Advanced.Scene, binding.Node, _resources, Sprites.Textures, _spriteOptions.FramesInFlight, _spriteOptions.MaximumViews)
                    {
                        ColorLoadOperation = RhiLoadOperation2D.Load,
                        ColorStoreOperation = RhiStoreOperation2D.Store
                    };
                    renderer.Invalidated += OnInvalidated;
                }
                replacements[index] = renderer;
                nodes[index] = binding.Node;
                layers[index] = binding.Tilemap.RenderLayer;
                layerVersions[index] = binding.Tilemap.RenderLayerVersion;
            }
        }
        catch (Exception constructionError)
        {
            var rollbackErrors = new List<Exception>();
            for (var index = 0; index < replacements.Length; index++)
            {
                var renderer = replacements[index];
                if (renderer is null) continue;
                var wasReused = false;
                for (var previousIndex = 0; previousIndex < _tilemaps.Length; previousIndex++)
                {
                    if (!ReferenceEquals(renderer, _tilemaps[previousIndex])) continue;
                    wasReused = true;
                    break;
                }
                if (wasReused) continue;
                renderer.Invalidated -= OnInvalidated;
                CollectDisposeError(rollbackErrors, renderer.Dispose);
            }
            if (rollbackErrors.Count != 0)
            {
                rollbackErrors.Insert(0, constructionError);
                throw new AggregateException("Tilemap renderer topology update failed and new-renderer rollback was incomplete.", rollbackErrors);
            }
            throw;
        }

        var previous = _tilemaps;
        _tilemaps = replacements;
        _tilemapNodes = nodes;
        _tilemapLayers = layers;
        _tilemapLayerVersions = layerVersions;
        _tilemapOrder = new int[bindingCount];
        _appliedTilemapTopologyVersion = _engine.TilemapTopologyVersion;
        RebuildTilemapLayerOrder();

        List<Exception>? disposeErrors = null;
        for (var index = 0; index < previous.Length; index++)
        {
            if (reused[index]) continue;
            var renderer = previous[index];
            renderer.Invalidated -= OnInvalidated;
            try { renderer.Dispose(); }
            catch (Exception error) { (disposeErrors ??= new List<Exception>()).Add(error); }
        }
        if (disposeErrors is not null) throw new AggregateException("One or more removed tilemap renderers failed to dispose.", disposeErrors);
    }

    private int FindReusableTilemap(in EngineTilemapBinding2D binding, bool[] reused)
    {
        for (var index = 0; index < _tilemaps.Length; index++)
        {
            if (reused[index]) continue;
            if (_tilemapNodes[index] != binding.Node) continue;
            if (!ReferenceEquals(_tilemaps[index].Tilemap, binding.Tilemap)) continue;
            return index;
        }
        return -1;
    }

    private void RebuildTilemapLayerOrder()
    {
        if (_tilemapOrder.Length != _tilemaps.Length) _tilemapOrder = new int[_tilemaps.Length];
        for (var index = 0; index < _tilemapOrder.Length; index++) _tilemapOrder[index] = index;
        // Topology/layer changes are cold operations. Insertion sort avoids comparer/delegate allocations.
        for (var index = 1; index < _tilemapOrder.Length; index++)
        {
            var value = _tilemapOrder[index];
            var layer = _tilemapLayers[value];
            var cursor = index - 1;
            while (cursor >= 0)
            {
                var previous = _tilemapOrder[cursor];
                var previousLayer = _tilemapLayers[previous];
                if (previousLayer < layer || (previousLayer == layer && previous < value)) break;
                _tilemapOrder[cursor + 1] = previous;
                cursor--;
            }
            _tilemapOrder[cursor + 1] = value;
        }
    }

    private void DisposeTilemaps()
    {
        var current = _tilemaps;
        _tilemaps = Array.Empty<TilemapRenderer2D>();
        _tilemapNodes = Array.Empty<NodeHandle2D>();
        _tilemapLayers = Array.Empty<int>();
        _tilemapLayerVersions = Array.Empty<long>();
        _tilemapOrder = Array.Empty<int>();
        DisposeTilemapArray(current);
    }

    private void DisposeTilemapArray(TilemapRenderer2D[] renderers)
    {
        List<Exception>? errors = null;
        for (var index = 0; index < renderers.Length; index++)
        {
            var renderer = renderers[index];
            if (renderer is null) continue;
            renderer.Invalidated -= OnInvalidated;
            try { renderer.Dispose(); }
            catch (Exception error)
            {
                errors ??= new List<Exception>();
                errors.Add(error);
            }
        }
        if (errors is not null)
            throw new AggregateException("One or more tilemap renderers failed to dispose.", errors);
    }

    private CameraSnapshot2D ResolveStructuralCamera(Camera2D source, in CameraSnapshot2D camera, in WorldSnapshotLease2D world)
    {
        if (!_engine.TryGetCameraNode(source, out var node) || !world.TryGet(node, out var nodeSnapshot)) return camera;
        var matrix = nodeSnapshot.WorldMatrix;
        var position = Vector2.Transform(camera.Position, matrix);
        var rotation = camera.Rotation + MathF.Atan2(matrix.M12, matrix.M11);
        // Camera node scale is intentionally not mapped to projection zoom: non-uniform scene scale
        // has no lossless representation in Camera2D's scalar Zoom. Position/rotation remain structural.
        return camera with
        {
            Position = position,
            Rotation = rotation,
            Version = unchecked(camera.Version * 397L ^ world.PublicationVersion)
        };
    }

    private void ValidateCanvas(RenderCanvasTarget2D canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        if (canvas.RenderTarget.IsValid)
        {
            if (!_resources.IsAlive(canvas.RenderTarget)) throw new ArgumentException("Engine render view references a dead render target.", nameof(canvas));
            _ = ResolveTargetDimensions(canvas.RenderTarget, 1, 1);
            if (canvas.UsesStencil)
            {
                var target = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(canvas.RenderTarget);
                if (!target.DepthStencilTexture.IsValid) throw new ArgumentException("Stencil-clipped canvas requires a Depth24Stencil8 attachment.", nameof(canvas));
                var depth = _resources.GetDescriptor<RhiTextureDescriptor2D>(target.DepthStencilTexture);
                if (depth.Format != RhiTextureFormat2D.Depth24Stencil8) throw new ArgumentException("Stencil-clipped canvas requires Depth24Stencil8.", nameof(canvas));
            }
        }
    }

    private (int Width, int Height) ResolveTargetDimensions(RhiResourceHandle2D target, int surfaceWidth, int surfaceHeight)
    {
        if (!target.IsValid) return (surfaceWidth, surfaceHeight);
        var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target);
        var color = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture);
        return (color.Width, color.Height);
    }

    private static void ValidateViewport(in RhiViewport2D viewport, int targetWidth, int targetHeight)
    {
        viewport.Validate();
        if (viewport.Width <= 0f || viewport.Height <= 0f || viewport.X < 0f || viewport.Y < 0f ||
            viewport.X + viewport.Width > targetWidth || viewport.Y + viewport.Height > targetHeight)
            throw new ArgumentOutOfRangeException(nameof(viewport), "Viewport must be non-empty and remain inside the render target.");
    }

    private static void ValidateScissor(in RhiScissorRect2D scissor, int targetWidth, int targetHeight)
    {
        scissor.Validate();
        if (scissor.X + scissor.Width > targetWidth || scissor.Y + scissor.Height > targetHeight)
            throw new ArgumentOutOfRangeException(nameof(scissor), "Scissor must remain inside the render target.");
    }

    private void ReplaceViewCameraSubscriptions(EngineRenderView2D[] views)
    {
        ClearViewCameraSubscriptions();
        foreach (var view in views)
        {
            if (!_viewCameras.Add(view.Camera)) continue;
            view.Camera.Changed += OnInvalidated;
        }
    }

    private void ClearViewCameraSubscriptions()
    {
        foreach (var camera in _viewCameras) camera.Changed -= OnInvalidated;
        _viewCameras.Clear();
    }

    private static void CollectDisposeError(List<Exception> errors, Action dispose)
    {
        try { dispose(); }
        catch (Exception error) { errors.Add(error); }
    }

    private void OnTilemapTopologyChanged(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
}
