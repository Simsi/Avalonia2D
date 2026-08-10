using System.Runtime.InteropServices;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;

namespace Avalonia2D.Render2D.Sprites;

internal readonly record struct RetainedSpriteUpload2D(
    RhiResourceHandle2D Buffer,
    int BaseOffset,
    int InstanceCount,
    int UploadedBytes,
    int UploadRangeCount,
    int DirtyInstanceCount,
    bool FullUpload);

/// <summary>
/// Retained GPU instance storage. Incremental uploads are driven by explicit output indices emitted
/// by SpriteRenderPlanner2D. Each frame-in-flight mirror accumulates only the K indices changed since
/// that mirror was last used; no O(visible-N) instance-version comparison is performed.
/// </summary>
internal sealed class RetainedSpriteInstanceBuffer2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly int _framesInFlight;
    private readonly int _maximumViews;
    private readonly int _mergeGapInstances;
    private readonly int _maximumUploadRanges;
    private readonly MirrorState[] _states;
    private readonly long[] _lastBroadcastPlanVersions;
    private readonly long[] _lastBroadcastStructureVersions;
    private readonly List<RhiResourceHandle2D> _retiredBuffers = new(2);
    private DirtyIndexRange2D[] _ranges = new DirtyIndexRange2D[128];
    private RhiBufferUploadRange2D[] _uploadRanges = new RhiBufferUploadRange2D[128];
    private int _capacityPerView;
    private int _allocatedViews = 1;
    private int _activeViews = 1;
    private bool _disposed;

    public RetainedSpriteInstanceBuffer2D(
        RhiResourceRegistry2D resources,
        int initialCapacityPerView,
        int framesInFlight,
        int maximumViews,
        int mergeGapInstances,
        int maximumUploadRanges)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (initialCapacityPerView < 1) throw new ArgumentOutOfRangeException(nameof(initialCapacityPerView));
        if (framesInFlight < 2 || framesInFlight > 8) throw new ArgumentOutOfRangeException(nameof(framesInFlight));
        if (maximumViews < 1 || maximumViews > 32) throw new ArgumentOutOfRangeException(nameof(maximumViews));
        if (mergeGapInstances < 0 || mergeGapInstances > 256) throw new ArgumentOutOfRangeException(nameof(mergeGapInstances));
        if (maximumUploadRanges < 1 || maximumUploadRanges > 4096) throw new ArgumentOutOfRangeException(nameof(maximumUploadRanges));
        _framesInFlight = framesInFlight;
        _maximumViews = maximumViews;
        _mergeGapInstances = mergeGapInstances;
        _maximumUploadRanges = maximumUploadRanges;
        _capacityPerView = RoundCapacity(initialCapacityPerView);
        _states = new MirrorState[checked(framesInFlight * maximumViews)];
        for (var i = 0; i < _states.Length; i++) _states[i] = new MirrorState();
        _lastBroadcastPlanVersions = new long[maximumViews];
        _lastBroadcastStructureVersions = new long[maximumViews];
        Array.Fill(_lastBroadcastPlanVersions, -1L);
        Array.Fill(_lastBroadcastStructureVersions, -1L);
        Buffer = CreateBuffer(_capacityPerView);
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public RhiResourceHandle2D Buffer { get; private set; }
    public int CapacityPerView => _capacityPerView;
    public long RetainedGpuBytes => checked((long)_capacityPerView * SpriteGpuInstance2D.SizeInBytes * _framesInFlight * _allocatedViews);
    public long DirtyTrackingCpuBytes
    {
        get
        {
            long bytes = 0;
            for (var index = 0; index < _states.Length; index++) bytes = checked(bytes + _states[index].Dirty.AllocatedBytes);
            return bytes;
        }
    }

    public void BeginFrame()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        for (var index = 0; index < _retiredBuffers.Count; index++)
        {
            var buffer = _retiredBuffers[index];
            if (_resources.IsAlive(buffer)) _resources.Destroy(buffer);
        }
        _retiredBuffers.Clear();
    }

    public void ConfigureViewCount(int viewCount)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (viewCount < 1 || viewCount > _maximumViews) throw new ArgumentOutOfRangeException(nameof(viewCount));
        _activeViews = viewCount;
        if (viewCount <= _allocatedViews) return;
        var old = Buffer;
        _allocatedViews = viewCount;
        Buffer = CreateBuffer(_capacityPerView);
        InvalidateAllStates();
        Retire(old);
    }

    public bool TrimExcess()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var maximumCount = 0;
        var stateLimit = checked(_activeViews * _framesInFlight);
        for (var index = 0; index < stateLimit; index++)
            maximumCount = Math.Max(maximumCount, _states[index].Count);
        var targetCapacity = RoundCapacity(Math.Max(1, maximumCount));
        if (_allocatedViews == _activeViews && _capacityPerView == targetCapacity) return false;
        var old = Buffer;
        _allocatedViews = _activeViews;
        _capacityPerView = targetCapacity;
        Buffer = CreateBuffer(_capacityPerView);
        InvalidateAllStates();
        Retire(old);
        EngineLog2D.Information("SpriteRenderer.RetainedCompact", $"Compacted retained sprite storage to {_capacityPerView:N0} instances × {_allocatedViews} view(s).");
        return true;
    }

    public RetainedSpriteUpload2D Prepare(
        int viewSlot,
        long frameNumber,
        ReadOnlySpan<SpriteGpuInstance2D> instances,
        ReadOnlySpan<int> patchIndices,
        int patchCount,
        long planVersion,
        long structureVersion)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if ((uint)viewSlot >= (uint)_activeViews) throw new ArgumentOutOfRangeException(nameof(viewSlot));
        if (frameNumber < 0) throw new ArgumentOutOfRangeException(nameof(frameNumber));
        if (patchCount < 0 || patchCount > patchIndices.Length) throw new ArgumentOutOfRangeException(nameof(patchCount));
        if (planVersion < 0) throw new ArgumentOutOfRangeException(nameof(planVersion));
        if (structureVersion < 0) throw new ArgumentOutOfRangeException(nameof(structureVersion));
        EnsureCapacity(instances.Length);
        EnsureViewStateCapacity(viewSlot, instances.Length);
        BroadcastPlanChanges(viewSlot, instances.Length, patchIndices.Slice(0, patchCount), planVersion, structureVersion);

        var frameSlot = (int)(frameNumber % _framesInFlight);
        var stateIndex = checked(viewSlot * _framesInFlight + frameSlot);
        var state = _states[stateIndex];
        var baseOffset = checked(stateIndex * _capacityPerView * SpriteGpuInstance2D.SizeInBytes);

        if (instances.IsEmpty)
        {
            state.ClearPending();
            state.Count = 0;
            state.PlanVersion = planVersion;
            state.StructureVersion = structureVersion;
            state.Valid = true;
            return new RetainedSpriteUpload2D(Buffer, baseOffset, 0, 0, 0, 0, false);
        }

        var forceFullUpload = !state.Valid || state.Count != instances.Length || state.StructureVersion != structureVersion;
        if (!forceFullUpload && state.PlanVersion == planVersion && state.DirtyCount == 0)
            return new RetainedSpriteUpload2D(Buffer, baseOffset, instances.Length, 0, 0, 0, false);

        var dirtyInstanceCount = state.DirtyCount;
        var rangeCount = forceFullUpload ? 1 : BuildDirtyRanges(state);
        var fullUpload = forceFullUpload || rangeCount > _maximumUploadRanges;
        if (fullUpload)
        {
            rangeCount = 1;
            EnsureRangeCapacity(1);
            _ranges[0] = new DirtyIndexRange2D(0, instances.Length);
            dirtyInstanceCount = instances.Length;
        }

        var uploadedBytes = 0;
        EnsureRangeCapacity(rangeCount);
        var allBytes = MemoryMarshal.AsBytes(instances);
        for (var rangeIndex = 0; rangeIndex < rangeCount; rangeIndex++)
        {
            var range = _ranges[rangeIndex];
            var sourceOffset = checked(range.Start * SpriteGpuInstance2D.SizeInBytes);
            var byteLength = checked(range.Count * SpriteGpuInstance2D.SizeInBytes);
            var destinationOffset = checked(baseOffset + sourceOffset);
            _uploadRanges[rangeIndex] = new RhiBufferUploadRange2D(sourceOffset, destinationOffset, byteLength);
            uploadedBytes = checked(uploadedBytes + byteLength);
        }
        _resources.WriteBufferRanges(Buffer, allBytes, _uploadRanges.AsSpan(0, rangeCount));

        state.ClearPending();
        state.Count = instances.Length;
        state.PlanVersion = planVersion;
        state.StructureVersion = structureVersion;
        state.Valid = true;
        return new RetainedSpriteUpload2D(Buffer, baseOffset, instances.Length, uploadedBytes, rangeCount, dirtyInstanceCount, fullUpload);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        if (_resources.IsAlive(Buffer)) _resources.Destroy(Buffer);
        for (var index = 0; index < _retiredBuffers.Count; index++)
        {
            var buffer = _retiredBuffers[index];
            if (_resources.IsAlive(buffer)) _resources.Destroy(buffer);
        }
        _retiredBuffers.Clear();
    }

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
        => InvalidateAllStates();

    private void BroadcastPlanChanges(
        int viewSlot,
        int instanceCount,
        ReadOnlySpan<int> patchIndices,
        long planVersion,
        long structureVersion)
    {
        var previousStructure = _lastBroadcastStructureVersions[viewSlot];
        var previousPlan = _lastBroadcastPlanVersions[viewSlot];

        if (previousStructure != structureVersion || (previousPlan >= 0 && planVersion < previousPlan))
        {
            InvalidateViewStates(viewSlot);
            _lastBroadcastStructureVersions[viewSlot] = structureVersion;
            _lastBroadcastPlanVersions[viewSlot] = planVersion;
            return;
        }

        if (previousPlan == planVersion) return;

        if (!patchIndices.IsEmpty)
        {
            var stateStart = checked(viewSlot * _framesInFlight);
            var stateEnd = stateStart + _framesInFlight;
            for (var stateIndex = stateStart; stateIndex < stateEnd; stateIndex++)
            {
                var state = _states[stateIndex];
                if (!state.Valid || state.StructureVersion != structureVersion || state.Count != instanceCount) continue;
                state.AddDirty(patchIndices, instanceCount);
            }
        }

        _lastBroadcastPlanVersions[viewSlot] = planVersion;
    }

    private int BuildDirtyRanges(MirrorState state)
        => state.Dirty.BuildRanges(ref _ranges, _mergeGapInstances, _maximumUploadRanges);

    private void EnsureCapacity(int required)
    {
        if (required <= _capacityPerView) return;
        var next = _capacityPerView;
        while (next < required) next = checked(next * 2);
        var old = Buffer;
        _capacityPerView = next;
        Buffer = CreateBuffer(next);
        InvalidateAllStates();
        Retire(old);
        EngineLog2D.Information("SpriteRenderer.RetainedCapacity", $"Grew retained sprite capacity to {next:N0} instances per view.");
    }

    private void EnsureViewStateCapacity(int viewSlot, int required)
    {
        var start = checked(viewSlot * _framesInFlight);
        var end = start + _framesInFlight;
        for (var index = start; index < end; index++) _states[index].EnsureCapacity(required);
    }

    private void InvalidateViewStates(int viewSlot)
    {
        var start = checked(viewSlot * _framesInFlight);
        var end = start + _framesInFlight;
        for (var index = start; index < end; index++)
        {
            _states[index].ClearPending();
            _states[index].Valid = false;
        }
    }

    private void InvalidateAllStates()
    {
        foreach (var state in _states)
        {
            state.ClearPending();
            state.Valid = false;
        }
    }

    private void Retire(RhiResourceHandle2D buffer)
    {
        if (!buffer.IsValid || !_resources.IsAlive(buffer)) return;
        _retiredBuffers.Add(buffer);
    }

    private RhiResourceHandle2D CreateBuffer(int capacityPerView)
    {
        var bytes = checked(capacityPerView * SpriteGpuInstance2D.SizeInBytes * _framesInFlight * _allocatedViews);
        return _resources.CreateBuffer(new RhiBufferDescriptor2D(
            bytes,
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
            "sprite-retained-instance-buffer"));
    }

    private void EnsureRangeCapacity(int required)
    {
        if (_ranges.Length >= required) return;
        var next = _ranges.Length;
        while (next < required) next = checked(next * 2);
        Array.Resize(ref _ranges, next);
        Array.Resize(ref _uploadRanges, next);
    }

    private static int RoundCapacity(int required)
    {
        var capacity = 16;
        while (capacity < required) capacity = checked(capacity * 2);
        return capacity;
    }

    private sealed class MirrorState
    {
        public readonly DirtyIndexSet2D Dirty = new();
        public int DirtyCount => Dirty.Count;
        public int Count;
        public long PlanVersion = -1;
        public long StructureVersion = -1;
        public bool Valid;

        public void EnsureCapacity(int required) => Dirty.EnsureCapacity(required);

        public void AddDirty(ReadOnlySpan<int> indices, int instanceCount)
        {
            Dirty.EnsureCapacity(instanceCount);
            for (var index = 0; index < indices.Length; index++)
            {
                var output = indices[index];
                if ((uint)output >= (uint)instanceCount)
                    throw new InvalidOperationException($"Sprite planner emitted invalid retained patch index {output} for {instanceCount} instances.");
                Dirty.Add(output);
            }
        }

        public void ClearPending() => Dirty.Clear();
    }

}
