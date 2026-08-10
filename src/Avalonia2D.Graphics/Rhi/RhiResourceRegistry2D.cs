namespace Avalonia2D.Graphics.Rhi;

/// <summary>
/// Retained RHI metadata plus a bounded immutable upload journal. Streaming and GPU-mutated
/// resources do not keep a full managed mirror. Upload bytes live in reusable staging pages until
/// both the registry journal and the backend-owned submission snapshot release them.
/// </summary>
public sealed class RhiResourceRegistry2D : IDisposable
{
    internal const int MaximumJournalEntries = 8192;
    private const int BufferMergeGapBytes = 256;

    private readonly object _gate = new();
    private readonly Dictionary<int, ResourceEntry> _resources = new();
    // Immutable recording metadata is published by handle id. Command recording is render-thread hot-path
    // work and must not contend on the registry mutation lock for immutable descriptors. Slots are only
    // replaced while holding _gate and are read with Volatile.Read; resource ids are monotonic.
    private ResourceEntry?[] _recordingEntries = new ResourceEntry?[256];
    private readonly Dictionary<int, HashSet<int>> _dependents = new();
    // Streaming bootstrap payloads are created in monotonically increasing serial order. Tracking
    // only those entries avoids an O(total RHI resources) scan on every successful submission ACK.
    private readonly Queue<ResourceEntry> _pendingBootstrapReleases = new();
    private readonly RhiUploadArena2D _uploadArena = new();
    private readonly RhiRegistryChange2D[] _journal = new RhiRegistryChange2D[MaximumJournalEntries];
    private int _journalStart;
    private int _journalCount;
    private int _nextId;
    private long _serial;
    private long _oldestRetainedSerial = 1;
    private long _acknowledgedSerial;
    private int _contextGeneration;
    private RhiDeviceCapabilities2D? _deviceCapabilities;

    private int _notificationDepth;
    private int _notificationSuppressDepth;
    private int _notificationOwnerThreadId;
    private bool _notificationPending;
    private long _notificationCount;
    private long _rawMutationCount;
    private long _coalescedMutationCount;
    private bool _disposed;

    public event EventHandler? Changed;

    /// <summary>
    /// Raised before frame recording when a different GPU context generation becomes active.
    /// Streaming/GpuMutable owners must republish whatever state the new context needs.
    /// </summary>
    public event EventHandler<RhiGpuStateInvalidatedEventArgs2D>? GpuStateInvalidated;

    public long Serial => Interlocked.Read(ref _serial);

    /// <summary>Latest hardware/API limits reported by the active backend, or null before device initialization.</summary>
    public RhiDeviceCapabilities2D? DeviceCapabilities
    {
        get { lock (_gate) { ThrowIfDisposed(); return _deviceCapabilities; } }
    }

