using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Shapes;

/// <summary>
/// Retained GPU analytic shape renderer. Shape publications rebuild the retained layout; world-only
/// node-transform publications patch only shapes bound to changed node slots.
/// </summary>
public sealed class ShapeRenderer2D : IRhiFrameSource2D, IDisposable
{
    private const int Frames = 3;
    private const int MaximumViews = 32;
    private const int MaximumDirtyUploadRanges = 256;
    private readonly Scene2D _scene;
    private readonly ShapeScene2D _shapes;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D _quad;
    private readonly RhiResourceHandle2D _vs;
    private readonly RhiResourceHandle2D _fs;
    private readonly RhiResourceHandle2D[] _uniforms = new RhiResourceHandle2D[Frames * MaximumViews];
    private readonly RhiResourceHandle2D[] _pipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _stencilPipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _groups = new RhiResourceHandle2D[Frames * MaximumViews];
    private int[] _nodeHeadBySlot = Array.Empty<int>();
    private int[] _nextNodeInstance = Array.Empty<int>();
    private int[] _previousNodeInstance = Array.Empty<int>();
    private readonly DirtyIndexSet2D _dirtyInstances = new();
    private DirtyIndexRange2D[] _dirtyRanges = new DirtyIndexRange2D[32];
    private RhiBufferUploadRange2D[] _bulkUploadRanges = new RhiBufferUploadRange2D[32];
    private int[] _worldChangedSlots = new int[256];
    private RhiResourceHandle2D _instances;
    private int _capacity;
    private ShapeGpuInstance2D[] _cpu = Array.Empty<ShapeGpuInstance2D>();
    private ShapeDescriptor2D[] _descriptors = Array.Empty<ShapeDescriptor2D>();
    private ShapeHandle2D[] _handles = Array.Empty<ShapeHandle2D>();
    private int[] _slotToRenderIndex = Array.Empty<int>();
    private int[] _layers = Array.Empty<int>();
    private int[] _activeLayers = Array.Empty<int>();
    private int _activeLayerCount;
    private int _count;
    private long _shapePublication = -1;
    private long _shapeOrderingPublication = -1;
    private RetainedSceneChange2D<ShapeHandle2D>[] _shapeChanges = new RetainedSceneChange2D<ShapeHandle2D>[256];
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

