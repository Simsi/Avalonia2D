using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Shapes;

public enum VectorPaintKind2D : byte { Solid = 0, LinearGradient = 1, RadialGradient = 2 }

/// <summary>GPU-evaluated vector paint. Gradients remain analytic in the fragment shader rather than being CPU-rasterized.</summary>
public readonly record struct VectorPaint2D(
    VectorPaintKind2D Kind,
    ColorRgba2D Color0,
    ColorRgba2D Color1,
    Vector2 Point0,
    Vector2 Point1,
    float Radius)
{
    public static VectorPaint2D Solid(ColorRgba2D color) => new(VectorPaintKind2D.Solid, color, color, default, default, 1f);
    public static VectorPaint2D Linear(Vector2 start, Vector2 end, ColorRgba2D startColor, ColorRgba2D endColor)
        => new(VectorPaintKind2D.LinearGradient, startColor, endColor, start, end, 1f);
    public static VectorPaint2D Radial(Vector2 center, float radius, ColorRgba2D inner, ColorRgba2D outer)
        => new(VectorPaintKind2D.RadialGradient, inner, outer, center, default, radius);

    public void Validate()
    {
        if (!Enum.IsDefined(Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        ValidateColor(Color0, nameof(Color0)); ValidateColor(Color1, nameof(Color1));
        if (!IsFinite(Point0) || !IsFinite(Point1)) throw new ArgumentOutOfRangeException(nameof(Point0));
        if (!float.IsFinite(Radius) || Radius <= 0f) throw new ArgumentOutOfRangeException(nameof(Radius));
        if (Kind == VectorPaintKind2D.LinearGradient && Vector2.DistanceSquared(Point0, Point1) <= 1e-12f)
            throw new ArgumentException("A linear gradient requires distinct start/end points.");
    }

    private static void ValidateColor(ColorRgba2D color, string name)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A)) throw new ArgumentOutOfRangeException(name);
    }
    private static bool IsFinite(Vector2 p) => float.IsFinite(p.X) && float.IsFinite(p.Y);
}

public readonly record struct VectorMeshHandle2D(uint SceneId, int Index, uint Generation)
{
    public bool IsValid => SceneId != 0 && Index >= 0 && Generation != 0;
}

public sealed record VectorMeshDescriptor2D
{
    public required VectorPathMesh2D Mesh { get; init; }
    public Matrix3x2 Transform { get; init; } = Matrix3x2.Identity;
    /// <summary>Compatibility solid color. Ignored when Paint is explicitly supplied.</summary>
    public ColorRgba2D Color { get; init; } = ColorRgba2D.White;
    public VectorPaint2D? Paint { get; init; }
    public int Layer { get; init; }
    public int OrderInLayer { get; init; }
    public bool Visible { get; init; } = true;
    /// <summary>Optional structural scene-node binding. Engine2D binds vector meshes to their owning entity.</summary>
    public NodeHandle2D Node { get; init; }

    public void Validate()
    {
        Mesh.Validate();
        if (!IsFinite(Transform)) throw new ArgumentOutOfRangeException(nameof(Transform));
        var paint = Paint ?? VectorPaint2D.Solid(Color);
        paint.Validate();
    }
    internal VectorPaint2D ResolvePaint() => Paint ?? VectorPaint2D.Solid(Color);
    private static bool IsFinite(Matrix3x2 m) => float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M31) && float.IsFinite(m.M32);
}