    /// <summary>Publishes backend capabilities so backend-neutral resource owners can choose legal retained layouts.</summary>
    public void UpdateDeviceCapabilities(RhiDeviceCapabilities2D capabilities)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        lock (_gate)
        {
            ThrowIfDisposed();
            _deviceCapabilities = capabilities;
        }
    }

    public RhiResourceUpdateBatch2D BeginUpdateBatch()
        => BeginNotificationScope(suppressNotifications: false);

    internal RhiResourceUpdateBatch2D BeginFrameTransaction()
        => BeginNotificationScope(suppressNotifications: true);

    internal void NotifyContextGeneration(int contextGeneration)
    {
        if (contextGeneration <= 0) throw new ArgumentOutOfRangeException(nameof(contextGeneration));
        EventHandler<RhiGpuStateInvalidatedEventArgs2D>? handler;
        int previous;
        lock (_gate)
        {
            ThrowIfDisposed();
            previous = _contextGeneration;
            if (previous == contextGeneration) return;
            _contextGeneration = contextGeneration;
            handler = previous == 0 ? null : GpuStateInvalidated;
        }
        handler?.Invoke(this, new RhiGpuStateInvalidatedEventArgs2D(previous, contextGeneration));
    }

    public RhiResourceHandle2D CreateBuffer(RhiBufferDescriptor2D descriptor, ReadOnlySpan<byte> initialData = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (initialData.Length > descriptor.SizeInBytes)
            throw new ArgumentException("Initial data exceeds the buffer size.", nameof(initialData));

        var residency = ResolveResidency(descriptor);
        if (residency == RhiResourceResidency2D.GpuOnly && !initialData.IsEmpty)
            throw new ArgumentException("GpuOnly buffers cannot receive CPU initial data.", nameof(initialData));

        var retainedData = residency == RhiResourceResidency2D.Retained
            ? new byte[descriptor.SizeInBytes]
            : Array.Empty<byte>();
        if (!initialData.IsEmpty && retainedData.Length != 0) initialData.CopyTo(retainedData);
        return Create(RhiResourceKind2D.Buffer, descriptor, residency, retainedData, initialData);
    }

    public RhiResourceHandle2D CreateTexture(RhiTextureDescriptor2D descriptor, ReadOnlySpan<byte> initialData = default)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (descriptor.Format == RhiTextureFormat2D.Depth24Stencil8 && !initialData.IsEmpty)
            throw new ArgumentException("Depth/stencil textures do not accept initial pixel data.", nameof(initialData));

        var expected = descriptor.GetTotalDataSize();
        if (!initialData.IsEmpty && initialData.Length != expected)
            throw new ArgumentException($"Texture initial data must contain exactly {expected} bytes.", nameof(initialData));

        var residency = ResolveResidency(descriptor);
        if (residency == RhiResourceResidency2D.GpuOnly && !initialData.IsEmpty)
            throw new ArgumentException("GpuOnly textures cannot receive CPU initial data.", nameof(initialData));

        var retainedData = residency == RhiResourceResidency2D.Retained &&
            descriptor.Format != RhiTextureFormat2D.Depth24Stencil8
                ? new byte[expected]
                : Array.Empty<byte>();
        if (!initialData.IsEmpty && retainedData.Length != 0) initialData.CopyTo(retainedData);
        return Create(RhiResourceKind2D.Texture, descriptor, residency, retainedData, initialData);
    }

    public RhiResourceHandle2D CreateSampler(RhiSamplerDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!float.IsFinite(descriptor.MaximumAnisotropy) || descriptor.MaximumAnisotropy < 1f)
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Maximum anisotropy must be finite and at least one.");
        if (descriptor.MaximumAnisotropy > 1f)
            throw new NotSupportedException("Anisotropic sampling is outside the portable Stage 2 OpenGL/WebGL2 contract.");
        return Create(RhiResourceKind2D.Sampler, descriptor, RhiResourceResidency2D.GpuOnly, Array.Empty<byte>(), default);
    }

    public RhiResourceHandle2D CreateShaderModule(RhiShaderModuleDescriptor2D descriptor)
        => Create(
            RhiResourceKind2D.ShaderModule,
            descriptor ?? throw new ArgumentNullException(nameof(descriptor)),
            RhiResourceResidency2D.GpuOnly,
            Array.Empty<byte>(),
            default);

    public RhiResourceHandle2D CreateRenderPipeline(RhiRenderPipelineDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        RhiResourceHandle2D handle;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var vertex = (RhiShaderModuleDescriptor2D)ValidateHandleLocked(descriptor.VertexShader, RhiResourceKind2D.ShaderModule).Descriptor;
            var fragment = (RhiShaderModuleDescriptor2D)ValidateHandleLocked(descriptor.FragmentShader, RhiResourceKind2D.ShaderModule).Descriptor;
            if (vertex.Stage != RhiShaderStage2D.Vertex)
                throw new ArgumentException("VertexShader must reference a vertex-stage shader module.", nameof(descriptor));
            if (fragment.Stage != RhiShaderStage2D.Fragment)
                throw new ArgumentException("FragmentShader must reference a fragment-stage shader module.", nameof(descriptor));
            handle = CreateLocked(
                RhiResourceKind2D.RenderPipeline,
                descriptor,
                RhiResourceResidency2D.GpuOnly,
                Array.Empty<byte>(),
                default,
                out changed);
        }
        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    public RhiResourceHandle2D CreateBindGroup(RhiBindGroupDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        RhiResourceHandle2D handle;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            foreach (var binding in descriptor.Textures)
            {
                var textureEntry = ValidateHandleLocked(binding.Texture, RhiResourceKind2D.Texture);
                var texture = (RhiTextureDescriptor2D)textureEntry.Descriptor;
                if ((texture.Usage & RhiTextureUsage2D.Sampled) == 0)
                    throw new ArgumentException($"Texture {binding.Texture} was not created with Sampled usage.", nameof(descriptor));
                ValidateHandleLocked(binding.Sampler, RhiResourceKind2D.Sampler);
            }
            foreach (var binding in descriptor.UniformBuffers)
            {
                var entry = ValidateHandleLocked(binding.Buffer, RhiResourceKind2D.Buffer);
                var buffer = (RhiBufferDescriptor2D)entry.Descriptor;
                if ((buffer.Usage & RhiBufferUsage2D.Uniform) == 0)
                    throw new ArgumentException($"Buffer {binding.Buffer} was not created with Uniform usage.", nameof(descriptor));
                if (binding.Size > buffer.SizeInBytes || binding.Offset > buffer.SizeInBytes - binding.Size)
                    throw new ArgumentOutOfRangeException(nameof(descriptor), "Uniform-buffer binding exceeds the buffer bounds.");
            }
            handle = CreateLocked(
                RhiResourceKind2D.BindGroup,
                descriptor,
                RhiResourceResidency2D.GpuOnly,
                Array.Empty<byte>(),
                default,
                out changed);
        }
        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    public RhiResourceHandle2D CreateRenderTarget(RhiRenderTargetDescriptor2D descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        RhiResourceHandle2D handle;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var colorEntry = ValidateHandleLocked(descriptor.ColorTexture, RhiResourceKind2D.Texture);
            var color = (RhiTextureDescriptor2D)colorEntry.Descriptor;
            if ((color.Usage & RhiTextureUsage2D.RenderTarget) == 0)
                throw new ArgumentException("Color attachment texture must have RenderTarget usage.", nameof(descriptor));
            if (color.Format == RhiTextureFormat2D.Depth24Stencil8)
                throw new ArgumentException("Color attachment cannot use a depth/stencil format.", nameof(descriptor));
            if ((uint)descriptor.ColorLayer >= (uint)color.ArrayLayers)
                throw new ArgumentOutOfRangeException(nameof(descriptor.ColorLayer));
            if (descriptor.DepthStencilTexture.IsValid)
            {
                var depthEntry = ValidateHandleLocked(descriptor.DepthStencilTexture, RhiResourceKind2D.Texture);
                var depth = (RhiTextureDescriptor2D)depthEntry.Descriptor;
                if ((depth.Usage & RhiTextureUsage2D.RenderTarget) == 0 || depth.Format != RhiTextureFormat2D.Depth24Stencil8)
                    throw new ArgumentException("Depth/stencil attachment must be a render-target Depth24Stencil8 texture.", nameof(descriptor));
                if (depth.Width != color.Width || depth.Height != color.Height)
                    throw new ArgumentException("Color and depth/stencil attachments must have identical dimensions.", nameof(descriptor));
                if (depth.SampleCount != color.SampleCount)
                    throw new ArgumentException("Color and depth/stencil attachments must have identical sample counts.", nameof(descriptor));
                if ((uint)descriptor.DepthStencilLayer >= (uint)depth.ArrayLayers)
                    throw new ArgumentOutOfRangeException(nameof(descriptor.DepthStencilLayer));
            }
            handle = CreateLocked(
                RhiResourceKind2D.RenderTarget,
                descriptor,
                RhiResourceResidency2D.GpuOnly,
                Array.Empty<byte>(),
                default,
                out changed);
        }
        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    public void WriteBuffer(RhiResourceHandle2D buffer, int destinationOffset, ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(buffer, RhiResourceKind2D.Buffer);
            var descriptor = (RhiBufferDescriptor2D)entry.Descriptor;
            if (entry.Residency == RhiResourceResidency2D.GpuOnly)
                throw new InvalidOperationException($"Buffer {buffer} is GPU-only and cannot receive CPU writes.");
            if ((descriptor.Usage & RhiBufferUsage2D.CopyDestination) == 0 &&
                (descriptor.Usage & RhiBufferUsage2D.Dynamic) == 0)
                throw new InvalidOperationException($"Buffer {buffer} does not allow CPU updates.");
            if (destinationOffset < 0 || data.Length > descriptor.SizeInBytes - destinationOffset)
                throw new ArgumentOutOfRangeException(nameof(destinationOffset));

            AppendBufferUpdateLocked(entry, destinationOffset, data);
            changed = PrepareChangedNotificationLocked();
        }
        changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Uploads multiple regions of one dynamic buffer under one registry transaction. The source span
    /// remains caller-owned; every range is copied into the reusable staging arena before return.
    /// </summary>
    public void WriteBufferRanges(
        RhiResourceHandle2D buffer,
        ReadOnlySpan<byte> source,
        ReadOnlySpan<RhiBufferUploadRange2D> ranges)
    {
        if (ranges.IsEmpty) return;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(buffer, RhiResourceKind2D.Buffer);
            var descriptor = (RhiBufferDescriptor2D)entry.Descriptor;
            if (entry.Residency == RhiResourceResidency2D.GpuOnly)
                throw new InvalidOperationException($"Buffer {buffer} is GPU-only and cannot receive CPU writes.");
            if ((descriptor.Usage & RhiBufferUsage2D.CopyDestination) == 0 &&
                (descriptor.Usage & RhiBufferUsage2D.Dynamic) == 0)
                throw new InvalidOperationException($"Buffer {buffer} does not allow CPU updates.");

            // Validate the complete transaction before mutating retained bytes, serials or journal entries.
            // A bad later range must never leave an unnotified partial upload behind.
            for (var index = 0; index < ranges.Length; index++)
                ranges[index].Validate(source.Length, descriptor.SizeInBytes);
            for (var index = 0; index < ranges.Length; index++)
            {
                var range = ranges[index];
                AppendBufferUpdateLocked(entry, range.DestinationOffset, source.Slice(range.SourceOffset, range.Length));
            }
            changed = PrepareChangedNotificationLocked();
        }
        changed?.Invoke(this, EventArgs.Empty);
    }

    public void WriteTextureRegion(
        RhiResourceHandle2D texture,
        int layer,
        int mipLevel,
        int x,
        int y,
        int width,
        int height,
        ReadOnlySpan<byte> data,
        int sourceRowPitch = 0)
    {
        if (data.IsEmpty) throw new ArgumentException("Texture update data cannot be empty.", nameof(data));
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(texture, RhiResourceKind2D.Texture);
            var descriptor = (RhiTextureDescriptor2D)entry.Descriptor;
            if (entry.Residency == RhiResourceResidency2D.GpuOnly)
                throw new InvalidOperationException($"Texture {texture} is GPU-only and cannot receive CPU writes.");
            if ((descriptor.Usage & RhiTextureUsage2D.CopyDestination) == 0)
                throw new InvalidOperationException($"Texture {texture} does not allow subregion updates.");
            if (descriptor.Format == RhiTextureFormat2D.Depth24Stencil8)
                throw new NotSupportedException("Depth/stencil subregion uploads are not supported.");
            if ((uint)layer >= (uint)descriptor.ArrayLayers || (uint)mipLevel >= (uint)descriptor.MipLevels)
                throw new ArgumentOutOfRangeException(nameof(layer));

            var mipWidth = descriptor.GetMipWidth(mipLevel);
            var mipHeight = descriptor.GetMipHeight(mipLevel);
            if (x < 0 || y < 0 || width <= 0 || height <= 0 ||
                width > mipWidth - x || height > mipHeight - y)
                throw new ArgumentOutOfRangeException(nameof(x), "Texture update region exceeds the subresource bounds.");

            var tightPitch = checked(width * descriptor.BytesPerPixel);
            sourceRowPitch = sourceRowPitch == 0 ? tightPitch : sourceRowPitch;
            if (sourceRowPitch < tightPitch || data.Length < checked(sourceRowPitch * height))
                throw new ArgumentException("Texture update data is smaller than the requested region.", nameof(data));

            EnsureJournalAppendIsSafeLocked();

            if (entry.RetainedData.Length != 0)
            {
                var destinationBase = descriptor.GetSubresourceOffset(layer, mipLevel);
                var destinationPitch = checked(mipWidth * descriptor.BytesPerPixel);
                var destinationOffset = checked(destinationBase + y * destinationPitch + x * descriptor.BytesPerPixel);
                for (var row = 0; row < height; row++)
                    data.Slice(row * sourceRowPitch, tightPitch)
                        .CopyTo(entry.RetainedData.AsSpan(destinationOffset + row * destinationPitch, tightPitch));
            }

            var slice = _uploadArena.CopyRows(data, sourceRowPitch, tightPitch, height);
            _rawMutationCount++;
            AppendChangeLocked(RhiRegistryChange2D.UpdateTexture(
                NextSerialLocked(),
                texture,
                new RhiTextureUpdate2D(
                    layer, mipLevel, x, y, width, height, tightPitch,
                    slice.Source, slice.Offset, tightPitch, slice)));
            changed = PrepareChangedNotificationLocked();
        }
        changed?.Invoke(this, EventArgs.Empty);
    }

    public void Destroy(RhiResourceHandle2D handle)
    {
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(handle, handle.Kind);
            if (_dependents.TryGetValue(handle.Id, out var dependents) && dependents.Count != 0)
            {
                var dependentId = dependents.First();
                var dependent = _resources[dependentId].Handle;
                throw new InvalidOperationException($"Cannot destroy {handle}; active resource {dependent} depends on it.");
            }

            EnsureJournalAppendIsSafeLocked();
            RemoveDependencyEdgesLocked(entry);
            _dependents.Remove(handle.Id);
            UnpublishRecordingEntryLocked(entry);
            _resources.Remove(handle.Id);
            entry.ReleaseBootstrap();
            _rawMutationCount++;
            AppendChangeLocked(RhiRegistryChange2D.Destroy(NextSerialLocked(), handle));
            changed = PrepareChangedNotificationLocked();
        }
        changed?.Invoke(this, EventArgs.Empty);
    }

    public bool IsAlive(RhiResourceHandle2D handle)
    {
        lock (_gate)
            return !_disposed && _resources.TryGetValue(handle.Id, out var entry) && entry.Handle == handle;
    }

    public TDescriptor GetDescriptor<TDescriptor>(RhiResourceHandle2D handle) where TDescriptor : class
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(handle, handle.Kind);
            return entry.Descriptor as TDescriptor
                ?? throw new InvalidOperationException(
                    $"Resource {handle} does not contain descriptor {typeof(TDescriptor).Name}.");
        }
    }

    /// <summary>
    /// Lock-free immutable descriptor lookup for synchronous command recording. Resource creation and
    /// destruction publish/unpublish one immutable slot under the registry lock. Submission still performs
    /// authoritative referenced-resource validation before a backend consumes the command buffer.
    /// </summary>
    internal TDescriptor GetRecordingDescriptor<TDescriptor>(RhiResourceHandle2D handle, RhiResourceKind2D expectedKind) where TDescriptor : class
        => GetRecordingEntry(handle, expectedKind).Descriptor as TDescriptor
            ?? throw new InvalidOperationException($"Resource {handle} does not contain descriptor {typeof(TDescriptor).Name}.");

    internal TMetadata GetRecordingMetadata<TMetadata>(RhiResourceHandle2D handle, RhiResourceKind2D expectedKind) where TMetadata : class
        => GetRecordingEntry(handle, expectedKind).RecordingMetadata as TMetadata
            ?? throw new InvalidOperationException($"Resource {handle} does not contain recording metadata {typeof(TMetadata).Name}.");

    private ResourceEntry GetRecordingEntry(RhiResourceHandle2D handle, RhiResourceKind2D expectedKind)
    {
        if (!handle.IsValid || handle.Kind != expectedKind)
            throw new InvalidOperationException($"Resource handle {handle} is invalid or stale; expected {expectedKind}.");
        var entries = Volatile.Read(ref _recordingEntries);
        if ((uint)handle.Id >= (uint)entries.Length)
            throw new InvalidOperationException($"Resource handle {handle} is invalid or stale; expected {expectedKind}.");
        var entry = Volatile.Read(ref entries[handle.Id]);
        if (entry is null || entry.Handle != handle)
            throw new InvalidOperationException($"Resource handle {handle} is invalid or stale; expected {expectedKind}.");
        return entry;
    }

    public RhiResourceRegistrySnapshot2D CaptureStatistics()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var buffers = 0;
            var textures = 0;
            var samplers = 0;
            var shaders = 0;
            var pipelines = 0;
            var bindGroups = 0;
            var renderTargets = 0;
            var retainedResources = 0;
            var streamingResources = 0;
            var gpuOnlyResources = 0;
            var gpuMutableResources = 0;
            long retainedCpuBytes = 0;
            long bootstrapBytes = 0;
            long logicalGpuBytes = 0;
            long pendingUploadBytes = 0;

            foreach (var entry in _resources.Values)
            {
                switch (entry.Handle.Kind)
                {
                    case RhiResourceKind2D.Buffer:
                        buffers++;
                        logicalGpuBytes += ((RhiBufferDescriptor2D)entry.Descriptor).SizeInBytes;
                        break;
                    case RhiResourceKind2D.Texture:
                        textures++;
                        logicalGpuBytes += ((RhiTextureDescriptor2D)entry.Descriptor).GetEstimatedGpuSize();
                        break;
                    case RhiResourceKind2D.Sampler: samplers++; break;
                    case RhiResourceKind2D.ShaderModule: shaders++; break;
                    case RhiResourceKind2D.RenderPipeline: pipelines++; break;
                    case RhiResourceKind2D.BindGroup: bindGroups++; break;
                    case RhiResourceKind2D.RenderTarget: renderTargets++; break;
                }

                retainedCpuBytes += entry.RetainedData.LongLength;
                bootstrapBytes += entry.Bootstrap.Length;
                switch (entry.Residency)
                {
                    case RhiResourceResidency2D.Retained: retainedResources++; break;
                    case RhiResourceResidency2D.Streaming: streamingResources++; break;
                    case RhiResourceResidency2D.GpuOnly: gpuOnlyResources++; break;
                    case RhiResourceResidency2D.GpuMutable: gpuMutableResources++; break;
                }
            }

            for (var index = 0; index < _journalCount; index++)
                pendingUploadBytes += _journal[JournalIndex(index)].PayloadBytes;

            return new RhiResourceRegistrySnapshot2D(
                _resources.Count,
                buffers,
                textures,
                samplers,
                shaders,
                pipelines,
                bindGroups,
                renderTargets,
                retainedCpuBytes,
                bootstrapBytes,
                pendingUploadBytes,
                _uploadArena.AllocatedBytes,
                logicalGpuBytes,
                retainedResources,
                streamingResources,
                gpuOnlyResources,
                gpuMutableResources,
                _serial,
                _acknowledgedSerial,
                _contextGeneration,
                _journalCount,
                _rawMutationCount,
                _coalescedMutationCount,
                _notificationCount);
        }
    }

    public void Dispose()
    {
        var notify = false;
        lock (_gate)
        {
            if (_disposed) return;
            foreach (var entry in _resources.Values) entry.ReleaseBootstrap();
            _resources.Clear();
            _dependents.Clear();
            Volatile.Write(ref _recordingEntries, new ResourceEntry?[1]);
            while (_pendingBootstrapReleases.TryDequeue(out var pending)) pending.ReleaseBootstrap();
            ClearJournalLocked();
            _disposed = true;
            notify = _notificationSuppressDepth == 0;
            _notificationPending = false;
        }

        if (notify) Changed?.Invoke(this, EventArgs.Empty);
        Changed = null;
        GpuStateInvalidated = null;
    }

    /// <summary>
    /// Diagnostic/test capture. The destination owns immutable staging references until reused.
    /// </summary>
    internal RhiRegistryDelta2D CaptureDelta(
        long afterSerial,
        bool forceFullSnapshot,
        RhiRegistryDeltaBuffer2D destination)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            ThrowIfDisposed();
            return CaptureDeltaLocked(afterSerial, forceFullSnapshot, destination);
        }
    }

    /// <summary>
    /// Production submission capture. The registry lock is held only while handles and journal state
    /// are validated/copied. GPU uploads and draw execution happen after this method returns.
    /// </summary>
    internal RhiRegistryDelta2D CaptureSubmissionDelta(
        long afterSerial,
        bool forceFullSnapshot,
        RhiRegistryDeltaBuffer2D destination,
        ReadOnlySpan<RhiResourceHandle2D> referencedResources)
    {
        ArgumentNullException.ThrowIfNull(destination);
        lock (_gate)
        {
            ThrowIfDisposed();
            for (var index = 0; index < referencedResources.Length; index++)
                ValidateAliveLocked(referencedResources[index]);
            return CaptureDeltaLocked(afterSerial, forceFullSnapshot, destination);
        }
    }

    /// <summary>
    /// Confirms that one backend has successfully consumed every registry change through serial.
    /// Staging bytes are released only after acknowledgement; failed submissions must not ACK.
    /// </summary>
    internal void AcknowledgeSubmission(long serial)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (serial < _acknowledgedSerial || serial > _serial)
                throw new ArgumentOutOfRangeException(nameof(serial));
            if (serial == _acknowledgedSerial) return;

            _acknowledgedSerial = serial;
            while (_journalCount != 0 && _journal[_journalStart].Serial <= serial)
            {
                _journal[_journalStart].ReleasePayload();
                _journal[_journalStart] = default;
                _journalStart = (_journalStart + 1) % MaximumJournalEntries;
                _journalCount--;
            }
            _oldestRetainedSerial = _journalCount == 0
                ? _serial + 1
                : _journal[_journalStart].Serial;

            while (_pendingBootstrapReleases.TryPeek(out var entry) && entry.CreatedSerial <= serial)
            {
                _pendingBootstrapReleases.Dequeue();
                entry.ReleaseBootstrap();
            }
        }
    }

    private RhiRegistryDelta2D CaptureDeltaLocked(
        long afterSerial,
        bool forceFullSnapshot,
        RhiRegistryDeltaBuffer2D destination)
    {
        destination.Reset(afterSerial, _serial, isFullSnapshot: false);
        var current = _serial;
        var historyGap = afterSerial < _oldestRetainedSerial - 1 || afterSerial > current;
        if (historyGap && !forceFullSnapshot && HasUnreconstructibleStreamingStateLocked())
        {
            throw new InvalidOperationException(
                "The RHI consumer fell behind the bounded journal while streaming/GPU-mutable resources no longer have bootstrap state. " +
                "A silent full snapshot would lose authoritative GPU state. Recreate/invalidate the GPU context so resource owners can republish explicitly.");
        }
        var full = forceFullSnapshot || historyGap;

        if (!full && afterSerial == current)
            return destination.Seal();

        if (full)
        {
            destination.Reset(afterSerial, current, isFullSnapshot: true);
            destination.EnsureCapacity(checked(_resources.Count + _journalCount));

            foreach (var entry in _resources.Values)
            {
                RhiUploadSlice2D payload = default;
                if (entry.RetainedData.Length != 0)
                    payload = _uploadArena.Copy(entry.RetainedData);
                else if (entry.Bootstrap.Length != 0)
                {
                    entry.Bootstrap.Retain();
                    payload = entry.Bootstrap;
                }

                var create = new RhiResourceCreate2D(
                    entry.Descriptor,
                    payload.Source,
                    payload.Offset,
                    payload.Length,
                    payload);
                destination.Add(
                    RhiRegistryChange2D.Create(current, entry.Handle, create),
                    retainPayload: false);
            }

            destination.SortFullSnapshotCreates();

            // Retained resources were recreated from their authoritative current mirrors. Streaming
            // and GPU-mutable resources intentionally have no such mirror, so append the unacknowledged
            // immutable uploads that their owners emitted (including context-restore repopulation).
            for (var offset = 0; offset < _journalCount; offset++)
            {
                ref readonly var change = ref _journal[JournalIndex(offset)];
                if (change.Serial <= _acknowledgedSerial ||
                    change.Kind is not (RhiRegistryChangeKind2D.UpdateBuffer or RhiRegistryChangeKind2D.UpdateTexture))
                    continue;
                if (!_resources.TryGetValue(change.Handle.Id, out var entry) || entry.Handle != change.Handle)
                    continue;
                if (entry.Residency == RhiResourceResidency2D.Retained)
                    continue;
                destination.Add(change, retainPayload: true);
            }

            return destination.Seal();
        }

        var firstOffset = FindFirstJournalOffsetAfter(afterSerial);
        for (var offset = firstOffset; offset < _journalCount; offset++)
            destination.Add(_journal[JournalIndex(offset)], retainPayload: true);
        return destination.Seal();
    }

    internal void ValidateAlive(IEnumerable<RhiResourceHandle2D> handles)
    {
        ArgumentNullException.ThrowIfNull(handles);
        lock (_gate)
        {
            ThrowIfDisposed();
            foreach (var handle in handles) ValidateAliveLocked(handle);
        }
    }

    internal void ValidateAlive(ReadOnlySpan<RhiResourceHandle2D> handles)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            for (var index = 0; index < handles.Length; index++) ValidateAliveLocked(handles[index]);
        }
    }

    private void ValidateAliveLocked(RhiResourceHandle2D handle)
    {
        if (!handle.IsValid || !_resources.TryGetValue(handle.Id, out var entry) || entry.Handle != handle)
            throw new InvalidOperationException($"Command buffer references stale or destroyed resource {handle}.");
    }

    internal RhiResourceCreate2D CaptureResource(RhiResourceHandle2D handle)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var entry = ValidateHandleLocked(handle, handle.Kind);
            var source = entry.RetainedData.Length != 0
                ? entry.RetainedData.ToArray()
                : entry.Bootstrap.Data.ToArray();
            return new RhiResourceCreate2D(entry.Descriptor, source, 0, source.Length, default);
        }
    }

    internal void EndNotificationScope(bool suppressNotifications, int ownerThreadId)
    {
        EventHandler? handler = null;
        lock (_gate)
        {
            if (_notificationDepth <= 0 ||
                _notificationOwnerThreadId != ownerThreadId ||
                ownerThreadId != Environment.CurrentManagedThreadId)
                throw new InvalidOperationException(
                    "RHI resource update scopes must be disposed on the thread that created them.");

            if (suppressNotifications)
            {
                if (_notificationSuppressDepth <= 0)
                    throw new InvalidOperationException("RHI notification suppression scope is unbalanced.");
                _notificationSuppressDepth--;
            }

            _notificationDepth--;
            if (_notificationDepth == 0)
            {
                _notificationOwnerThreadId = 0;
                if (_notificationPending)
                {
                    _notificationPending = false;
                    _notificationCount++;
                    handler = Changed;
                }
            }
        }
        handler?.Invoke(this, EventArgs.Empty);
    }

    private RhiResourceUpdateBatch2D BeginNotificationScope(bool suppressNotifications)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var threadId = Environment.CurrentManagedThreadId;
            if (_notificationDepth != 0 && _notificationOwnerThreadId != threadId)
                throw new InvalidOperationException("RHI resource update scopes are owner-thread-only.");
            if (_notificationDepth == 0) _notificationOwnerThreadId = threadId;
            _notificationDepth++;
            if (suppressNotifications) _notificationSuppressDepth++;
            return new RhiResourceUpdateBatch2D(this, suppressNotifications, threadId);
        }
    }

    private RhiResourceHandle2D Create(
        RhiResourceKind2D kind,
        object descriptor,
        RhiResourceResidency2D residency,
        byte[] retainedData,
        ReadOnlySpan<byte> initialData)
    {
        RhiResourceHandle2D handle;
        EventHandler? changed;
        lock (_gate)
        {
            ThrowIfDisposed();
            handle = CreateLocked(kind, descriptor, residency, retainedData, initialData, out changed);
        }
        changed?.Invoke(this, EventArgs.Empty);
        return handle;
    }

    private RhiResourceHandle2D CreateLocked(
        RhiResourceKind2D kind,
        object descriptor,
        RhiResourceResidency2D residency,
        byte[] retainedData,
        ReadOnlySpan<byte> initialData,
        out EventHandler? changed)
    {
        EnsureJournalAppendIsSafeLocked();

        var initialSlice = initialData.IsEmpty ? default : _uploadArena.Copy(initialData);
        var bootstrap = default(RhiUploadSlice2D);
        if (residency is RhiResourceResidency2D.Streaming or RhiResourceResidency2D.GpuMutable &&
            initialSlice.Length != 0)
        {
            initialSlice.Retain();
            bootstrap = initialSlice;
        }

        var handle = new RhiResourceHandle2D(checked(++_nextId), 1, kind);
        var serial = NextSerialLocked();
        var dependencies = CollectDependencies(descriptor);
        var entry = new ResourceEntry(
            handle,
            descriptor,
            BuildRecordingMetadata(descriptor),
            residency,
            retainedData,
            bootstrap,
            serial,
            dependencies);
        _resources.Add(handle.Id, entry);
        PublishRecordingEntryLocked(entry);
        AddDependencyEdgesLocked(entry);
        if (bootstrap.Length != 0) _pendingBootstrapReleases.Enqueue(entry);

        var create = new RhiResourceCreate2D(
            descriptor,
            initialSlice.Source,
            initialSlice.Offset,
            initialSlice.Length,
            initialSlice);
        _rawMutationCount++;
        AppendChangeLocked(RhiRegistryChange2D.Create(serial, handle, create));
        changed = PrepareChangedNotificationLocked();
        return handle;
    }

    private void PublishRecordingEntryLocked(ResourceEntry entry)
    {
        var entries = _recordingEntries;
        if (entry.Handle.Id >= entries.Length)
        {
            var nextLength = entries.Length;
            while (nextLength <= entry.Handle.Id) nextLength = checked(nextLength * 2);
            var next = new ResourceEntry?[nextLength];
            Array.Copy(entries, next, entries.Length);
            entries = next;
            Volatile.Write(ref _recordingEntries, entries);
        }
        Volatile.Write(ref entries[entry.Handle.Id], entry);
    }

    private void UnpublishRecordingEntryLocked(ResourceEntry entry)
    {
        var entries = _recordingEntries;
        if ((uint)entry.Handle.Id < (uint)entries.Length && ReferenceEquals(entries[entry.Handle.Id], entry))
            Volatile.Write(ref entries[entry.Handle.Id], null);
    }

    private static object BuildRecordingMetadata(object descriptor) => descriptor switch
    {
        RhiRenderPipelineDescriptor2D pipeline => new RhiRenderPipelineRecordingMetadata2D(pipeline),
        RhiBindGroupDescriptor2D group => new RhiBindGroupRecordingMetadata2D(group),
        _ => descriptor
    };

    private ResourceEntry ValidateHandleLocked(
        RhiResourceHandle2D handle,
        RhiResourceKind2D expectedKind)
    {
        if (!handle.IsValid ||
            handle.Kind != expectedKind ||
            !_resources.TryGetValue(handle.Id, out var entry) ||
            entry.Handle != handle)
            throw new InvalidOperationException(
                $"Resource handle {handle} is invalid or stale; expected {expectedKind}.");
        return entry;
    }

    private void AppendBufferUpdateLocked(
        ResourceEntry entry,
        int destinationOffset,
        ReadOnlySpan<byte> data)
    {
        if (entry.RetainedData.Length != 0 && _journalCount != 0)
        {
            var tailIndex = JournalIndex(_journalCount - 1);
            var tail = _journal[tailIndex];
            if (tail.Kind == RhiRegistryChangeKind2D.UpdateBuffer &&
                tail.Handle == entry.Handle &&
                TryGetMergedRange(
                    tail.BufferUpdate.Offset,
                    tail.BufferUpdate.Length,
                    destinationOffset,
                    data.Length,
                    out var start,
                    out var length))
            {
                data.CopyTo(entry.RetainedData.AsSpan(destinationOffset, data.Length));
                var serial = NextSerialLocked();
                var slice = _uploadArena.Copy(entry.RetainedData.AsSpan(start, length));
                tail.ReleasePayload();
                _journal[tailIndex] = RhiRegistryChange2D.UpdateBuffer(
                    serial,
                    entry.Handle,
                    new RhiBufferUpdate2D(start, slice.Source, slice.Offset, slice.Length, slice));
                _rawMutationCount++;
                _coalescedMutationCount++;
                return;
            }
        }

        EnsureJournalAppendIsSafeLocked();
        if (entry.RetainedData.Length != 0)
            data.CopyTo(entry.RetainedData.AsSpan(destinationOffset, data.Length));

        var updateSerial = NextSerialLocked();
        var upload = _uploadArena.Copy(data);
        _rawMutationCount++;
        AppendChangeLocked(RhiRegistryChange2D.UpdateBuffer(
            updateSerial,
            entry.Handle,
            new RhiBufferUpdate2D(
                destinationOffset,
                upload.Source,
                upload.Offset,
                upload.Length,
                upload)));
    }

    private void AppendChangeLocked(in RhiRegistryChange2D change)
    {
        EnsureJournalAppendIsSafeLocked();
        if (_journalCount < MaximumJournalEntries)
        {
            _journal[JournalIndex(_journalCount)] = change;
            _journalCount++;
            if (_journalCount == 1) _oldestRetainedSerial = change.Serial;
            return;
        }

        var evicted = _journal[_journalStart];
        evicted.ReleasePayload();
        _journal[_journalStart] = change;
        _journalStart = (_journalStart + 1) % MaximumJournalEntries;
        _oldestRetainedSerial = _journal[_journalStart].Serial;
    }

    private void EnsureJournalAppendIsSafeLocked()
    {
        if (_journalCount < MaximumJournalEntries) return;
        var evicted = _journal[_journalStart];
        if (CanReconstructDroppedChangeLocked(evicted)) return;

        throw new InvalidOperationException(
            $"RHI upload journal capacity ({MaximumJournalEntries}) was exhausted before backend acknowledgement. " +
            $"Dropping {evicted.Kind} for non-retained resource {evicted.Handle} would corrupt GPU state; " +
            "submit/acknowledge more frequently or batch producer writes.");
    }

    private bool HasUnreconstructibleStreamingStateLocked()
    {
        foreach (var entry in _resources.Values)
        {
            if (entry.Residency is RhiResourceResidency2D.Streaming or RhiResourceResidency2D.GpuMutable &&
                entry.Bootstrap.Length == 0)
                return true;
        }
        return false;
    }

    private bool CanReconstructDroppedChangeLocked(in RhiRegistryChange2D change)
    {
        if (change.Kind is RhiRegistryChangeKind2D.Create or RhiRegistryChangeKind2D.Destroy)
            return true;
        return _resources.TryGetValue(change.Handle.Id, out var entry) &&
               entry.Handle == change.Handle &&
               entry.Residency == RhiResourceResidency2D.Retained;
    }

    private void ClearJournalLocked()
    {
        for (var index = 0; index < _journalCount; index++)
        {
            var physical = JournalIndex(index);
            _journal[physical].ReleasePayload();
            _journal[physical] = default;
        }
        _journalStart = 0;
        _journalCount = 0;
        _oldestRetainedSerial = _serial + 1;
    }

    private long NextSerialLocked() => ++_serial;

    private int JournalIndex(int offset)
        => (_journalStart + offset) % MaximumJournalEntries;

    private int FindFirstJournalOffsetAfter(long serial)
    {
        var low = 0;
        var high = _journalCount;
        while (low < high)
        {
            var middle = low + ((high - low) >> 1);
            if (_journal[JournalIndex(middle)].Serial <= serial) low = middle + 1;
            else high = middle;
        }
        return low;
    }

    private EventHandler? PrepareChangedNotificationLocked()
    {
        if (_notificationDepth != 0 &&
            _notificationOwnerThreadId == Environment.CurrentManagedThreadId)
        {
            if (_notificationSuppressDepth != 0) return null;
            _notificationPending = true;
            return null;
        }

        _notificationCount++;
        return Changed;
    }

    private static bool TryGetMergedRange(
        int leftOffset,
        int leftLength,
        int rightOffset,
        int rightLength,
        out int start,
        out int length)
    {
        start = Math.Min(leftOffset, rightOffset);
        var leftEnd = checked(leftOffset + leftLength);
        var rightEnd = checked(rightOffset + rightLength);
        var end = Math.Max(leftEnd, rightEnd);
        var gap = Math.Max(leftOffset, rightOffset) - Math.Min(leftEnd, rightEnd);
        if (gap > BufferMergeGapBytes)
        {
            length = 0;
            return false;
        }
        length = checked(end - start);
        return true;
    }

    private static RhiResourceHandle2D[] CollectDependencies(object descriptor)
    {
        switch (descriptor)
        {
            case RhiRenderPipelineDescriptor2D pipeline:
                return [pipeline.VertexShader, pipeline.FragmentShader];
            case RhiBindGroupDescriptor2D group:
            {
                var result = new RhiResourceHandle2D[group.Textures.Length * 2 + group.UniformBuffers.Length];
                var index = 0;
                foreach (var item in group.Textures)
                {
                    result[index++] = item.Texture;
                    result[index++] = item.Sampler;
                }
                foreach (var item in group.UniformBuffers)
                    result[index++] = item.Buffer;
                return result;
            }
            case RhiRenderTargetDescriptor2D target:
                return target.DepthStencilTexture.IsValid
                    ? [target.ColorTexture, target.DepthStencilTexture]
                    : [target.ColorTexture];
            default:
                return Array.Empty<RhiResourceHandle2D>();
        }
    }

    private void AddDependencyEdgesLocked(ResourceEntry entry)
    {
        foreach (var dependency in entry.Dependencies)
        {
            if (!_dependents.TryGetValue(dependency.Id, out var dependents))
            {
                dependents = new HashSet<int>();
                _dependents.Add(dependency.Id, dependents);
            }
            dependents.Add(entry.Handle.Id);
        }
    }

    private void RemoveDependencyEdgesLocked(ResourceEntry entry)
    {
        foreach (var dependency in entry.Dependencies)
        {
            if (!_dependents.TryGetValue(dependency.Id, out var dependents)) continue;
            dependents.Remove(entry.Handle.Id);
            if (dependents.Count == 0) _dependents.Remove(dependency.Id);
        }
    }

    private static RhiResourceResidency2D ResolveResidency(RhiBufferDescriptor2D descriptor)
    {
        if (descriptor.Residency != RhiResourceResidency2D.Automatic)
            return descriptor.Residency;
        if ((descriptor.Usage & RhiBufferUsage2D.TransformFeedback) != 0)
            return RhiResourceResidency2D.GpuMutable;
        if ((descriptor.Usage & (RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination)) != 0)
            return RhiResourceResidency2D.Streaming;
        return RhiResourceResidency2D.Retained;
    }

    private static RhiResourceResidency2D ResolveResidency(RhiTextureDescriptor2D descriptor)
    {
        if (descriptor.Residency != RhiResourceResidency2D.Automatic)
            return descriptor.Residency;
        if ((descriptor.Usage & RhiTextureUsage2D.RenderTarget) != 0)
            return RhiResourceResidency2D.GpuOnly;
        return RhiResourceResidency2D.Retained;
    }

    internal static int CreationOrder(RhiResourceKind2D kind) => kind switch
    {
        RhiResourceKind2D.Buffer => 1,
        RhiResourceKind2D.Texture => 2,
        RhiResourceKind2D.Sampler => 3,
        RhiResourceKind2D.ShaderModule => 4,
        RhiResourceKind2D.RenderPipeline => 5,
        RhiResourceKind2D.BindGroup => 6,
        RhiResourceKind2D.RenderTarget => 7,
        _ => 99
    };

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private sealed class ResourceEntry(
        RhiResourceHandle2D handle,
        object descriptor,
        object recordingMetadata,
        RhiResourceResidency2D residency,
        byte[] retainedData,
        RhiUploadSlice2D bootstrap,
        long createdSerial,
        RhiResourceHandle2D[] dependencies)
    {
        public RhiResourceHandle2D Handle { get; } = handle;
        public object Descriptor { get; } = descriptor;
        public object RecordingMetadata { get; } = recordingMetadata;
        public RhiResourceResidency2D Residency { get; } = residency;
        public byte[] RetainedData { get; } = retainedData;
        public RhiUploadSlice2D Bootstrap { get; private set; } = bootstrap;
        public long CreatedSerial { get; } = createdSerial;
        public RhiResourceHandle2D[] Dependencies { get; } = dependencies;

        public void ReleaseBootstrap()
        {
            if (Bootstrap.Length == 0) return;
            Bootstrap.Release();
            Bootstrap = default;
        }
    }
}