    public ShapeRenderer2D(Scene2D scene, ShapeScene2D shapes, RhiResourceRegistry2D resources)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _shapes = shapes ?? throw new ArgumentNullException(nameof(shapes));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        var q = new UnitQuad[] { new(0, 0), new(1, 0), new(0, 1), new(1, 1) };
        _quad = resources.CreateBuffer(new RhiBufferDescriptor2D(q.Length * Marshal.SizeOf<UnitQuad>(), RhiBufferUsage2D.Vertex, "shape-quad"), MemoryMarshal.AsBytes(q.AsSpan()));
        for (var i = 0; i < _uniforms.Length; i++)
            _uniforms[i] = resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<FrameUniform>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"shape-frame-{i}"));
        _vs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, VS, "shape-vs"));
        _fs = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, FS, "shape-fs"));
        foreach (var f in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb }) { _pipelines[(int)f] = CreatePipeline(f, false); _stencilPipelines[(int)f] = CreatePipeline(f, true); }
        EnsureCapacity(256);
        _shapes.Published += OnInvalidated;
        _scene.CameraPublished += OnInvalidated;
        _scene.World.Published += OnInvalidated;
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public event EventHandler? Invalidated;
    public RhiResourceHandle2D RenderTarget { get; set; }
    public RhiLoadOperation2D LoadOperation { get; set; } = RhiLoadOperation2D.Load;
    public RhiStoreOperation2D StoreOperation { get; set; } = RhiStoreOperation2D.Store;
    public ColorRgba2D ClearColor { get; set; } = ColorRgba2D.Transparent;
    public ShapeRendererStatistics2D Statistics { get; private set; }
    public int UploadedBytes => Statistics.UploadedBytes;
    public long DirtyTrackingCpuBytes => _dirtyInstances.AllocatedBytes + (long)_dirtyRanges.Length * 8L + (long)_bulkUploadRanges.Length * 12L;

    public bool TrimRetainedMemory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_prepared) throw new InvalidOperationException("Shape retained memory cannot be compacted while a frame is prepared.");
        var target = Math.Max(16, RoundCapacity(Math.Max(1, _count)));
        if (target >= _capacity) return false;
        RecreateInstanceBuffer(target);
        return true;
    }

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ArgumentNullException.ThrowIfNull(encoder);
        PrepareLayeredFrame(context);
        try
        {
            if (_count > 0) RecordPreparedRange(encoder, 0, _count, LoadOperation, StoreOperation, ClearColor, "gpu-analytic-shapes");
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
        if (_prepared) throw new InvalidOperationException("ShapeRenderer2D layered frame is already prepared.");
        if (context.PixelWidth <= 0 || context.PixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(context));
        _prepared = true;
        _preparedUploadedBytes = 0;
        _preparedDraws = 0;
        try
        {
            var world = sceneSnapshot.World;
            var shapePublication = _shapes.PublicationVersion;
            var orderingPublication = _shapes.OrderingPublicationVersion;
            if (_shapePublication < 0 || orderingPublication != _shapeOrderingPublication)
                SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
            else if (shapePublication != _shapePublication)
                PatchShapePublication(in world);

            if (world.PublicationVersion != _worldPublication)
                PatchWorld(in world);

            UploadDirtyInstances();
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
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before preparing a shape view.");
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
        var m = view.WorldToPixels * pixelToClip;
        var u = new FrameUniform(new Vector4(m.M11, m.M21, m.M31, 0), new Vector4(m.M12, m.M22, m.M32, 0), new Vector4(viewport.Width, viewport.Height, 1f / viewport.Width, 1f / viewport.Height));
        var frameSlot = (int)(frameNumber % Frames);
        _preparedFrameSlot = checked(viewSlot * Frames + frameSlot);
        _resources.WriteBuffer(_uniforms[_preparedFrameSlot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref u, 1)));
    }

    internal void CollectPreparedLayers(HashSet<int> destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before collecting shape layers.");
        for (var index = 0; index < _activeLayerCount; index++) destination.Add(_activeLayers[index]);
    }

    internal int PreparedLayerCount => _prepared ? _activeLayerCount : 0;

    internal int GetPreparedLayer(int index)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before reading shape layers.");
        if ((uint)index >= (uint)_activeLayerCount) throw new ArgumentOutOfRangeException(nameof(index));
        return _activeLayers[index];
    }

    internal bool RecordPreparedLayer(RhiCommandEncoder2D encoder, int layer, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clearColor)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording shape layers.");
        var start = LowerBoundLayer(layer);
        if (start >= _count || _layers[start] != layer) return false;
        var end = UpperBoundLayer(layer, start);
        RecordPreparedRange(encoder, start, end - start, load, store, clearColor, $"shape-layer-{layer}");
        return true;
    }

    /// <summary>Records shape draws into an already-open unified render pass.</summary>
    internal bool RecordPreparedLayer(RhiRenderPassEncoder2D pass, int layer)
    {
        if (!_prepared) throw new InvalidOperationException("Call PrepareLayeredFrame before recording shape layers.");
        var start = LowerBoundLayer(layer);
        if (start >= _count || _layers[start] != layer) return false;
        var end = UpperBoundLayer(layer, start);
        RecordPreparedRange(pass, start, end - start);
        return true;
    }

    internal void EndLayeredFrame()
    {
        if (!_prepared) return;
        _prepared = false;
        Statistics = new ShapeRendererStatistics2D(_count, _preparedDraws, _preparedUploadedBytes, (long)_capacity * ShapeGpuInstance2D.SizeInBytes);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        _shapes.Published -= OnInvalidated;
        _scene.CameraPublished -= OnInvalidated;
        _scene.World.Published -= OnInvalidated;
        foreach (var g in _groups) if (g.IsValid && _resources.IsAlive(g)) _resources.Destroy(g);
        if (_instances.IsValid && _resources.IsAlive(_instances)) _resources.Destroy(_instances);
        foreach (var p in _pipelines) if (p.IsValid && _resources.IsAlive(p)) _resources.Destroy(p);
        if (_resources.IsAlive(_fs)) _resources.Destroy(_fs);
        if (_resources.IsAlive(_vs)) _resources.Destroy(_vs);
        foreach (var u in _uniforms) if (_resources.IsAlive(u)) _resources.Destroy(u);
        if (_resources.IsAlive(_quad)) _resources.Destroy(_quad);
        Invalidated = null;
    }

    private void SynchronizeOrdering(in ShapeSceneSnapshot2D snapshot, in WorldSnapshotLease2D world)
    {
        EnsureCapacity(Math.Max(1, snapshot.Shapes.Length));
        if (_nodeHeadBySlot.Length != 0) Array.Fill(_nodeHeadBySlot, -1);
        if (_slotToRenderIndex.Length != 0) Array.Fill(_slotToRenderIndex, -1);
        _count = 0;
        _activeLayerCount = 0;
        foreach (ref readonly var shape in snapshot.Span)
        {
            var descriptor = shape.Descriptor;
            if (!descriptor.Visible) continue;
            var index = _count++;
            EnsureSceneSlotCapacity(shape.Handle.Index + 1);
            _handles[index] = shape.Handle;
            _slotToRenderIndex[shape.Handle.Index] = index;
            _descriptors[index] = descriptor;
            _layers[index] = descriptor.Layer;
            if (_activeLayerCount == 0 || _activeLayers[_activeLayerCount - 1] != descriptor.Layer)
            {
                EnsureActiveLayerCapacity(_activeLayerCount + 1);
                _activeLayers[_activeLayerCount++] = descriptor.Layer;
            }
            _cpu[index] = BuildInstance(descriptor, in world);
            _nextNodeInstance[index] = -1;
            _previousNodeInstance[index] = -1;
            AttachNode(index, descriptor.Node);
        }
        _shapePublication = snapshot.PublicationVersion;
        _shapeOrderingPublication = _shapes.OrderingPublicationVersion;
        _worldPublication = world.PublicationVersion;
        _fullGpuDirty = true;
        _dirtyInstances.Clear();
    }

    private void PatchShapePublication(in WorldSnapshotLease2D world)
    {
        while (true)
        {
            var read = _shapes.ReadChangesSince(_shapePublication, _shapeChanges);
            if (read.HasGap)
            {
                SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                return;
            }
            if (read.Truncated)
            {
                Array.Resize(ref _shapeChanges, checked(_shapeChanges.Length * 2));
                continue;
            }

            for (var changeIndex = 0; changeIndex < read.Count; changeIndex++)
            {
                ref readonly var change = ref _shapeChanges[changeIndex];
                if ((change.Kind & (RetainedSceneChangeKind2D.Created | RetainedSceneChangeKind2D.Destroyed)) != 0)
                {
                    SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                    return;
                }
                if (!_shapes.TryCapturePublished(change.Handle, out var snapshot))
                {
                    SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                    return;
                }
                var slot = change.Handle.Index;
                if ((uint)slot >= (uint)_slotToRenderIndex.Length)
                {
                    SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                    return;
                }
                var renderIndex = _slotToRenderIndex[slot];
                var current = snapshot.Descriptor;
                // Invisible shapes intentionally have no GPU slot. Value-only mutations can be
                // ignored until a visibility/order publication performs the authoritative rebuild.
                if (renderIndex < 0 && !current.Visible) continue;
                if ((uint)renderIndex >= (uint)_count || _handles[renderIndex] != change.Handle)
                {
                    SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                    return;
                }

                var previous = _descriptors[renderIndex];
                // Ordering changes are handled before this method. Seeing one here indicates a stale/gapped journal.
                if (previous.Layer != current.Layer || previous.OrderInLayer != current.OrderInLayer || previous.Visible != current.Visible)
                {
                    SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
                    return;
                }
                if (previous.Node != current.Node)
                {
                    DetachNode(renderIndex, previous.Node);
                    AttachNode(renderIndex, current.Node);
                }
                _descriptors[renderIndex] = current;
                _cpu[renderIndex] = BuildInstance(current, in world);
                _dirtyInstances.Add(renderIndex);
            }
            _shapePublication = read.LatestPublicationVersion;
            return;
        }
    }

    private void PatchWorld(in WorldSnapshotLease2D world)
    {
        var read = world.ReadChangedSlotsSince(_worldPublication, _worldChangedSlots);
        if (read.HasGap || read.Truncated)
        {
            if (read.Truncated && _worldChangedSlots.Length < world.Count)
                Array.Resize(ref _worldChangedSlots, RoundCapacity(world.Count));
            SynchronizeOrdering(_shapes.CaptureSnapshot(), in world);
            return;
        }
        for (var change = 0; change < read.Count; change++)
        {
            var slot = _worldChangedSlots[change];
            if ((uint)slot >= (uint)_nodeHeadBySlot.Length) continue;
            for (var index = _nodeHeadBySlot[slot]; index >= 0; index = _nextNodeInstance[index])
            {
                _cpu[index] = BuildInstance(_descriptors[index], in world);
                _dirtyInstances.Add(index);
            }
        }
        _worldPublication = read.LatestPublicationVersion;
    }

    private ShapeGpuInstance2D BuildInstance(ShapeDescriptor2D d, in WorldSnapshotLease2D world)
    {
        var local = Matrix3x2.CreateTranslation(-d.Pivot) * Matrix3x2.CreateScale(d.Size) * Matrix3x2.CreateRotation(d.Rotation) * Matrix3x2.CreateTranslation(d.Position);
        var enabled = true;
        if (d.Node.IsValid)
        {
            if (!world.TryGet(d.Node, out var node) || !node.WorldEnabled) enabled = false;
            else local *= node.WorldMatrix;
        }
        return new ShapeGpuInstance2D(local, d.Size, d.Kind, d.CornerRadius, d.StrokeWidth, d.EdgeSoftnessPixels, Pack(d.Fill, enabled), Pack(d.Stroke, enabled));
    }

    private void UploadDirtyInstances()
    {
        if (_count == 0) { _fullGpuDirty = false; _dirtyInstances.Clear(); return; }
        if (_fullGpuDirty)
        {
            var bytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _count));
            _resources.WriteBuffer(_instances, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
            _fullGpuDirty = false;
            _dirtyInstances.Clear();
            return;
        }
        var ranges = _dirtyInstances.BuildRanges(ref _dirtyRanges, 1, MaximumDirtyUploadRanges);
        if (ranges > MaximumDirtyUploadRanges)
        {
            var bytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _count));
            _resources.WriteBuffer(_instances, 0, bytes);
            _preparedUploadedBytes = checked(_preparedUploadedBytes + bytes.Length);
        }
        else
        {
            EnsureBulkUploadRangeCapacity(ranges);
            var allBytes = MemoryMarshal.AsBytes(_cpu.AsSpan(0, _count));
            for (var i = 0; i < ranges; i++)
            {
                var range = _dirtyRanges[i];
                var byteOffset = checked(range.Start * ShapeGpuInstance2D.SizeInBytes);
                var byteLength = checked(range.Count * ShapeGpuInstance2D.SizeInBytes);
                _bulkUploadRanges[i] = new RhiBufferUploadRange2D(byteOffset, byteOffset, byteLength);
                _preparedUploadedBytes = checked(_preparedUploadedBytes + byteLength);
            }
            _resources.WriteBufferRanges(_instances, allBytes, _bulkUploadRanges.AsSpan(0, ranges));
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

    private void RecordPreparedRange(RhiCommandEncoder2D encoder, int start, int count, RhiLoadOperation2D load, RhiStoreOperation2D store, ColorRgba2D clearColor, string label)
    {
        if (count <= 0) return;
        var useStencil = _preparedStencilReference != 0;
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(_preparedRenderTarget, load, store, clearColor,
            useStencil ? RhiLoadOperation2D.Load : RhiLoadOperation2D.Discard, useStencil ? RhiStoreOperation2D.Store : RhiStoreOperation2D.Discard, label: label));
        RecordPreparedRange(pass, start, count);
    }

    private void RecordPreparedRange(RhiRenderPassEncoder2D pass, int start, int count)
    {
        if (count <= 0) return;
        var useStencil = _preparedStencilReference != 0;
        pass.SetViewport(_preparedViewport);
        if (_preparedScissor is { } scissor) pass.SetScissorRect(scissor); else pass.DisableScissor();
        pass.SetPipeline((useStencil ? _stencilPipelines : _pipelines)[(int)TargetFormat(_preparedRenderTarget)]);
        if (useStencil) pass.SetStencilReference(_preparedStencilReference);
        pass.SetVertexBuffer(0, _quad, 0, Marshal.SizeOf<UnitQuad>() * 4);
        pass.SetVertexBuffer(1, _instances, checked(start * ShapeGpuInstance2D.SizeInBytes), checked(count * ShapeGpuInstance2D.SizeInBytes));
        pass.SetBindGroup(GetGroup(_preparedFrameSlot));
        pass.Draw(4, count);
        _preparedDraws++;
    }

    private int LowerBoundLayer(int layer)
    {
        var lo = 0; var hi = _count;
        while (lo < hi) { var mid = lo + ((hi - lo) >> 1); if (_layers[mid] < layer) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private int UpperBoundLayer(int layer, int start)
    {
        var lo = start; var hi = _count;
        while (lo < hi) { var mid = lo + ((hi - lo) >> 1); if (_layers[mid] <= layer) lo = mid + 1; else hi = mid; }
        return lo;
    }

    private void EnsureCapacity(int required)
    {
        if (_capacity >= required) return;
        var c = Math.Max(256, _capacity);
        while (c < required) c = checked(c * 2);
        RecreateInstanceBuffer(c);
    }

    private void RecreateInstanceBuffer(int capacity)
    {
        if (_instances.IsValid && _resources.IsAlive(_instances)) _resources.Destroy(_instances);
        _instances = _resources.CreateBuffer(new RhiBufferDescriptor2D(capacity * ShapeGpuInstance2D.SizeInBytes, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, "shape-instances"));
        Array.Resize(ref _cpu, capacity);
        Array.Resize(ref _descriptors, capacity);
        Array.Resize(ref _handles, capacity);
        Array.Resize(ref _layers, capacity);
        var oldNextLength = _nextNodeInstance.Length;
        Array.Resize(ref _nextNodeInstance, capacity);
        Array.Resize(ref _previousNodeInstance, capacity);
        if (capacity > oldNextLength)
        {
            Array.Fill(_nextNodeInstance, -1, oldNextLength, capacity - oldNextLength);
            Array.Fill(_previousNodeInstance, -1, oldNextLength, capacity - oldNextLength);
        }
        _dirtyInstances.EnsureCapacity(capacity);
        _capacity = capacity;
        _fullGpuDirty = true;
    }


    private void EnsureSceneSlotCapacity(int required)
    {
        if (_slotToRenderIndex.Length >= required) return;
        var oldLength = _slotToRenderIndex.Length;
        var capacity = Math.Max(64, oldLength);
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _slotToRenderIndex, capacity);
        Array.Fill(_slotToRenderIndex, -1, oldLength, capacity - oldLength);
    }

    private void AttachNode(int renderIndex, NodeHandle2D node)
    {
        _nextNodeInstance[renderIndex] = -1;
        _previousNodeInstance[renderIndex] = -1;
        if (!node.IsValid) return;
        EnsureNodeSlotCapacity(node.Index + 1);
        var head = _nodeHeadBySlot[node.Index];
        _nextNodeInstance[renderIndex] = head;
        if (head >= 0) _previousNodeInstance[head] = renderIndex;
        _nodeHeadBySlot[node.Index] = renderIndex;
    }

    private void DetachNode(int renderIndex, NodeHandle2D node)
    {
        if (!node.IsValid) return;
        var previous = _previousNodeInstance[renderIndex];
        var next = _nextNodeInstance[renderIndex];
        if (previous >= 0) _nextNodeInstance[previous] = next;
        else if ((uint)node.Index < (uint)_nodeHeadBySlot.Length && _nodeHeadBySlot[node.Index] == renderIndex) _nodeHeadBySlot[node.Index] = next;
        if (next >= 0) _previousNodeInstance[next] = previous;
        _nextNodeInstance[renderIndex] = -1;
        _previousNodeInstance[renderIndex] = -1;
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

    private RhiResourceHandle2D CreatePipeline(RhiTextureFormat2D format, bool stencil) => _resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(_vs, _fs, [new RhiVertexBufferLayout2D(0, Marshal.SizeOf<UnitQuad>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]), new RhiVertexBufferLayout2D(1, ShapeGpuInstance2D.SizeInBytes, RhiVertexStepMode2D.Instance, [new RhiVertexAttribute2D("iRowX", 1, RhiVertexFormat2D.Float3, 0), new RhiVertexAttribute2D("iRowY", 2, RhiVertexFormat2D.Float3, 12), new RhiVertexAttribute2D("iSize", 3, RhiVertexFormat2D.Float2, 24), new RhiVertexAttribute2D("iParams", 4, RhiVertexFormat2D.Float4, 32), new RhiVertexAttribute2D("iFill", 5, RhiVertexFormat2D.UByte4Normalized, 48), new RhiVertexAttribute2D("iStroke", 6, RhiVertexFormat2D.UByte4Normalized, 52)])], [new RhiBindingLayoutEntry2D(0, "ShapeFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex | RhiShaderStageMask2D.Fragment)], topology: RhiPrimitiveTopology2D.TriangleStrip, blend: RhiBlendState2D.PremultipliedAlpha, depthStencil: stencil ? Avalonia2D.Render2D.Clipping.ClipStack2D.CreateContentStencilState() : null, colorFormat: format, depthStencilFormat: stencil ? RhiTextureFormat2D.Depth24Stencil8 : null, label: stencil ? $"analytic-shape-stencil-{format}" : $"analytic-shape-{format}"));
    private RhiResourceHandle2D GetGroup(int slot) { if (_groups[slot].IsValid && _resources.IsAlive(_groups[slot])) return _groups[slot]; return _groups[slot] = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(uniformBuffers: [new RhiUniformBufferBinding2D(0, _uniforms[slot], 0, Marshal.SizeOf<FrameUniform>())], label: $"shape-frame-bind-{slot}")); }
    private (int W, int H) TargetSize(RhiResourceHandle2D target, int surfaceWidth, int surfaceHeight) { if (!target.IsValid) return (surfaceWidth, surfaceHeight); var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target); var t = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture); return (t.Width, t.Height); }
    private RhiTextureFormat2D TargetFormat(RhiResourceHandle2D target) { if (!target.IsValid) return RhiTextureFormat2D.Rgba8Unorm; var rt = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(target); var f = _resources.GetDescriptor<RhiTextureDescriptor2D>(rt.ColorTexture).Format; if (f is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb)) throw new NotSupportedException($"Shape target format {f} is unsupported."); return f; }
    private void OnInvalidated(object? s, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
    private void OnGpuStateInvalidated(object? s, RhiGpuStateInvalidatedEventArgs2D e) { _fullGpuDirty = true; Invalidated?.Invoke(this, EventArgs.Empty); }
    private static uint Pack(ColorRgba2D c, bool enabled = true) { c = c.Clamped(); static int B(float v) => (int)MathF.Round(Math.Clamp(v, 0, 1) * 255); var alpha = enabled ? c.A : 0f; return (uint)(B(c.R) | B(c.G) << 8 | B(c.B) << 16 | B(alpha) << 24); }
    private static int RoundCapacity(int required) { var value = 16; while (value < required) value = checked(value * 2); return value; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private readonly struct UnitQuad(float x, float y) { public readonly float X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct FrameUniform(Vector4 x, Vector4 y, Vector4 viewport) { public Vector4 X = x, Y = y, Viewport = viewport; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private readonly struct ShapeGpuInstance2D { public const int SizeInBytes = 56; public ShapeGpuInstance2D(Matrix3x2 m, Vector2 size, ShapeKind2D kind, float radius, float stroke, float softness, uint fill, uint strokeColor) { X0 = m.M11; X1 = m.M21; X2 = m.M31; Y0 = m.M12; Y1 = m.M22; Y2 = m.M32; SX = size.X; SY = size.Y; Kind = (float)kind; Radius = radius; StrokeWidth = stroke; Softness = softness; Fill = fill; Stroke = strokeColor; } public readonly float X0, X1, X2, Y0, Y1, Y2, SX, SY, Kind, Radius, StrokeWidth, Softness; public readonly uint Fill, Stroke; }
    private const string VS="""
#version 300 es
precision highp float;layout(location=0)in vec2 aCorner;layout(location=1)in vec3 iRowX;layout(location=2)in vec3 iRowY;layout(location=3)in vec2 iSize;layout(location=4)in vec4 iParams;layout(location=5)in vec4 iFill;layout(location=6)in vec4 iStroke;layout(std140)uniform ShapeFrame{vec4 uX;vec4 uY;vec4 uViewport;};out vec2 vLocal;out vec2 vSize;out vec4 vParams;out vec4 vFill;out vec4 vStroke;void main(){vec3 c=vec3(aCorner,1.0);vec2 w=vec2(dot(c,iRowX),dot(c,iRowY));vec3 p=vec3(w,1.0);gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0,1);vLocal=(aCorner-0.5)*iSize;vSize=iSize;vParams=iParams;vFill=iFill;vStroke=iStroke;}
""";
    private const string FS="""
#version 300 es
precision highp float;in vec2 vLocal;in vec2 vSize;in vec4 vParams;in vec4 vFill;in vec4 vStroke;out vec4 outColor;
float sdRoundBox(vec2 p,vec2 b,float r){vec2 q=abs(p)-b+vec2(r);return min(max(q.x,q.y),0.0)+length(max(q,0.0))-r;}
void main(){float kind=vParams.x;float radius=vParams.y;float stroke=vParams.z;float halfMin=0.5*min(vSize.x,vSize.y);float d;if(kind<1.5)d=sdRoundBox(vLocal,vSize*0.5,0.0);else if(kind<2.5)d=sdRoundBox(vLocal,vSize*0.5,min(radius,halfMin));else if(kind<3.5){vec2 n=vLocal/max(vSize*0.5,vec2(0.0001));d=(length(n)-1.0)*halfMin;}else{vec2 b=vSize*0.5;float r=halfMin;vec2 q=vec2(abs(vLocal.x)-max(b.x-r,0.0),vLocal.y);d=length(q)-r;}float aa=max(fwidth(d)*vParams.w,0.35);float outer=1.0-smoothstep(-aa,aa,d);float inner=stroke>0.0?1.0-smoothstep(-aa,aa,d+stroke):outer;float strokeCov=max(outer-inner,0.0);float fillCov=inner;float a=vFill.a*fillCov+vStroke.a*strokeCov;vec3 premul=vFill.rgb*(vFill.a*fillCov)+vStroke.rgb*(vStroke.a*strokeCov);outColor=vec4(premul,a);}
""";
}