/// <summary>
/// Retained triangle-list renderer for tessellated vector paths. VectorScene2D is the CPU-authoritative
/// publication store; this renderer only rebuilds geometry on vector publication and patches the vertex
/// ranges of meshes whose bound Node2D transform changed. Paint evaluation and rasterization are GPU-only.
/// </summary>
public sealed class VectorMeshRenderer2D : IRhiFrameSource2D, IDisposable
{
    private const int Frames = 3;
    private const int MaximumViews = 32;
    private const int MaximumDirtyUploadRanges = 128;
    private readonly Scene2D _scene;
    private readonly VectorScene2D _vectors;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D _vertexShader;
    private readonly RhiResourceHandle2D _fragmentShader;
    private readonly RhiResourceHandle2D[] _uniforms = new RhiResourceHandle2D[Frames * MaximumViews];
    private readonly RhiResourceHandle2D[] _groups = new RhiResourceHandle2D[Frames * MaximumViews];
    private readonly RhiResourceHandle2D[] _pipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _stencilPipelines = new RhiResourceHandle2D[3];
    private RhiResourceHandle2D _vertexBuffer;
    private VectorVertex[] _cpu = Array.Empty<VectorVertex>();
    private MeshState?[] _statesBySlot = Array.Empty<MeshState?>();
    private MeshState[] _orderedStates = Array.Empty<MeshState>();
    private int[] _nodeHeadBySlot = Array.Empty<int>();
    private readonly DirtyIndexSet2D _dirtyVertices = new();
    private DirtyIndexRange2D[] _dirtyRanges = new DirtyIndexRange2D[32];
    private RhiBufferUploadRange2D[] _bulkUploadRanges = new RhiBufferUploadRange2D[32];
    private int[] _worldChangedSlots = new int[256];
    private int[] _activeLayers = Array.Empty<int>();
    private int _activeLayerCount;
    private int _vertexCapacity;
    private int _arenaHighWater;
    private int _vertexCount;
    private int _meshCount;
    private long _vectorPublication = -1;
    private long _vectorOrderingPublication = -1;
    private RetainedSceneChange2D<VectorMeshHandle2D>[] _vectorChanges = new RetainedSceneChange2D<VectorMeshHandle2D>[256];
    private long _worldPublication = -1;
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

