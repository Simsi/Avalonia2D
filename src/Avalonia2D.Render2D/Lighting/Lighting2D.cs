using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Render2D.Lighting;

public readonly record struct LightHandle2D(uint StoreId, int Index, uint Generation)
{
    public bool IsValid => StoreId != 0 && Index >= 0 && Generation != 0;
}

public sealed record PointLight2D
{
    public Vector2 Position { get; init; }
    public float Radius { get; init; } = 256f;
    public float Height { get; init; } = 48f;
    public ColorRgba2D Color { get; init; } = ColorRgba2D.White;
    public float Intensity { get; init; } = 1f;
    public bool Enabled { get; init; } = true;

    public void Validate()
    {
        if (!Finite(Position) || !float.IsFinite(Radius) || Radius <= 0f || Radius > 10_000_000f) throw new ArgumentOutOfRangeException(nameof(Radius));
        if (!float.IsFinite(Height) || Height < 0f || Height > 10_000_000f) throw new ArgumentOutOfRangeException(nameof(Height));
        if (!float.IsFinite(Intensity) || Intensity < 0f || Intensity > 1024f) throw new ArgumentOutOfRangeException(nameof(Intensity));
        if (!float.IsFinite(Color.R) || !float.IsFinite(Color.G) || !float.IsFinite(Color.B) || !float.IsFinite(Color.A)) throw new ArgumentOutOfRangeException(nameof(Color));
    }

    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

public enum LightChangeKind2D : byte
{
    Upsert = 1,
    Removed = 2,
    Ambient = 3
}

public readonly record struct LightChange2D(long Sequence, int Index, LightChangeKind2D Kind);
public readonly record struct LightChangeReadResult2D(int Count, long LatestSequence, bool HistoryGap);
public readonly record struct LightStoreMetadata2D(
    int PublishedLights,
    int SlotHighWater,
    ColorRgba2D AmbientColor,
    float AmbientIntensity,
    long PublicationVersion,
    long ChangeSequence);

internal readonly record struct PublishedLightSlot2D(bool Active, PointLight2D? Light);

/// <summary>
/// Owner-side light store with retained publication slots and a bounded O(K) mutation journal.
/// Publishing K changed lights patches K slots; it never rebuilds or sorts the entire live-light set.
/// CapturePublication remains as an explicit compatibility/debug snapshot and materializes only on demand.
/// </summary>
public sealed class LightStore2D
{
    public const int MaximumLights = 65_536;
    private const int ChangeHistoryCapacity = 16_384;
    private static int s_id;
    private readonly object _gate = new();
    private Entry[] _entries = new Entry[64];
    private PublishedLightSlot2D[] _publishedSlots = new PublishedLightSlot2D[64];
    private bool[] _dirtyMarks = new bool[64];
    private int[] _dirty = new int[64];
    private int _dirtyCount;
    private int[] _free = new int[64];
    private int _freeCount;
    private int _next;
    private int _active;
    private int _publishedLights;
    private int _publishedHighWater;
    private ColorRgba2D _ambientColor = new(.08f, .08f, .1f, 1f);
    private float _ambientIntensity = .35f;
    private ColorRgba2D _publishedAmbientColor = new(.08f, .08f, .1f, 1f);
    private float _publishedAmbientIntensity = .35f;
    private bool _ambientDirty;
    private long _mutationVersion;
    private long _publicationVersion;
    private readonly LightChange2D[] _changes = new LightChange2D[ChangeHistoryCapacity];
    private long _changeSequence;
    private LightingPublication2D _compatPublication = new(Array.Empty<PointLight2D>(), new(.08f, .08f, .1f, 1f), .35f, 0);
    private long _compatPublicationVersion;

    public LightStore2D()
    {
        StoreId = unchecked((uint)Interlocked.Increment(ref s_id));
        if (StoreId == 0) StoreId = unchecked((uint)Interlocked.Increment(ref s_id));
    }

    public event EventHandler? Published;
    public uint StoreId { get; }
    public long PublicationVersion => Volatile.Read(ref _publicationVersion);
    public long ChangeSequence => Volatile.Read(ref _changeSequence);
    public int Count { get { lock (_gate) return _active; } }

    public ColorRgba2D AmbientColor
    {
        get { lock (_gate) return _ambientColor; }
        set
        {
            ValidateColor(value);
            lock (_gate)
            {
                value = value.Clamped();
                if (_ambientColor == value) return;
                _ambientColor = value;
                _ambientDirty = true;
                _mutationVersion++;
            }
        }
    }