internal readonly record struct RhiRecordingBindingKey2D(int Binding, RhiBindingKind2D Kind);

internal sealed class RhiRenderPipelineRecordingMetadata2D
{
    private readonly RhiVertexBufferLayout2D?[]? _layoutBySlot;

    public RhiRenderPipelineRecordingMetadata2D(RhiRenderPipelineDescriptor2D descriptor)
    {
        Descriptor = descriptor;
        Layouts = descriptor.VertexBuffers.ToArray();
        var maxSlot = Layouts.Length == 0 ? -1 : Layouts.Max(static layout => layout.Slot);
        if (maxSlot is >= 0 and <= 63)
        {
            _layoutBySlot = new RhiVertexBufferLayout2D?[maxSlot + 1];
            foreach (var layout in Layouts) _layoutBySlot[layout.Slot] = layout;
        }
        Bindings = descriptor.Bindings
            .Select(static item => new RhiRecordingBindingKey2D(item.Binding, item.Kind))
            .OrderBy(static item => item.Binding)
            .ToArray();
        var hasVertexStep = false;
        var hasInstanceStep = false;
        foreach (var layout in Layouts)
        {
            hasVertexStep |= layout.StepMode == RhiVertexStepMode2D.Vertex;
            hasInstanceStep |= layout.StepMode == RhiVertexStepMode2D.Instance;
        }
        HasVertexStep = hasVertexStep;
        HasInstanceStep = hasInstanceStep;
    }