    public VectorMeshRenderer2D(Scene2D scene, VectorScene2D vectors, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _vectors = vectors ?? throw new ArgumentNullException(nameof(vectors));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        for (var index = 0; index < _uniforms.Length; index++)
            _uniforms[index] = resources.CreateBuffer(new RhiBufferDescriptor2D(
                Marshal.SizeOf<Uniform>(),
                RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
                $"vector-frame-{index}"));
        _vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VertexShader, "vector-vs"));
        _fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, FragmentShader, "vector-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _pipelines[(int)format] = CreatePipeline(format, false);
            _stencilPipelines[(int)format] = CreatePipeline(format, true);
        }
        EnsureVertexCapacity(256);
        EnsureOrderedCapacity(32);
        _vectors.Published += OnInvalidated;
        _scene.CameraPublished += OnInvalidated;
        _scene.World.Published += OnInvalidated;
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public event EventHandler? Invalidated;
    public RhiResourceHandle2D RenderTarget { get; set; }
    public RhiLoadOperation2D LoadOperation { get; set; } = RhiLoadOperation2D.Load;
    public RhiStoreOperation2D StoreOperation { get; set; } = RhiStoreOperation2D.Store;
    public ColorRgba2D ClearColor { get; set; } = ColorRgba2D.Transparent;
    public VectorMeshRendererStatistics2D Statistics { get; private set; }
    public long DirtyTrackingCpuBytes => _dirtyVertices.AllocatedBytes + (long)_dirtyRanges.Length * 8L + (long)_bulkUploadRanges.Length * 12L + (long)_statesBySlot.Length * IntPtr.Size;

    public bool TrimRetainedMemory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared) throw new InvalidOperationException("Vector retained memory cannot be compacted while a frame is prepared.");
        CompactArena();
        var target = Math.Max(256, RoundCapacity(Math.Max(1, _arenaHighWater)));
        if (target >= _vertexCapacity) return false;
        RecreateVertexBuffer(target);
        return true;
    }

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        PrepareLayeredFrame(context);
        try
        {
            if (_meshCount != 0)
            {
                var useStencil = _preparedStencilReference != 0;
                using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
                    _preparedRenderTarget, LoadOperation, StoreOperation, ClearColor,
                    useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
                    useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
                    label: "gpu-vector-paths"));
                RecordPreparedStateRange(pass, 0, _meshCount);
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
        if (_prepared) throw new InvalidOperationException("VectorMeshRenderer2D layered frame is already prepared.");
        if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context));
        _prepared = true;
        _preparedUploadedBytes = 0;
        _preparedDraws = 0;
        try
        {
            var world = sceneSnapshot.World;
            var vectorPublication = _vectors.PublicationVersion;
            var orderingPublication = _vectors.OrderingPublicationVersion;
            if (_vectorPublication < 0 || orderingPublication != _vectorOrderingPublication)
                SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: _vectorPublication < 0);
            else if (vectorPublication != _vectorPublication)
                PatchVectorPublication(in world);

            if (world.PublicationVersion != _worldPublication)
                PatchWorld(in world);

            UploadDirtyVertices();
            if (preparePrimaryView)
            {
                var size = TargetSize(RenderTarget, context.PixelWidth, context.PixelHeight);
                PrepareLayeredView(0, sceneSnapshot.Camera, RenderTarget, new RhiViewport2D(0, 0, size.W, size.H), null, context.FrameNumber);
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
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before preparing a vector view.");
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
        var matrix = view.WorldToPixels * pixelToClip;
        var uniform = new Uniform(new Vector4(matrix.M11, matrix.M21, matrix.M31, 0f), new Vector4(matrix.M12, matrix.M22, matrix.M32, 0f));
        var frameSlot = (int)(frameNumber % Frames);
        _preparedFrameSlot = checked(viewSlot * Frames + frameSlot);
        _resources.WriteBuffer(_uniforms[_preparedFrameSlot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));
    }

    internal void CollectPreparedLayers(HashSet<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before collecting vector layers.");
        for (var index = 0; index < _activeLayerCount; index++) destination.Add(_activeLayers[index]);
    }

    internal int PreparedLayerCount => _prepared ? _activeLayerCount : 0;

    internal int GetPreparedLayer(int index)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before reading vector layers.");
        if ((uint)index >= (uint)_activeLayerCount) throw new ArgumentOutOfRangeException(nameof(index));
        return _activeLayers[index];
    }

    internal bool RecordPreparedLayer(RhiCommandEncoder2D encoder, int layer, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clearColor)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording vector layers.");
        var start = LowerBoundLayer(layer);
        if (start >= _meshCount || _orderedStates[start].Descriptor!.Layer != layer) return false;
        var end = UpperBoundLayer(layer, start);
        var useStencil = _preparedStencilReference != 0;
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
            _preparedRenderTarget, load, store, clearColor,
            useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard,
            useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard,
            label: $"vector-layer-{layer}"));
        RecordPreparedStateRange(pass, start, end - start);
        return true;
    }

    /// <summary>Records vector draws into an already-open unified render pass.</summary>
    internal bool RecordPreparedLayer(RhiRenderPassEncoder2D pass, int layer)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording vector layers.");
        var start = LowerBoundLayer(layer);
        if (start >= _meshCount || _orderedStates[start].Descriptor!.Layer != layer) return false;
        var end = UpperBoundLayer(layer, start);
        RecordPreparedStateRange(pass, start, end - start);
        return true;
    }

    internal void EndLayeredFrame()
    {
        if (!_prepared) return;
        _prepared = false;
        Statistics = new VectorMeshRendererStatistics2D(
            _meshCount,
            _vertexCount,
            _preparedDraws,
            _preparedUploadedBytes,
            (long)_vertexCapacity * VectorVertex.Size);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        _vectors.Published -= OnInvalidated;
        _scene.CameraPublished -= OnInvalidated;
        _scene.World.Published -= OnInvalidated;
        foreach (var group in _groups) if (group.IsValid && _resources.IsAlive(group)) _resources.Destroy(group);
        if (_vertexBuffer.IsValid && _resources.IsAlive(_vertexBuffer)) _resources.Destroy(_vertexBuffer);
        foreach (var pipeline in _pipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var pipeline in _stencilPipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        if (_resources.IsAlive(_fragmentShader)) _resources.Destroy(_fragmentShader);
        if (_resources.IsAlive(_vertexShader)) _resources.Destroy(_vertexShader);
        foreach (var uniform in _uniforms) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        Invalidated = null;
    }

    private void SynchronizeOrdering(in VectorSceneSnapshot2D snapshot, in WorldSnapshotLease2D world, bool initialWorldSync)
    {
        EnsureOrderedCapacity(Math.Max(1, snapshot.Meshes.Length));
        for (var slot = 0; slot < _statesBySlot.Length; slot++)
            if (_statesBySlot[slot] is { } state) state.Seen = false;

        _meshCount = 0;
        _vertexCount = 0;
        _activeLayerCount = 0;
        foreach (ref readonly var mesh in snapshot.Span)
        {
            EnsureSceneSlotCapacity(mesh.Handle.Index + 1);
            var state = _statesBySlot[mesh.Handle.Index];
            if (state is null || state.Handle != mesh.Handle)
            {
                if (state is not null) DetachNode(state);
                state = new MeshState(mesh.Handle);
                _statesBySlot[mesh.Handle.Index] = state;
                UpdateState(state, mesh.Descriptor, in world, force: true);
            }
            else if (!ReferenceEquals(state.Descriptor, mesh.Descriptor))
            {
                if (CanReuseVertices(state, mesh.Descriptor))
                    UpdateMetadataWithoutVertexRebuild(state, mesh.Descriptor, in world);
                else
                    UpdateState(state, mesh.Descriptor, in world, force: true);
            }
            else if (initialWorldSync && mesh.Descriptor.Visible)
            {
                BuildVertices(state, in world);
                _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
            }

            state.Seen = true;
            if (!mesh.Descriptor.Visible) continue;
            _orderedStates[_meshCount++] = state;
            _vertexCount = checked(_vertexCount + state.VertexCount);
            if (_activeLayerCount == 0 || _activeLayers[_activeLayerCount - 1] != mesh.Descriptor.Layer)
            {
                EnsureActiveLayerCapacity(_activeLayerCount + 1);
                _activeLayers[_activeLayerCount++] = mesh.Descriptor.Layer;
            }
        }

        for (var slot = 0; slot < _statesBySlot.Length; slot++)
        {
            var state = _statesBySlot[slot];
            if (state is null || state.Seen) continue;
            DetachNode(state);
            _statesBySlot[slot] = null;
        }

        _vectorPublication = snapshot.PublicationVersion;
        _vectorOrderingPublication = _vectors.OrderingPublicationVersion;
        if (initialWorldSync) _worldPublication = world.PublicationVersion;
    }

    private void PatchVectorPublication(in WorldSnapshotLease2D world)
    {
        while (true)
        {
            var read = _vectors.ReadChangesSince(_vectorPublication, _vectorChanges);
            if (read.HasGap)
            {
                SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: false);
                return;
            }
            if (read.Truncated)
            {
                Array.Resize(ref _vectorChanges, checked(_vectorChanges.Length * 2));
                continue;
            }
            for (var changeIndex = 0; changeIndex < read.Count; changeIndex++)
            {
                ref readonly var change = ref _vectorChanges[changeIndex];
                if ((change.Kind & (RetainedSceneChangeKind2D.Created | RetainedSceneChangeKind2D.Destroyed)) != 0)
                {
                    SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: false);
                    return;
                }
                if (!_vectors.TryCapturePublished(change.Handle, out var snapshot))
                {
                    SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: false);
                    return;
                }
                var slot = change.Handle.Index;
                if ((uint)slot >= (uint)_statesBySlot.Length || _statesBySlot[slot] is not { } state || state.Handle != change.Handle)
                {
                    SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: false);
                    return;
                }
                var previous = state.Descriptor;
                var current = snapshot.Descriptor;
                if (previous is null || previous.Layer != current.Layer || previous.OrderInLayer != current.OrderInLayer || previous.Visible != current.Visible)
                {
                    SynchronizeOrdering(_vectors.CaptureSnapshot(), in world, initialWorldSync: false);
                    return;
                }
                var previousVertexCount = state.VertexCount;
                UpdateState(state, current, in world, force: true);
                if (current.Visible) _vertexCount = checked(_vertexCount + state.VertexCount - previousVertexCount);
            }
            _vectorPublication = read.LatestPublicationVersion;
            return;
        }
    }

    private void UpdateState(MeshState state, VectorMeshDescriptor2D descriptor, in WorldSnapshotLease2D world, bool force)
    {
        var previous = state.Descriptor;
        if (previous is not null && previous.Node != descriptor.Node) DetachNode(state);
        state.Descriptor = descriptor;
        if (previous is null || previous.Node != descriptor.Node) AttachNode(state);
        if (!descriptor.Visible)
        {
            state.VertexCount = descriptor.Mesh.Triangles.Length;
            return;
        }

        var required = descriptor.Mesh.Triangles.Length;
        EnsureStateVertexCapacity(state, required);
        state.VertexCount = required;
        if (force) BuildVertices(state, in world);
        _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
    }

    private static bool CanReuseVertices(MeshState state, VectorMeshDescriptor2D descriptor)
    {
        var previous = state.Descriptor;
        if (previous is null) return false;
        var required = descriptor.Mesh.Triangles.Length;
        if (descriptor.Visible && (required > state.VertexCapacity || required != 0 && state.StartVertex < 0)) return false;
        return previous.Mesh == descriptor.Mesh && previous.Transform == descriptor.Transform &&
               previous.Color == descriptor.Color && previous.Paint == descriptor.Paint;
    }

    private void UpdateMetadataWithoutVertexRebuild(MeshState state, VectorMeshDescriptor2D descriptor, in WorldSnapshotLease2D world)
    {
        var previous = state.Descriptor!;
        if (previous.Node != descriptor.Node) DetachNode(state);
        state.Descriptor = descriptor;
        if (previous.Node != descriptor.Node) AttachNode(state);
        state.VertexCount = descriptor.Mesh.Triangles.Length;
        if (!descriptor.Visible || state.VertexCount == 0) return;
        if (!previous.Visible || previous.Node != descriptor.Node)
        {
            BuildVertices(state, in world);
            _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
        }
    }

    private void PatchWorld(in WorldSnapshotLease2D world)
    {
        if (_worldPublication < 0)
        {
            for (var index = 0; index < _meshCount; index++)
            {
                var state = _orderedStates[index];
                BuildVertices(state, in world);
                _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
            }
            _worldPublication = world.PublicationVersion;
            return;
        }

        var read = world.ReadChangedSlotsSince(_worldPublication, _worldChangedSlots);
        if (read.HasGap || read.Truncated)
        {
            if (read.Truncated && _worldChangedSlots.Length < world.Count)
                Array.Resize(ref _worldChangedSlots, RoundCapacity(world.Count));
            for (var index = 0; index < _meshCount; index++)
            {
                var state = _orderedStates[index];
                BuildVertices(state, in world);
                _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
            }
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
                if (state.Descriptor is { Visible: true })
                {
                    BuildVertices(state, in world);
                    _dirtyVertices.AddRange(state.StartVertex, state.VertexCount);
                }
                sceneSlot = next;
            }
        }
        _worldPublication = read.LatestPublicationVersion;
    }

    private void BuildVertices(MeshState state, in WorldSnapshotLease2D world)
    {
        var descriptor = state.Descriptor ?? throw new InvalidOperationException("Vector mesh state has no descriptor.");
        var transform = descriptor.Transform;
        var enabled = true;
        if (descriptor.Node.IsValid)
        {
            if (!world.TryGet(descriptor.Node, out var node) || !node.WorldEnabled) enabled = false;
            else transform *= node.WorldMatrix;
        }
        var paint = descriptor.ResolvePaint();
        var color0 = Pack(paint.Color0, enabled);
        var color1 = Pack(paint.Color1, enabled);
        var paint0 = new Vector4(paint.Point0.X, paint.Point0.Y, paint.Point1.X, paint.Point1.Y);
        var paint1 = new Vector4(paint.Radius, 0f, 0f, 0f);
        var triangles = descriptor.Mesh.Triangles;
        var coverage = descriptor.Mesh.Coverage;
        for (var vertex = 0; vertex < triangles.Length; vertex++)
        {
            var local = triangles[vertex];
            var alphaCoverage = coverage is null ? 1f : Math.Clamp(coverage[vertex], 0f, 1f);
            _cpu[state.StartVertex + vertex] = new VectorVertex(
                Vector2.Transform(local, transform), local, color0, color1, paint0, paint1, (float)paint.Kind, alphaCoverage);
        }
    }

    private void UploadDirtyVertices()
    {
        if (_arenaHighWater == 0)
        {
            _fullGpuDirty = false;
            _dirtyVertices.Clear();
            return;
        }
        if (_fullGpuDirty)
        {
            var bytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _arenaHighWater));
            _resources.WriteBuffer(_vertexBuffer, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
            _fullGpuDirty = false;
            _dirtyVertices.Clear();
            return;
        }

        var rangeCount = _dirtyVertices.BuildRanges(ref _dirtyRanges, 1, MaximumDirtyUploadRanges);
        if (rangeCount > MaximumDirtyUploadRanges)
        {
            var bytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _arenaHighWater));
            _resources.WriteBuffer(_vertexBuffer, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
        }
        else
        {
            EnsureBulkUploadRangeCapacity(rangeCount);
            var allBytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _arenaHighWater));
            for (var rangeIndex = 0; rangeIndex < rangeCount; rangeIndex++)
            {
                var range = _dirtyRanges[rangeIndex];
                var byteOffset = checked(range.Start * VectorVertex.Size);
                var byteLength = checked(range.Count * VectorVertex.Size);
                _bulkUploadRanges[rangeIndex] = new RhiBufferUploadRange2D(byteOffset, byteOffset, byteLength);
                _preparedUploadedBytes = checked(_preparedUploadedBytes + byteLength);
            }
            _resources.WriteBufferRanges(_vertexBuffer, allBytes, _bulkUploadRanges.AsSpan(0, rangeCount));
        }
        _dirtyVertices.Clear();
    }

    private void EnsureBulkUploadRangeCapacity(int required)
    {
        if (_bulkUploadRanges.Length >= required) return;
        var next = _bulkUploadRanges.Length;
        while (next < required) next = checked(next * 2);
        Array.Resize(ref _bulkUploadRanges, next);
    }

    private void RecordPreparedStateRange(RhiRenderPassEncoder2D pass, int startState, int stateCount)
    {
        if (stateCount <= 0) return;
        var useStencil = _preparedStencilReference != 0;
        pass.SetViewport(_preparedViewport);
        if (_preparedScissor is { } scissor) pass.SetScissorRect(scissor); else pass.DisableScissor();
        pass.SetPipeline((useStencil ? _stencilPipelines : _pipelines)[(int)TargetFormat(_preparedRenderTarget)]);
        if (useStencil) pass.SetStencilReference(_preparedStencilReference);
        pass.SetBindGroup(GetGroup(_preparedFrameSlot));

        var end = startState + stateCount;
        var index = startState;
        while (index < end)
        {
            var first = _orderedStates[index];
            var startVertex = first.StartVertex;
            var vertexCount = first.VertexCount;
            var cursor = index + 1;
            while (cursor < end)
            {
                var next = _orderedStates[cursor];
                if (next.StartVertex != startVertex + vertexCount) break;
                vertexCount = checked(vertexCount + next.VertexCount);
                cursor++;
            }
            if (vertexCount > 0)
            {
                pass.SetVertexBuffer(0, _vertexBuffer, checked(startVertex * VectorVertex.Size), checked(vertexCount * VectorVertex.Size));
                pass.Draw(vertexCount, 1);
                _preparedDraws++;
            }
            index = cursor;
        }
    }

    private int LowerBoundLayer(int layer)
    {
        var lo = 0; var hi = _meshCount;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_orderedStates[mid].Descriptor!.Layer < layer) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private int UpperBoundLayer(int layer, int start)
    {
        var lo = start; var hi = _meshCount;
        while (lo < hi)
        {
            var mid = lo + ((hi - lo) >> 1);
            if (_orderedStates[mid].Descriptor!.Layer <= layer) lo = mid + 1; else hi = mid;
        }
        return lo;
    }

    private void EnsureStateVertexCapacity(MeshState state, int required)
    {
        if (required <= state.VertexCapacity && state.StartVertex >= 0) return;
        var reservation = RoundVertexReservation(Math.Max(3, required));
        var start = _arenaHighWater;
        var end = checked(start + reservation);
        EnsureVertexCapacity(end);
        state.StartVertex = start;
        state.VertexCapacity = reservation;
        _arenaHighWater = end;
    }

    private void EnsureVertexCapacity(int required)
    {
        if (_vertexCapacity >= required) return;
        var capacity = Math.Max(256, _vertexCapacity);
        while (capacity < required) capacity = checked(capacity * 2);
        RecreateVertexBuffer(capacity);
    }

    private void RecreateVertexBuffer(int capacity)
    {
        if (_vertexBuffer.IsValid && _resources.IsAlive(_vertexBuffer)) _resources.Destroy(_vertexBuffer);
        _vertexBuffer = _resources.CreateBuffer(new RhiBufferDescriptor2D(
            checked(capacity * VectorVertex.Size),
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
            "vector-mesh-vertices"));
        Array.Resize(ref _cpu, capacity);
        _dirtyVertices.EnsureCapacity(capacity);
        _vertexCapacity = capacity;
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

    private void AttachNode(MeshState state)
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

    private void DetachNode(MeshState state)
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
        if (_meshCount == 0)
        {
            _arenaHighWater = 0;
            _vertexCount = 0;
            return;
        }
        var cursor = 0;
        for (var index = 0; index < _meshCount; index++)
        {
            var state = _orderedStates[index];
            var reservation = RoundVertexReservation(Math.Max(3, state.VertexCount));
            if (state.StartVertex != cursor)
                Array.Copy(_cpu, state.StartVertex, _cpu, cursor, state.VertexCount);
            state.StartVertex = cursor;
            state.VertexCapacity = reservation;
            cursor = checked(cursor + reservation);
        }
        for (var slot = 0; slot < _statesBySlot.Length; slot++)
        {
            var state = _statesBySlot[slot];
            if (state is null || state.Descriptor is { Visible: true }) continue;
            state.StartVertex = -1;
            state.VertexCapacity = 0;
        }
        _arenaHighWater = cursor;
        _fullGpuDirty = true;
        _dirtyVertices.Clear();
    }

    private static int RoundVertexReservation(int required)
    {
        var capacity = RoundCapacity(required);
        return checked(((capacity + 2) / 3) * 3);
    }

    private RhiResourceHandle2D CreatePipeline(RhiTextureFormat2D format, bool stencil)
        => _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            _vertexShader,
            _fragmentShader,
            [new RhiVertexBufferLayout2D(0, VectorVertex.Size, RhiVertexStepMode2D.Vertex,
            [
                new RhiVertexAttribute2D("aPosition", 0, RhiVertexFormat2D.Float2, 0),
                new RhiVertexAttribute2D("aLocal", 1, RhiVertexFormat2D.Float2, 8),
                new RhiVertexAttribute2D("aColor0", 2, RhiVertexFormat2D.UByte4Normalized, 16),
                new RhiVertexAttribute2D("aColor1", 3, RhiVertexFormat2D.UByte4Normalized, 20),
                new RhiVertexAttribute2D("aPaint0", 4, RhiVertexFormat2D.Float4, 24),
                new RhiVertexAttribute2D("aPaint1", 5, RhiVertexFormat2D.Float4, 40),
                new RhiVertexAttribute2D("aKind", 6, RhiVertexFormat2D.Float, 56),
                new RhiVertexAttribute2D("aCoverage", 7, RhiVertexFormat2D.Float, 60)
            ])],
            [new RhiBindingLayoutEntry2D(0, "VectorFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)],
            topology: RhiPrimitiveTopology2D.TriangleList,
            blend: RhiBlendState2D.PremultipliedAlpha,
            depthStencil: stencil ? Avalonia2D.Render2D.Clipping.ClipStack2D.CreateContentStencilState() : null,
            colorFormat: format,
            depthStencilFormat: stencil ? RhiTextureFormat2D.Depth24Stencil8 : null,
            label: stencil ? $"vector-path-stencil-{format}" : $"vector-path-{format}"));

    private RhiResourceHandle2D GetGroup(int slot)
    {
        if (_groups[slot].IsValid && _resources.IsAlive(_groups[slot])) return _groups[slot];
        return _groups[slot] = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            uniformBuffers: [new RhiUniformBufferBinding2D(0, _uniforms[slot], 0, Marshal.SizeOf<Uniform>())],
            label: $"vector-frame-bind-{slot}"));
    }

    private (int W, int H) TargetSize(RhiResourceHandle2D target, int surfaceWidth, int surfaceHeight)
    {
        if (!target.IsValid) return (surfaceWidth, surfaceHeight);
        var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target);
        var texture = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture);
        return (texture.Width, texture.Height);
    }

    private RhiTextureFormat2D TargetFormat(RhiResourceHandle2D target)
    {
        if (!target.IsValid) return RhiTextureFormat2D.Rgba8Unorm;
        var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target);
        var format = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture).Format;
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException($"Vector target format {format} is unsupported.");
        return format;
    }

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        _fullGpuDirty = true;
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private static uint Pack(ColorRgba2D color, bool enabled = true)
    {
        color = color.Clamped();
        static int B(float value) => (int)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
        var alpha = enabled ? color.A : 0f;
        return (uint)(B(color.R) | B(color.G) << 8 | B(color.B) << 16 | B(alpha) << 24);
    }

    private static int RoundCapacity(int required)
    {
        var value = 16;
        while (value < required) value = checked(value * 2);
        return value;
    }

    private sealed class MeshState
    {
        public MeshState(VectorMeshHandle2D handle) { Handle = handle; }
        public VectorMeshHandle2D Handle { get; }
        public VectorMeshDescriptor2D? Descriptor { get; set; }
        public int StartVertex { get; set; } = -1;
        public int VertexCount { get; set; }
        public int VertexCapacity { get; set; }
        public int NextNodeSlot { get; set; } = -1;
        public int PreviousNodeSlot { get; set; } = -1;
        public bool Seen { get; set; }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct VectorVertex
    {
        public const int Size = 64;
        public VectorVertex(Vector2 position, Vector2 local, uint color0, uint color1, Vector4 paint0, Vector4 paint1, float kind, float coverage)
        {
            Position = position;
            Local = local;
            Color0 = color0;
            Color1 = color1;
            Paint0 = paint0;
            Paint1 = paint1;
            Kind = kind;
            Coverage = coverage;
        }
        public readonly Vector2 Position, Local;
        public readonly uint Color0, Color1;
        public readonly Vector4 Paint0, Paint1;
        public readonly float Kind, Coverage;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Uniform(Vector4 x, Vector4 y) { public Vector4 X = x, Y = y; }

    private const string VertexShader = """
        #version 300 es
        precision highp float;
        layout(location=0) in vec2 aPosition; layout(location=1) in vec2 aLocal;
        layout(location=2) in vec4 aColor0; layout(location=3) in vec4 aColor1;
        layout(location=4) in vec4 aPaint0; layout(location=5) in vec4 aPaint1;
        layout(location=6) in float aKind; layout(location=7) in float aCoverage;
        layout(std140) uniform VectorFrame { vec4 uX; vec4 uY; };
        out vec2 vLocal; out vec4 vColor0; out vec4 vColor1; out vec4 vPaint0; out vec4 vPaint1; flat out int vKind; out float vCoverage;
        void main(){vec3 p=vec3(aPosition,1.0);gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0.0,1.0);vLocal=aLocal;vColor0=aColor0;vColor1=aColor1;vPaint0=aPaint0;vPaint1=aPaint1;vKind=int(aKind+.5);vCoverage=aCoverage;}
        """;
    private const string FragmentShader = """
        #version 300 es
        precision highp float;
        in vec2 vLocal; in vec4 vColor0; in vec4 vColor1; in vec4 vPaint0; in vec4 vPaint1; flat in int vKind; in float vCoverage; out vec4 outColor;
        void main(){
          float t=0.0;
          if(vKind==1){vec2 a=vPaint0.xy,b=vPaint0.zw,d=b-a;float q=max(dot(d,d),1e-12);t=clamp(dot(vLocal-a,d)/q,0.0,1.0);}
          else if(vKind==2){t=clamp(length(vLocal-vPaint0.xy)/max(vPaint1.x,1e-6),0.0,1.0);}
          vec4 c=mix(vColor0,vColor1,t);float a=c.a*clamp(vCoverage,0.0,1.0);outColor=vec4(c.rgb*a,a);
        }
        """;
}

public readonly record struct VectorMeshRendererStatistics2D(
    int MeshCount,
    int VertexCount,
    int DrawCalls,
    int UploadedBytes,
    long RetainedGpuBytes);