    public float AmbientIntensity
    {
        get { lock (_gate) return _ambientIntensity; }
        set
        {
            if (!float.IsFinite(value) || value < 0f || value > 128f) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate)
            {
                if (_ambientIntensity == value) return;
                _ambientIntensity = value;
                _ambientDirty = true;
                _mutationVersion++;
            }
        }
    }

    public LightHandle2D Create(PointLight2D light)
    {
        ArgumentNullException.ThrowIfNull(light);
        light.Validate();
        lock (_gate)
        {
            if (_active == MaximumLights) throw new InvalidOperationException($"A LightStore2D supports at most {MaximumLights:N0} active lights.");
            var index = _freeCount != 0 ? _free[--_freeCount] : _next++;
            if (index >= _next) _next = index + 1;
            EnsureSlotCapacity(index + 1);
            var generation = NextGeneration(_entries[index].Generation);
            _entries[index] = new Entry(true, generation, light);
            _active++;
            _mutationVersion++;
            MarkDirty(index);
            return new LightHandle2D(StoreId, index, generation);
        }
    }

    public void Update(LightHandle2D handle, PointLight2D light)
    {
        ArgumentNullException.ThrowIfNull(light);
        light.Validate();
        lock (_gate)
        {
            ref var entry = ref Require(handle);
            if (entry.Light == light) return;
            entry.Light = light;
            _mutationVersion++;
            MarkDirty(handle.Index);
        }
    }

    public bool Destroy(LightHandle2D handle)
    {
        lock (_gate)
        {
            if (!Try(handle, out var index)) return false;
            var generation = _entries[index].Generation;
            _entries[index] = new Entry(false, generation, null);
            EnsureFreeCapacity(_freeCount + 1);
            _free[_freeCount++] = index;
            _active--;
            _mutationVersion++;
            MarkDirty(index);
            return true;
        }
    }