    public RhiRenderPipelineDescriptor2D Descriptor { get; }
    public RhiVertexBufferLayout2D[] Layouts { get; }
    public RhiRecordingBindingKey2D[] Bindings { get; }
    public bool RequiresBindGroup => Bindings.Length != 0;
    public bool HasVertexStep { get; }
    public bool HasInstanceStep { get; }

    public bool TryGetLayout(int slot, out RhiVertexBufferLayout2D layout)
    {
        if (_layoutBySlot is not null && (uint)slot < (uint)_layoutBySlot.Length && _layoutBySlot[slot] is { } direct)
        {
            layout = direct;
            return true;
        }
        foreach (var candidate in Layouts)
        {
            if (candidate.Slot != slot) continue;
            layout = candidate;
            return true;
        }
        layout = null!;
        return false;
    }
}

internal sealed class RhiBindGroupRecordingMetadata2D
{
    public RhiBindGroupRecordingMetadata2D(RhiBindGroupDescriptor2D descriptor)
    {
        Descriptor = descriptor;
        Bindings = descriptor.Textures.Select(static item => new RhiRecordingBindingKey2D(item.Binding, RhiBindingKind2D.SampledTexture))
            .Concat(descriptor.UniformBuffers.Select(static item => new RhiRecordingBindingKey2D(item.Binding, RhiBindingKind2D.UniformBuffer)))
            .OrderBy(static item => item.Binding)
            .ToArray();
    }