    public bool PublishChanges()
    {
        var changed = false;
        lock (_gate)
        {
            if (_publicationVersion == _mutationVersion) return false;

            for (var d = 0; d < _dirtyCount; d++)
            {
                var index = _dirty[d];
                _dirtyMarks[index] = false;
                var previous = _publishedSlots[index];
                if (previous.Active && previous.Light is { Enabled: true }) _publishedLights--;

                ref var owner = ref _entries[index];
                if (owner.Active)
                {
                    var next = new PublishedLightSlot2D(true, owner.Light);
                    _publishedSlots[index] = next;
                    if (owner.Light is { Enabled: true }) _publishedLights++;
                    if (index + 1 > _publishedHighWater) _publishedHighWater = index + 1;
                    AppendChange(index, LightChangeKind2D.Upsert);
                }
                else
                {
                    _publishedSlots[index] = default;
                    AppendChange(index, LightChangeKind2D.Removed);
                }
            }
            _dirtyCount = 0;

            while (_publishedHighWater > 0 && !_publishedSlots[_publishedHighWater - 1].Active) _publishedHighWater--;

            if (_ambientDirty)
            {
                _publishedAmbientColor = _ambientColor;
                _publishedAmbientIntensity = _ambientIntensity;
                _ambientDirty = false;
                AppendChange(-1, LightChangeKind2D.Ambient);
            }

            _publicationVersion = _mutationVersion;
            _compatPublicationVersion = -1;
            changed = true;
        }

        if (changed) Published?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public LightStoreMetadata2D CaptureMetadata()
    {
        lock (_gate)
            return new LightStoreMetadata2D(_publishedLights, _publishedHighWater, _publishedAmbientColor, _publishedAmbientIntensity, _publicationVersion, _changeSequence);
    }

    public LightChangeReadResult2D ReadChanges(long afterSequence, Span<LightChange2D> destination)
    {
        if (afterSequence < 0) throw new ArgumentOutOfRangeException(nameof(afterSequence));
        lock (_gate)
        {
            var latest = _changeSequence;
            if (afterSequence >= latest) return new LightChangeReadResult2D(0, latest, false);
            var earliest = Math.Max(1L, latest - ChangeHistoryCapacity + 1L);
            if (afterSequence + 1 < earliest) return new LightChangeReadResult2D(0, latest, true);
            if (destination.Length == 0) return new LightChangeReadResult2D(0, latest, false);

            var sequence = afterSequence + 1;
            var count = (int)Math.Min(destination.Length, latest - afterSequence);
            for (var i = 0; i < count; i++, sequence++)
                destination[i] = _changes[(int)((sequence - 1) % ChangeHistoryCapacity)];
            return new LightChangeReadResult2D(count, latest, false);
        }
    }

    internal bool TryGetPublishedSlot(int index, out PublishedLightSlot2D slot)
    {
        lock (_gate)
        {
            if ((uint)index >= (uint)_publishedHighWater) { slot = default; return false; }
            slot = _publishedSlots[index];
            return true;
        }
    }

    internal int CopyPublishedSlots(int startIndex, Span<PublishedLightSlot2D> destination)
    {
        if (startIndex < 0) throw new ArgumentOutOfRangeException(nameof(startIndex));
        lock (_gate)
        {
            if (startIndex >= _publishedHighWater || destination.Length == 0) return 0;
            var count = Math.Min(destination.Length, _publishedHighWater - startIndex);
            _publishedSlots.AsSpan(startIndex, count).CopyTo(destination);
            return count;
        }
    }

    /// <summary>
    /// Explicit O(N) compatibility/debug snapshot. Hot render paths use CaptureMetadata + ReadChanges instead.
    /// </summary>
    public LightingPublication2D CapturePublication()
    {
        lock (_gate)
        {
            if (_compatPublicationVersion == _publicationVersion) return _compatPublication;
            var lights = new PointLight2D[_publishedLights];
            var cursor = 0;
            for (var i = 0; i < _publishedHighWater; i++)
            {
                var slot = _publishedSlots[i];
                if (slot.Active && slot.Light is { Enabled: true } light) lights[cursor++] = light;
            }
            _compatPublication = new LightingPublication2D(lights, _publishedAmbientColor, _publishedAmbientIntensity, _publicationVersion);
            _compatPublicationVersion = _publicationVersion;
            return _compatPublication;
        }
    }

    public ReadOnlySpan<PointLight2D> Snapshot() => CapturePublication().Lights.Span;

    private void AppendChange(int index, LightChangeKind2D kind)
    {
        var sequence = ++_changeSequence;
        _changes[(int)((sequence - 1) % ChangeHistoryCapacity)] = new LightChange2D(sequence, index, kind);
    }

    private void MarkDirty(int index)
    {
        EnsureSlotCapacity(index + 1);
        if (_dirtyMarks[index]) return;
        if (_dirtyCount == _dirty.Length) Array.Resize(ref _dirty, Math.Min(MaximumLights, checked(_dirty.Length * 2)));
        _dirtyMarks[index] = true;
        _dirty[_dirtyCount++] = index;
    }

    private ref Entry Require(LightHandle2D handle)
    {
        if (!Try(handle, out var index)) throw new InvalidOperationException("Stale light handle.");
        return ref _entries[index];
    }

    private bool Try(LightHandle2D handle, out int index)
    {
        index = handle.Index;
        return handle.IsValid && handle.StoreId == StoreId && (uint)index < (uint)_next && _entries[index].Active && _entries[index].Generation == handle.Generation;
    }

    private void EnsureSlotCapacity(int required)
    {
        if (required <= _entries.Length) return;
        var capacity = Math.Min(MaximumLights, Math.Max(required, checked(_entries.Length * 2)));
        Array.Resize(ref _entries, capacity);
        Array.Resize(ref _publishedSlots, capacity);
        Array.Resize(ref _dirtyMarks, capacity);
    }

    private void EnsureFreeCapacity(int required)
    {
        if (required <= _free.Length) return;
        Array.Resize(ref _free, Math.Max(required, checked(_free.Length * 2)));
    }

    private static uint NextGeneration(uint value) { value++; return value == 0 ? 1u : value; }
    private static void ValidateColor(ColorRgba2D c) { if (!float.IsFinite(c.R) || !float.IsFinite(c.G) || !float.IsFinite(c.B) || !float.IsFinite(c.A)) throw new ArgumentOutOfRangeException(nameof(c)); }

    private struct Entry
    {
        public Entry(bool active, uint generation, PointLight2D? light) { Active = active; Generation = generation; Light = light; }
        public bool Active;
        public uint Generation;
        public PointLight2D? Light;
    }
}

public sealed class LightingPublication2D
{
    private readonly PointLight2D[] _lights;
    public LightingPublication2D(PointLight2D[] lights, ColorRgba2D ambientColor, float ambientIntensity, long version)
    { _lights = lights ?? throw new ArgumentNullException(nameof(lights)); AmbientColor = ambientColor; AmbientIntensity = ambientIntensity; Version = version; }
    public ReadOnlyMemory<PointLight2D> Lights => _lights;
    public ColorRgba2D AmbientColor { get; }
    public float AmbientIntensity { get; }
    public long Version { get; }
}

/// <summary>All GPU inputs required by Lighting 3.0. ShadowMask is mandatory; there is no implicit white-mask fallback.</summary>
public readonly record struct LightingSurfaceInputs2D(
    RhiResourceHandle2D Albedo,
    RhiResourceHandle2D Normal,
    RhiResourceHandle2D Occlusion,
    RhiResourceHandle2D Emissive,
    RhiResourceHandle2D ShadowMask);

public readonly record struct LightingStatistics2D(int PublishedLights, int SubmittedLightSlots, int DrawCalls, long UploadedBytes)
{
    public int PatchedLights { get; init; }
    public long PublicationVersion { get; init; }
    public bool GpuVisibilityCulling { get; init; }
    public bool ShadowMaskSampling { get; init; }
    /// <summary>Published slot high-water entries removed from GPU submission by dense retained remapping.</summary>
    public int CompactedSlots { get; init; }
}

/// <summary>
/// Retained GPU light-volume compositor. Light mutations patch a dense retained instance set in all frames-in-flight.
/// Store holes, disabled lights and zero-intensity lights are compacted incrementally; camera/offscreen rejection remains on the GPU path.
/// Ambient/emissive is one fullscreen draw and the dense active-light set is one instanced additive draw.
/// </summary>
public sealed class LightingCompositor2D : IDisposable
{
    private const int Frames = 3;
    private const int ChangeScratchCapacity = 1024;
    private readonly RhiResourceRegistry2D _r;
    private readonly LightStore2D _lights;
    private readonly RhiResourceHandle2D _sampler, _quad, _ambientVs, _ambientFs, _lightVs, _lightFs;
    private readonly RhiResourceHandle2D[] _uniforms = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[] _instanceBuffers = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[] _ambientPipelines = new RhiResourceHandle2D[3];
    private readonly RhiResourceHandle2D[] _lightPipelines = new RhiResourceHandle2D[3];
    private readonly Dictionary<BindKey, RhiResourceHandle2D> _groups = new();
    private readonly LightChange2D[] _changeScratch = new LightChange2D[ChangeScratchCapacity];
    private LightInstance[] _instances = new LightInstance[64];
    private PublishedLightSlot2D[] _slotScratch = new PublishedLightSlot2D[64];
    private int[] _storeToDense = new int[64];
    private int[] _denseToStore = new int[64];
    private int _instanceCapacity = 64;
    private int _denseCount;
    private long _lightSequence;
    private long _syncedPublicationVersion = -1;
    private RenderGraph2D? _graph;
    private LightingStatistics2D _statistics;
    private bool _disposed;