    public RhiBindGroupDescriptor2D Descriptor { get; }
    public RhiRecordingBindingKey2D[] Bindings { get; }
}

public sealed class RhiGpuStateInvalidatedEventArgs2D(
    int previousGeneration,
    int contextGeneration) : EventArgs
{
    public int PreviousGeneration { get; } = previousGeneration;
    public int ContextGeneration { get; } = contextGeneration;
}

/// <summary>Stack-only notification batching scope for resource updates.</summary>
public ref struct RhiResourceUpdateBatch2D
{
    private RhiResourceRegistry2D? _registry;
    private readonly bool _suppressNotifications;
    private readonly int _ownerThreadId;

    internal RhiResourceUpdateBatch2D(
        RhiResourceRegistry2D registry,
        bool suppressNotifications,
        int ownerThreadId)
    {
        _registry = registry;
        _suppressNotifications = suppressNotifications;
        _ownerThreadId = ownerThreadId;
    }

    public void Dispose()
    {
        var registry = _registry;
        if (registry is null) return;
        _registry = null;
        registry.EndNotificationScope(_suppressNotifications, _ownerThreadId);
    }
}

internal sealed class RhiUploadArena2D
{
    private const int DefaultPageSize = 64 * 1024;
    private readonly List<RhiUploadBlock2D> _blocks = new();
    private RhiUploadBlock2D? _current;
    private long _allocatedBytes;