    public LightingCompositor2D(RhiResourceRegistry2D resources, LightStore2D lights)
    {
        _r = resources ?? throw new ArgumentNullException(nameof(resources));
        _lights = lights ?? throw new ArgumentNullException(nameof(lights));
        Array.Fill(_storeToDense, -1);
        var quad = new Q[] { new(-1,-1), new(1,-1), new(-1,1), new(1,1) };
        _quad = _r.CreateBuffer(new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<Q>(), RhiBufferUsage2D.Vertex, "lighting-volume-quad"), MemoryMarshal.AsBytes(quad.AsSpan()));
        for (var i = 0; i < Frames; i++)
        {
            _instanceBuffers[i] = CreateInstanceBuffer(_instanceCapacity, i);
            _uniforms[i] = _r.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<FrameUniform>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"lighting-frame-{i}", RhiResourceResidency2D.Streaming));
        }
        _sampler = _r.CreateSampler(RhiSamplerDescriptor2D.LinearClamp with { Label = "lighting-linear" });
        _ambientVs = _r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, AmbientVS, "lighting-ambient-vs"));
        _ambientFs = _r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, AmbientFS, "lighting-ambient-fs"));
        _lightVs = _r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, LightVS, "lighting-volume-vs"));
        _lightFs = _r.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, LightFS, "lighting-volume-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _ambientPipelines[(int)format] = CreateAmbientPipeline(format);
            _lightPipelines[(int)format] = CreateLightPipeline(format);
        }
        _r.GpuStateInvalidated += OnGpuStateInvalidated;
    }

    public LightingStatistics2D Statistics => _statistics;

    public void AttachToGraph(RenderGraph2D graph)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ReferenceEquals(_graph, graph)) return;
        if (_graph is not null) _graph.ResourcesReleasing -= OnGraphResourcesReleasing;
        ClearGroups();
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _graph.ResourcesReleasing += OnGraphResourcesReleasing;
    }

    public void Record(
        RhiRenderPassEncoder2D pass,
        in RhiFrameContext2D frame,
        in CameraView2D camera,
        int targetWidth,
        int targetHeight,
        in LightingSurfaceInputs2D inputs,
        RhiTextureFormat2D outputFormat)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateTexture(inputs.Albedo);
        ValidateTexture(inputs.Normal);
        ValidateTexture(inputs.Occlusion);
        ValidateTexture(inputs.Emissive);
        ValidateTexture(inputs.ShadowMask);
        if (outputFormat is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb)) throw new NotSupportedException("Lighting output must be RGBA8.");
        if (targetWidth <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (targetHeight <= 0) throw new ArgumentOutOfRangeException(nameof(targetHeight));

        var metadata = _lights.CaptureMetadata();
        var sync = SynchronizeLights(metadata);
        var ambient = metadata.AmbientColor.Clamped();
        var clip = camera.WorldToPixels * Matrix3x2.CreateScale(2f / targetWidth, -2f / targetHeight) * Matrix3x2.CreateTranslation(-1f, 1f);
        var uniform = new FrameUniform(
            new Vector4(clip.M11, clip.M21, clip.M31, 0f),
            new Vector4(clip.M12, clip.M22, clip.M32, 0f),
            new Vector4(targetWidth, targetHeight, 1f / targetWidth, 1f / targetHeight),
            new Vector4(ambient.R * metadata.AmbientIntensity, ambient.G * metadata.AmbientIntensity, ambient.B * metadata.AmbientIntensity, 1f));
        var slot = (int)(frame.FrameNumber % Frames);
        _r.WriteBuffer(_uniforms[slot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));

        pass.SetPipeline(_ambientPipelines[(int)outputFormat]);
        pass.SetVertexBuffer(0, _quad, 0, Marshal.SizeOf<Q>() * 4);
        pass.SetBindGroup(Group(inputs, slot, ambient: true));
        pass.Draw(4, 1);
        var draws = 1;

        if (_denseCount != 0)
        {
            pass.SetPipeline(_lightPipelines[(int)outputFormat]);
            pass.SetVertexBuffer(0, _quad, 0, Marshal.SizeOf<Q>() * 4);
            pass.SetVertexBuffer(1, _instanceBuffers[slot], 0, _denseCount * Marshal.SizeOf<LightInstance>());
            pass.SetBindGroup(Group(inputs, slot, ambient: false));
            pass.Draw(4, _denseCount);
            draws++;
        }

        _statistics = new LightingStatistics2D(metadata.PublishedLights, _denseCount, draws, sync.UploadedBytes + Marshal.SizeOf<FrameUniform>())
        {
            PatchedLights = sync.PatchedLights,
            PublicationVersion = metadata.PublicationVersion,
            GpuVisibilityCulling = true,
            ShadowMaskSampling = true,
            CompactedSlots = Math.Max(0, metadata.SlotHighWater - _denseCount)
        };
    }

    private SyncResult SynchronizeLights(in LightStoreMetadata2D metadata)
    {
        EnsureMappingCapacity(Math.Max(1, metadata.SlotHighWater));
        var resized = EnsureInstanceCapacity(Math.Max(1, metadata.PublishedLights));
        if (resized || _syncedPublicationVersion < 0)
            return FullSynchronize(metadata);
        if (_syncedPublicationVersion == metadata.PublicationVersion)
            return default;

        long bytes = 0;
        var patched = 0;
        while (_lightSequence < metadata.ChangeSequence)
        {
            var read = _lights.ReadChanges(_lightSequence, _changeScratch);
            if (read.HistoryGap) return FullSynchronize(metadata);
            if (read.Count == 0) break;
            for (var i = 0; i < read.Count; i++)
            {
                var change = _changeScratch[i];
                _lightSequence = change.Sequence;
                if (change.Kind == LightChangeKind2D.Ambient || change.Index < 0) continue;
                if (change.Index >= _storeToDense.Length) return FullSynchronize(metadata);
                _lights.TryGetPublishedSlot(change.Index, out var published);
                var dense = _storeToDense[change.Index];
                if (IsRenderable(published))
                {
                    var instance = ToInstance(published);
                    if (dense < 0)
                    {
                        if (_denseCount >= _instanceCapacity) return FullSynchronize(metadata);
                        dense = _denseCount++;
                        _storeToDense[change.Index] = dense;
                        _denseToStore[dense] = change.Index;
                    }
                    _instances[dense] = instance;
                    bytes += UploadDenseSlot(dense);
                    patched++;
                }
                else if (dense >= 0)
                {
                    var last = --_denseCount;
                    _storeToDense[change.Index] = -1;
                    if (dense != last)
                    {
                        var movedStore = _denseToStore[last];
                        _instances[dense] = _instances[last];
                        _denseToStore[dense] = movedStore;
                        _storeToDense[movedStore] = dense;
                        bytes += UploadDenseSlot(dense);
                        patched++;
                    }
                }
            }
        }
        _syncedPublicationVersion = metadata.PublicationVersion;
        return new SyncResult(patched, bytes);
    }

    private SyncResult FullSynchronize(in LightStoreMetadata2D metadata)
    {
        EnsureScratchCapacity(Math.Max(1, metadata.SlotHighWater));
        EnsureMappingCapacity(Math.Max(1, metadata.SlotHighWater));
        Array.Fill(_storeToDense, -1);
        _denseCount = 0;
        if (metadata.SlotHighWater != 0)
        {
            Array.Clear(_slotScratch, 0, metadata.SlotHighWater);
            _lights.CopyPublishedSlots(0, _slotScratch.AsSpan(0, metadata.SlotHighWater));
            for (var storeIndex = 0; storeIndex < metadata.SlotHighWater; storeIndex++)
            {
                var published = _slotScratch[storeIndex];
                if (!IsRenderable(published)) continue;
                var dense = _denseCount++;
                _instances[dense] = ToInstance(published);
                _storeToDense[storeIndex] = dense;
                _denseToStore[dense] = storeIndex;
            }
            if (_denseCount != 0)
            {
                var data = MemoryMarshal.AsBytes(_instances.AsSpan(0, _denseCount));
                for (var frame = 0; frame < Frames; frame++) _r.WriteBuffer(_instanceBuffers[frame], 0, data);
            }
        }
        _lightSequence = metadata.ChangeSequence;
        _syncedPublicationVersion = metadata.PublicationVersion;
        var byteCount = (long)_denseCount * Marshal.SizeOf<LightInstance>() * Frames;
        return new SyncResult(_denseCount, byteCount);
    }

    private long UploadDenseSlot(int denseIndex)
    {
        var data = MemoryMarshal.AsBytes(_instances.AsSpan(denseIndex, 1));
        var offset = checked(denseIndex * Marshal.SizeOf<LightInstance>());
        for (var frame = 0; frame < Frames; frame++) _r.WriteBuffer(_instanceBuffers[frame], offset, data);
        return (long)data.Length * Frames;
    }

    private static bool IsRenderable(in PublishedLightSlot2D slot)
        => slot.Active && slot.Light is { Enabled: true, Intensity: > 0f };

    private static LightInstance ToInstance(in PublishedLightSlot2D slot)
    {
        if (!IsRenderable(slot) || slot.Light is not { } light) return default;
        var color = light.Color.Clamped();
        return new LightInstance(
            new Vector4(light.Position.X, light.Position.Y, light.Radius, light.Height),
            new Vector4(color.R, color.G, color.B, light.Intensity * color.A));
    }

    private bool EnsureInstanceCapacity(int count)
    {
        if (count <= _instanceCapacity) return false;
        var capacity = _instanceCapacity;
        while (capacity < count) capacity = Math.Min(LightStore2D.MaximumLights, checked(capacity * 2));
        for (var frame = 0; frame < Frames; frame++)
        {
            if (_instanceBuffers[frame].IsValid && _r.IsAlive(_instanceBuffers[frame])) _r.Destroy(_instanceBuffers[frame]);
            _instanceBuffers[frame] = CreateInstanceBuffer(capacity, frame);
        }
        Array.Resize(ref _instances, capacity);
        Array.Resize(ref _denseToStore, capacity);
        _instanceCapacity = capacity;
        ClearGroups();
        return true;
    }

    private void EnsureMappingCapacity(int count)
    {
        if (count <= _storeToDense.Length) return;
        var oldLength = _storeToDense.Length;
        var capacity = oldLength;
        while (capacity < count) capacity = Math.Min(LightStore2D.MaximumLights, checked(capacity * 2));
        Array.Resize(ref _storeToDense, capacity);
        Array.Fill(_storeToDense, -1, oldLength, capacity - oldLength);
    }

    private void EnsureScratchCapacity(int count)
    {
        if (count <= _slotScratch.Length) return;
        var capacity = _slotScratch.Length;
        while (capacity < count) capacity = Math.Min(LightStore2D.MaximumLights, checked(capacity * 2));
        Array.Resize(ref _slotScratch, capacity);
    }

    private RhiResourceHandle2D CreateInstanceBuffer(int capacity, int frame) => _r.CreateBuffer(new RhiBufferDescriptor2D(
        checked(capacity * Marshal.SizeOf<LightInstance>()),
        RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
        $"lighting-retained-instances-{frame}",
        RhiResourceResidency2D.GpuMutable));

    private RhiResourceHandle2D CreateAmbientPipeline(RhiTextureFormat2D format) => _r.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
        _ambientVs, _ambientFs,
        [new RhiVertexBufferLayout2D(0, Marshal.SizeOf<Q>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)])],
        AmbientBindings, topology: RhiPrimitiveTopology2D.TriangleStrip, blend: RhiBlendState2D.Disabled, colorFormat: format, label: $"lighting-ambient-{format}"));

    private RhiResourceHandle2D CreateLightPipeline(RhiTextureFormat2D format) => _r.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
        _lightVs, _lightFs,
        [new RhiVertexBufferLayout2D(0, Marshal.SizeOf<Q>(), RhiVertexStepMode2D.Vertex, [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]),
         new RhiVertexBufferLayout2D(1, Marshal.SizeOf<LightInstance>(), RhiVertexStepMode2D.Instance, [new RhiVertexAttribute2D("iPositionRadiusHeight", 1, RhiVertexFormat2D.Float4, 0), new RhiVertexAttribute2D("iColorIntensity", 2, RhiVertexFormat2D.Float4, 16)])],
        LightBindings, topology: RhiPrimitiveTopology2D.TriangleStrip, blend: RhiBlendState2D.Additive, colorFormat: format, label: $"lighting-volume-{format}"));

    private static RhiBindingLayoutEntry2D[] AmbientBindings =>
    [
        new(0, "uAlbedo", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
        new(3, "uEmissive", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
        new(4, "LightingFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.AllGraphics)
    ];

    private static RhiBindingLayoutEntry2D[] LightBindings =>
    [
        new(0, "uAlbedo", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
        new(1, "uNormal", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
        new(2, "uOcclusion", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment),
        new(4, "LightingFrame", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.AllGraphics),
        new(5, "uShadowMask", RhiBindingKind2D.SampledTexture, RhiShaderStageMask2D.Fragment)
    ];

    private RhiResourceHandle2D Group(in LightingSurfaceInputs2D inputs, int slot, bool ambient)
    {
        var key = new BindKey(inputs.Albedo, inputs.Normal, inputs.Occlusion, inputs.Emissive, inputs.ShadowMask, slot, ambient);
        if (_groups.TryGetValue(key, out var group) && _r.IsAlive(group)) return group;
        var textures = ambient
            ? new[] { new RhiTextureBinding2D(0, inputs.Albedo, _sampler), new RhiTextureBinding2D(3, inputs.Emissive, _sampler) }
            : new[] { new RhiTextureBinding2D(0, inputs.Albedo, _sampler), new RhiTextureBinding2D(1, inputs.Normal, _sampler), new RhiTextureBinding2D(2, inputs.Occlusion, _sampler), new RhiTextureBinding2D(5, inputs.ShadowMask, _sampler) };
        group = _r.CreateBindGroup(new RhiBindGroupDescriptor2D(
            textures,
            [new RhiUniformBufferBinding2D(4, _uniforms[slot], 0, Marshal.SizeOf<FrameUniform>())],
            ambient ? "lighting-ambient-bind" : "lighting-volume-bind"));
        _groups[key] = group;
        return group;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _r.GpuStateInvalidated -= OnGpuStateInvalidated;
        if (_graph is not null) _graph.ResourcesReleasing -= OnGraphResourcesReleasing;
        ClearGroups();
        foreach (var p in _ambientPipelines) if (p.IsValid && _r.IsAlive(p)) _r.Destroy(p);
        foreach (var p in _lightPipelines) if (p.IsValid && _r.IsAlive(p)) _r.Destroy(p);
        foreach (var shader in new[] { _ambientVs, _ambientFs, _lightVs, _lightFs }) if (_r.IsAlive(shader)) _r.Destroy(shader);
        foreach (var u in _uniforms) if (_r.IsAlive(u)) _r.Destroy(u);
        foreach (var b in _instanceBuffers) if (b.IsValid && _r.IsAlive(b)) _r.Destroy(b);
        if (_r.IsAlive(_sampler)) _r.Destroy(_sampler);
        if (_r.IsAlive(_quad)) _r.Destroy(_quad);
    }

    private void ClearGroups()
    {
        foreach (var group in _groups.Values) if (_r.IsAlive(group)) _r.Destroy(group);
        _groups.Clear();
    }

    private void OnGraphResourcesReleasing(object? sender, EventArgs e) => ClearGroups();

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        // GPU-mutable light instances are reconstructed from the authoritative published LightStore on the next Record.
        _syncedPublicationVersion = -1;
        _lightSequence = 0;
        ClearGroups();
    }

    private void ValidateTexture(RhiResourceHandle2D handle)
    {
        if (!handle.IsValid || handle.Kind != RhiResourceKind2D.Texture || !_r.IsAlive(handle)) throw new InvalidOperationException($"Lighting input texture is stale: {handle}.");
        var descriptor = _r.GetDescriptor<RhiTextureDescriptor2D>(handle);
        if ((descriptor.Usage & RhiTextureUsage2D.Sampled) == 0) throw new InvalidOperationException("Lighting input is not sampleable.");
        if (descriptor.Dimension != RhiTextureDimension2D.Texture2D) throw new InvalidOperationException("Lighting surfaces must be Texture2D resources.");
    }

    private readonly record struct SyncResult(int PatchedLights, long UploadedBytes);
    private readonly record struct BindKey(RhiResourceHandle2D A, RhiResourceHandle2D N, RhiResourceHandle2D O, RhiResourceHandle2D E, RhiResourceHandle2D S, int Slot, bool Ambient);
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private readonly struct Q(float x, float y) { public readonly float X = x, Y = y; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private readonly struct LightInstance(Vector4 positionRadiusHeight, Vector4 colorIntensity) { public readonly Vector4 PositionRadiusHeight = positionRadiusHeight, ColorIntensity = colorIntensity; }
    [StructLayout(LayoutKind.Sequential, Pack = 4)] private struct FrameUniform(Vector4 x, Vector4 y, Vector4 viewport, Vector4 ambient) { public Vector4 X = x, Y = y, Viewport = viewport, Ambient = ambient; }

    private const string AmbientVS = @"#version 300 es
precision highp float;layout(location=0)in vec2 aCorner;out vec2 vUv;void main(){vUv=aCorner*.5+.5;gl_Position=vec4(aCorner,0,1);}";
    private const string AmbientFS = @"#version 300 es
precision highp float;uniform sampler2D uAlbedo;uniform sampler2D uEmissive;layout(std140)uniform LightingFrame{vec4 uX;vec4 uY;vec4 uViewport;vec4 uAmbient;};in vec2 vUv;out vec4 outColor;void main(){vec4 a=texture(uAlbedo,vUv);vec3 e=texture(uEmissive,vUv).rgb;vec3 rgb=a.rgb*uAmbient.rgb+e;outColor=vec4(min(max(rgb,vec3(0.0)),vec3(a.a)),a.a);}";
    private const string LightVS = @"#version 300 es
precision highp float;layout(location=0)in vec2 aCorner;layout(location=1)in vec4 iPositionRadiusHeight;layout(location=2)in vec4 iColorIntensity;layout(std140)uniform LightingFrame{vec4 uX;vec4 uY;vec4 uViewport;vec4 uAmbient;};out vec2 vWorld;flat out vec4 vPositionRadiusHeight;flat out vec4 vColorIntensity;flat out float vActive;void main(){if(iPositionRadiusHeight.z<=0.0||iColorIntensity.a<=0.0){gl_Position=vec4(2.0,2.0,0.0,1.0);vWorld=vec2(0.0);vPositionRadiusHeight=iPositionRadiusHeight;vColorIntensity=iColorIntensity;vActive=0.0;return;}vec2 world=iPositionRadiusHeight.xy+aCorner*iPositionRadiusHeight.z;vec3 p=vec3(world,1.0);gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0,1);vWorld=world;vPositionRadiusHeight=iPositionRadiusHeight;vColorIntensity=iColorIntensity;vActive=1.0;}";
    private const string LightFS = @"#version 300 es
precision highp float;uniform sampler2D uAlbedo;uniform sampler2D uNormal;uniform sampler2D uOcclusion;uniform sampler2D uShadowMask;layout(std140)uniform LightingFrame{vec4 uX;vec4 uY;vec4 uViewport;vec4 uAmbient;};in vec2 vWorld;flat in vec4 vPositionRadiusHeight;flat in vec4 vColorIntensity;flat in float vActive;out vec4 outColor;void main(){if(vActive<0.5)discard;vec2 delta=vPositionRadiusHeight.xy-vWorld;float radius=max(vPositionRadiusHeight.z,.0001);float dist=length(delta);if(dist>=radius)discard;vec2 uv=gl_FragCoord.xy*uViewport.zw;vec4 a=texture(uAlbedo,uv);vec3 n=normalize(texture(uNormal,uv).xyz*2.0-1.0);float occ=texture(uOcclusion,uv).r;float shadow=texture(uShadowMask,uv).r;float z=max(vPositionRadiusHeight.w,1.0);vec3 l=normalize(vec3(delta,z));float atten=1.0-dist/radius;atten*=atten;float ndl=max(dot(n,l),0.0);vec3 rgb=a.rgb*vColorIntensity.rgb*(vColorIntensity.a*atten*ndl*occ*shadow);outColor=vec4(rgb,0.0);}";
}