    public long AllocatedBytes => _allocatedBytes;

    public RhiUploadSlice2D Copy(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return default;
        var block = Acquire(data.Length);
        var offset = block.Cursor;
        data.CopyTo(block.Buffer.AsSpan(offset, data.Length));
        block.Cursor += data.Length;
        block.References++;
        return new RhiUploadSlice2D(block, offset, data.Length);
    }

    public RhiUploadSlice2D CopyRows(
        ReadOnlySpan<byte> data,
        int sourceRowPitch,
        int rowBytes,
        int rowCount)
    {
        var total = checked(rowBytes * rowCount);
        var block = Acquire(total);
        var offset = block.Cursor;
        for (var row = 0; row < rowCount; row++)
            data.Slice(row * sourceRowPitch, rowBytes)
                .CopyTo(block.Buffer.AsSpan(offset + row * rowBytes, rowBytes));
        block.Cursor += total;
        block.References++;
        return new RhiUploadSlice2D(block, offset, total);
    }

    private RhiUploadBlock2D Acquire(int required)
    {
        var current = _current;
        if (current is not null && required <= current.Buffer.Length - current.Cursor)
            return current;

        foreach (var block in _blocks)
        {
            if (block.References != 0 || block.Buffer.Length < required) continue;
            block.Cursor = 0;
            _current = block;
            return block;
        }

        var size = DefaultPageSize;
        while (size < required) size = checked(size * 2);
        var created = new RhiUploadBlock2D(new byte[size]);
        _blocks.Add(created);
        _allocatedBytes += size;
        _current = created;
        return created;
    }
}

internal sealed class RhiUploadBlock2D(byte[] buffer)
{
    public byte[] Buffer { get; } = buffer;
    public int Cursor;
    public int References;
}

internal readonly struct RhiUploadSlice2D(
    RhiUploadBlock2D? block,
    int offset,
    int length)
{
    private readonly RhiUploadBlock2D? _block = block;
    public byte[] Source => _block?.Buffer ?? Array.Empty<byte>();
    public int Offset { get; } = offset;
    public int Length { get; } = length;
    public ReadOnlySpan<byte> Data => Source.AsSpan(Offset, Length);

    public void Retain()
    {
        if (_block is not null) _block.References++;
    }

    public void Release()
    {
        var target = _block;
        if (target is null) return;
        if (target.References <= 0)
            throw new InvalidOperationException("RHI staging slice reference count underflow.");
        target.References--;
        if (target.References == 0) target.Cursor = 0;
    }
}

internal enum RhiRegistryChangeKind2D : byte
{
    Create = 1,
    UpdateBuffer = 2,
    UpdateTexture = 3,
    Destroy = 4
}

internal readonly record struct RhiResourceCreate2D(
    object Descriptor,
    byte[] Source,
    int SourceOffset,
    int Length,
    RhiUploadSlice2D Owner)
{
    public ReadOnlySpan<byte> Data => Source.AsSpan(SourceOffset, Length);
}

internal readonly record struct RhiBufferUpdate2D(
    int Offset,
    byte[] Source,
    int SourceOffset,
    int Length,
    RhiUploadSlice2D Owner)
{
    public ReadOnlySpan<byte> Data => Source.AsSpan(SourceOffset, Length);
}

internal readonly record struct RhiTextureUpdate2D(
    int Layer,
    int MipLevel,
    int X,
    int Y,
    int Width,
    int Height,
    int TightRowPitch,
    byte[] Source,
    int SourceOffset,
    int SourceRowPitch,
    RhiUploadSlice2D Owner)
{
    public int DataLength => checked(TightRowPitch * Height);
}

internal readonly struct RhiRegistryChange2D
{
    private RhiRegistryChange2D(
        long serial,
        RhiRegistryChangeKind2D kind,
        RhiResourceHandle2D handle,
        RhiResourceCreate2D createPayload,
        RhiBufferUpdate2D bufferUpdate,
        RhiTextureUpdate2D textureUpdate)
    {
        Serial = serial;
        Kind = kind;
        Handle = handle;
        CreatePayload = createPayload;
        BufferUpdate = bufferUpdate;
        TextureUpdate = textureUpdate;
    }

    public long Serial { get; }
    public RhiRegistryChangeKind2D Kind { get; }
    public RhiResourceHandle2D Handle { get; }
    public RhiResourceCreate2D CreatePayload { get; }
    public RhiBufferUpdate2D BufferUpdate { get; }
    public RhiTextureUpdate2D TextureUpdate { get; }

    public int PayloadBytes => Kind switch
    {
        RhiRegistryChangeKind2D.Create => CreatePayload.Length,
        RhiRegistryChangeKind2D.UpdateBuffer => BufferUpdate.Length,
        RhiRegistryChangeKind2D.UpdateTexture => TextureUpdate.DataLength,
        _ => 0
    };

    public static RhiRegistryChange2D Create(
        long serial,
        RhiResourceHandle2D handle,
        in RhiResourceCreate2D payload)
        => new(serial, RhiRegistryChangeKind2D.Create, handle, payload, default, default);

    public static RhiRegistryChange2D UpdateBuffer(
        long serial,
        RhiResourceHandle2D handle,
        in RhiBufferUpdate2D update)
        => new(serial, RhiRegistryChangeKind2D.UpdateBuffer, handle, default, update, default);

    public static RhiRegistryChange2D UpdateTexture(
        long serial,
        RhiResourceHandle2D handle,
        in RhiTextureUpdate2D update)
        => new(serial, RhiRegistryChangeKind2D.UpdateTexture, handle, default, default, update);

    public static RhiRegistryChange2D Destroy(long serial, RhiResourceHandle2D handle)
        => new(serial, RhiRegistryChangeKind2D.Destroy, handle, default, default, default);

    public void RetainPayload()
    {
        switch (Kind)
        {
            case RhiRegistryChangeKind2D.Create: CreatePayload.Owner.Retain(); break;
            case RhiRegistryChangeKind2D.UpdateBuffer: BufferUpdate.Owner.Retain(); break;
            case RhiRegistryChangeKind2D.UpdateTexture: TextureUpdate.Owner.Retain(); break;
        }
    }

    public void ReleasePayload()
    {
        switch (Kind)
        {
            case RhiRegistryChangeKind2D.Create: CreatePayload.Owner.Release(); break;
            case RhiRegistryChangeKind2D.UpdateBuffer: BufferUpdate.Owner.Release(); break;
            case RhiRegistryChangeKind2D.UpdateTexture: TextureUpdate.Owner.Release(); break;
        }
    }
}

/// <summary>
/// Reusable backend-owned immutable submission scratch. Incremental changes are copied as small typed
/// records while payload bytes stay in ref-counted staging pages.
/// </summary>
internal sealed class RhiRegistryDeltaBuffer2D
{
    private RhiRegistryChange2D[] _changes;
    private int _count;
    private long _baseSerial;
    private long _endSerial;
    private bool _isFullSnapshot;

    public RhiRegistryDeltaBuffer2D(int initialCapacity = 64)
    {
        if (initialCapacity < 1) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
        _changes = new RhiRegistryChange2D[initialCapacity];
    }

    internal RhiRegistryChange2D[] RawChanges => _changes;
    internal int Count => _count;

    internal void Reset(long baseSerial, long endSerial, bool isFullSnapshot)
    {
        for (var index = 0; index < _count; index++)
        {
            _changes[index].ReleasePayload();
            _changes[index] = default;
        }
        _count = 0;
        _baseSerial = baseSerial;
        _endSerial = endSerial;
        _isFullSnapshot = isFullSnapshot;
    }

    internal void Release()
        => Reset(0, 0, isFullSnapshot: false);

    internal void EnsureCapacity(int required)
    {
        if (required <= _changes.Length) return;
        var capacity = _changes.Length;
        while (capacity < required) capacity = checked(capacity * 2);
        Array.Resize(ref _changes, capacity);
    }

    internal void Add(in RhiRegistryChange2D change, bool retainPayload)
    {
        EnsureCapacity(_count + 1);
        if (retainPayload) change.RetainPayload();
        _changes[_count++] = change;
    }

    internal void SortFullSnapshotCreates()
    {
        if (_count <= 1) return;
        Array.Sort(_changes, 0, _count, RhiRegistryCreateOrderComparer2D.Instance);
    }

    internal RhiRegistryDelta2D Seal()
        => new(_baseSerial, _endSerial, _isFullSnapshot, _changes, 0, _count);

    private sealed class RhiRegistryCreateOrderComparer2D : IComparer<RhiRegistryChange2D>
    {
        public static RhiRegistryCreateOrderComparer2D Instance { get; } = new();

        public int Compare(RhiRegistryChange2D x, RhiRegistryChange2D y)
        {
            var order = RhiResourceRegistry2D.CreationOrder(x.Handle.Kind)
                .CompareTo(RhiResourceRegistry2D.CreationOrder(y.Handle.Kind));
            return order != 0 ? order : x.Handle.Id.CompareTo(y.Handle.Id);
        }
    }
}

internal readonly struct RhiRegistryDelta2D
{
    private readonly RhiRegistryChange2D[]? _changes;
    private readonly int _changeStart;

    internal RhiRegistryDelta2D(
        long baseSerial,
        long endSerial,
        bool isFullSnapshot,
        RhiRegistryChange2D[] changes,
        int changeStart,
        int changeCount)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changeCount < 0 || changeCount > changes.Length)
            throw new ArgumentOutOfRangeException(nameof(changeCount));
        if (changes.Length == 0)
        {
            if (changeStart != 0 || changeCount != 0)
                throw new ArgumentOutOfRangeException(nameof(changeStart));
        }
        else if ((uint)changeStart >= (uint)changes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(changeStart));
        }

        BaseSerial = baseSerial;
        EndSerial = endSerial;
        IsFullSnapshot = isFullSnapshot;
        _changes = changes;
        _changeStart = changeStart;
        ChangeCount = changeCount;
    }

    public long BaseSerial { get; }
    public long EndSerial { get; }
    public bool IsFullSnapshot { get; }
    public int ChangeCount { get; }
    public RhiRegistryChangeSequence2D Changes
        => new(_changes ?? Array.Empty<RhiRegistryChange2D>(), _changeStart, ChangeCount);
}

internal readonly struct RhiRegistryChangeSequence2D
{
    private readonly RhiRegistryChange2D[] _changes;
    private readonly int _start;
    private readonly int _count;

    internal RhiRegistryChangeSequence2D(
        RhiRegistryChange2D[] changes,
        int start,
        int count)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (count < 0 || count > changes.Length)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (changes.Length == 0)
        {
            if (start != 0 || count != 0)
                throw new ArgumentOutOfRangeException(nameof(start));
        }
        else if ((uint)start >= (uint)changes.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(start));
        }
        _changes = changes;
        _start = start;
        _count = count;
    }

    public int Count => _count;

    public ref readonly RhiRegistryChange2D this[int index]
    {
        get
        {
            if ((uint)index >= (uint)_count)
                throw new ArgumentOutOfRangeException(nameof(index));
            return ref _changes[PhysicalIndex(index)];
        }
    }

    public Enumerator GetEnumerator() => new(_changes, _start, _count);

    public RhiRegistryChange2D[] ToArray()
    {
        if (_count == 0) return Array.Empty<RhiRegistryChange2D>();
        var copy = new RhiRegistryChange2D[_count];
        for (var index = 0; index < _count; index++)
            copy[index] = _changes[PhysicalIndex(index)];
        return copy;
    }

    private int PhysicalIndex(int logicalIndex)
    {
        var index = _start + logicalIndex;
        return index < _changes.Length ? index : index - _changes.Length;
    }

    internal struct Enumerator
    {
        private readonly RhiRegistryChange2D[] _changes;
        private readonly int _start;
        private readonly int _count;
        private int _index;

        internal Enumerator(RhiRegistryChange2D[] changes, int start, int count)
        {
            _changes = changes;
            _start = start;
            _count = count;
            _index = -1;
        }

        public ref readonly RhiRegistryChange2D Current
        {
            get
            {
                if ((uint)_index >= (uint)_count)
                    throw new InvalidOperationException(
                        "RHI change enumerator is not positioned on an item.");
                var physical = _start + _index;
                if (physical >= _changes.Length) physical -= _changes.Length;
                return ref _changes[physical];
            }
        }

        public bool MoveNext()
        {
            var next = _index + 1;
            if (next >= _count) return false;
            _index = next;
            return true;
        }
    }
}

public readonly record struct RhiResourceRegistrySnapshot2D(
    int TotalResources,
    int Buffers,
    int Textures,
    int Samplers,
    int ShaderModules,
    int RenderPipelines,
    int BindGroups,
    int RenderTargets,
    long RetainedCpuBytes,
    long BootstrapCpuBytes,
    long PendingUploadBytes,
    long StagingAllocatedBytes,
    long LogicalGpuBytes,
    int RetainedResources,
    int StreamingResources,
    int GpuOnlyResources,
    int GpuMutableResources,
    long Serial,
    long AcknowledgedSerial,
    int ContextGeneration,
    int JournalEntries,
    long RawMutationCount,
    long CoalescedMutationCount,
    long ChangeNotificationCount);
