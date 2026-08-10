using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Render2D.Particles;

public sealed record GpuParticleEmitter2D
{
    public Vector2 Position { get; set; }
    public Vector2 Acceleration { get; set; } = new(0f, 60f);
    public float LinearDrag { get; set; }
    public float RadialAcceleration { get; set; }
    public float TangentialAcceleration { get; set; }
    public float MinimumLifetime { get; set; } = 0.8f;
    public float MaximumLifetime { get; set; } = 2.5f;
    public float MinimumSpeed { get; set; } = 30f;
    public float MaximumSpeed { get; set; } = 180f;
    public float MinimumSize { get; set; } = 2f;
    public float MaximumSize { get; set; } = 12f;
    public float SpawnSpreadRadians { get; set; } = MathF.PI * 2f;
    public float SpawnDirectionRadians { get; set; } = -MathF.PI * 0.5f;
    public float WarmupWindowSeconds { get; set; } = 2f;
    public ColorRgba2D StartColor { get; set; } = new(1f, 0.75f, 0.2f, 1f);
    public ColorRgba2D EndColor { get; set; } = new(1f, 0.1f, 0.03f, 0f);

    public void Validate()
    {
        if (!Finite(Position) || !Finite(Acceleration) || !float.IsFinite(MinimumLifetime) || !float.IsFinite(MaximumLifetime) || MinimumLifetime <= 0 || MaximumLifetime < MinimumLifetime)
            throw new ArgumentOutOfRangeException(nameof(MinimumLifetime));
        if (!float.IsFinite(MinimumSpeed) || !float.IsFinite(MaximumSpeed) || MinimumSpeed < 0 || MaximumSpeed < MinimumSpeed)
            throw new ArgumentOutOfRangeException(nameof(MinimumSpeed));
        if (!float.IsFinite(MinimumSize) || !float.IsFinite(MaximumSize) || MinimumSize <= 0 || MaximumSize < MinimumSize)
            throw new ArgumentOutOfRangeException(nameof(MinimumSize));
        if (!float.IsFinite(SpawnSpreadRadians) || SpawnSpreadRadians < 0 || SpawnSpreadRadians > MathF.PI * 2f || !float.IsFinite(SpawnDirectionRadians))
            throw new ArgumentOutOfRangeException(nameof(SpawnSpreadRadians));
        if (!float.IsFinite(WarmupWindowSeconds) || WarmupWindowSeconds < 0 || WarmupWindowSeconds > 120f)
            throw new ArgumentOutOfRangeException(nameof(WarmupWindowSeconds));
        if (!float.IsFinite(LinearDrag) || LinearDrag < 0f || LinearDrag > 100f || !float.IsFinite(RadialAcceleration) || MathF.Abs(RadialAcceleration) > 100_000f || !float.IsFinite(TangentialAcceleration) || MathF.Abs(TangentialAcceleration) > 100_000f)
            throw new ArgumentOutOfRangeException(nameof(LinearDrag));
        ValidateColor(StartColor);
        ValidateColor(EndColor);
    }

    private static bool Finite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
    private static void ValidateColor(ColorRgba2D color)
    {
        if (!float.IsFinite(color.R) || !float.IsFinite(color.G) || !float.IsFinite(color.B) || !float.IsFinite(color.A))
            throw new ArgumentOutOfRangeException(nameof(color));
    }
}

public readonly record struct GpuParticleStatistics2D(int ParticleCapacity, int SimulationDrawCalls, int RenderDrawCalls, long ParticleStateBytes)
{
    public int SimulationSubsteps { get; init; }
    public double SimulatedSeconds { get; init; }
    public double PendingSeconds { get; init; }
    public int PhysicalPasses { get; init; }
    public bool GpuVisibilityCulling { get; init; }
}

/// <summary>
/// GPU-authoritative particle simulation. Transform-feedback substeps and the visible particle draw are recorded
/// into one caller-owned graphics pass; no CPU particle compaction or software simulation/render fallback exists.
/// Context restoration deterministically reseeds both GPU state buffers because lost GPU state is unrecoverable.
/// </summary>
public sealed class GpuParticleSystem2D : IRhiFrameSource2D, IDisposable
{
    public const RhiFeature2D RequiredFeature = RhiFeature2D.TransformFeedback;
    private const int Frames = 3;
    private const int ResetChunkParticles = 4096;

    private readonly Scene2D _scene;
    private readonly RhiResourceRegistry2D _resources;
    private readonly RhiResourceHandle2D[] _state = new RhiResourceHandle2D[2];
    private readonly RhiResourceHandle2D _quad;
    private readonly RhiResourceHandle2D _simulationVertexShader;
    private readonly RhiResourceHandle2D _simulationFragmentShader;
    private readonly RhiResourceHandle2D _renderVertexShader;
    private readonly RhiResourceHandle2D _renderFragmentShader;
    private readonly RhiResourceHandle2D[] _simulationUniforms = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[] _renderUniforms;
    private readonly RhiResourceHandle2D[] _simulationGroups = new RhiResourceHandle2D[Frames];
    private readonly RhiResourceHandle2D[] _renderGroups;
    private readonly RhiResourceHandle2D[,] _simulationPipelines = new RhiResourceHandle2D[3, 1];
    private readonly RhiResourceHandle2D[,] _renderPipelines = new RhiResourceHandle2D[3, 1];
    private readonly object _emitterGate = new();
    private readonly ParticleState[] _resetScratch = new ParticleState[ResetChunkParticles];
    private readonly int _maximumViews;

    private GpuParticleEmitter2D _emitter = new();
    private long _pendingSimulationNanoseconds;
    private int _readIndex;
    private double _time;
    private long _preparedFrame = -1;
    private bool _simulationRecorded;
    private int _preparedSimulationSlot;
    private int _preparedRenderSlot;
    private int _preparedSubsteps;
    private long _preparedSimulatedNanoseconds;
    private RhiTextureFormat2D _preparedFormat;
    private int _preparedWidth;
    private int _preparedHeight;
    private int _lastSimulationDrawCalls;
    private int _lastRenderDrawCalls;
    private int _lastSimulationSubsteps;
    private long _lastSimulatedNanoseconds;
    private bool _disposed;

    public GpuParticleSystem2D(Scene2D scene, RhiResourceRegistry2D resources, int particleCapacity = 65_536, int maximumViews = 16)
    {
        _scene = scene ?? throw new ArgumentNullException(nameof(scene));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (particleCapacity < 1 || particleCapacity > 4_000_000) throw new ArgumentOutOfRangeException(nameof(particleCapacity));
        if (maximumViews < 1 || maximumViews > 256) throw new ArgumentOutOfRangeException(nameof(maximumViews));
        ParticleCapacity = particleCapacity;
        _maximumViews = maximumViews;
        _renderUniforms = new RhiResourceHandle2D[Frames * maximumViews];
        _renderGroups = new RhiResourceHandle2D[_renderUniforms.Length];

        var stateBytes = checked(particleCapacity * ParticleState.Stride);
        for (var index = 0; index < 2; index++)
            _state[index] = _resources.CreateBuffer(new RhiBufferDescriptor2D(
                stateBytes,
                RhiBufferUsage2D.Vertex | RhiBufferUsage2D.TransformFeedback | RhiBufferUsage2D.CopyDestination | RhiBufferUsage2D.Dynamic,
                $"gpu-particle-state-{index}",
                RhiResourceResidency2D.GpuMutable));

        var quad = new QuadVertex[] { new(-0.5f, -0.5f), new(0.5f, -0.5f), new(-0.5f, 0.5f), new(0.5f, 0.5f) };
        _quad = _resources.CreateBuffer(new RhiBufferDescriptor2D(quad.Length * Marshal.SizeOf<QuadVertex>(), RhiBufferUsage2D.Vertex, "particle-quad"), MemoryMarshal.AsBytes(quad.AsSpan()));
        for (var index = 0; index < Frames; index++)
            _simulationUniforms[index] = _resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<SimulationUniform>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"particle-sim-u-{index}"));
        for (var index = 0; index < _renderUniforms.Length; index++)
            _renderUniforms[index] = _resources.CreateBuffer(new RhiBufferDescriptor2D(Marshal.SizeOf<RenderUniform>(), RhiBufferUsage2D.Uniform | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination, $"particle-render-u-{index}"));

        _simulationVertexShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, SimulationVertexShader, "particle-sim-vs"));
        _simulationFragmentShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, SimulationFragmentShader, "particle-sim-fs"));
        _renderVertexShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Vertex, RenderVertexShader, "particle-render-vs"));
        _renderFragmentShader = _resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(RhiShaderStage2D.Fragment, RenderFragmentShader, "particle-render-fs"));
        foreach (var format in new[] { RhiTextureFormat2D.Rgba8Unorm, RhiTextureFormat2D.Rgba8UnormSrgb })
        {
            _simulationPipelines[(int)format, 0] = CreateSimulationPipeline(format);
            _renderPipelines[(int)format, 0] = CreateRenderPipeline(format);
        }

        _scene.CameraPublished += OnCameraPublished;
        _resources.GpuStateInvalidated += OnGpuStateInvalidated;
        ResetParticleState(notify: false);
    }

    public event EventHandler? Invalidated;
    public int ParticleCapacity { get; }
    public RhiResourceHandle2D RenderTarget { get; set; }
    public RhiLoadOperation2D LoadOperation { get; set; } = RhiLoadOperation2D.Load;
    public RhiStoreOperation2D StoreOperation { get; set; } = RhiStoreOperation2D.Store;
    public float SimulationTimeScale { get; set; } = 1f;
    public float MaximumSimulationStepSeconds { get; set; } = 1f / 60f;
    public int MaximumSimulationSubsteps { get; set; } = 8;

    public GpuParticleEmitter2D Emitter
    {
        get { lock (_emitterGate) return _emitter with { }; }
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            value.Validate();
            lock (_emitterGate) _emitter = value with { };
            Invalidated?.Invoke(this, EventArgs.Empty);
        }
    }

    public GpuParticleStatistics2D Statistics => new(
        ParticleCapacity,
        Volatile.Read(ref _lastSimulationDrawCalls),
        Volatile.Read(ref _lastRenderDrawCalls),
        (long)ParticleCapacity * ParticleState.Stride * 2)
    {
        SimulationSubsteps = Volatile.Read(ref _lastSimulationSubsteps),
        SimulatedSeconds = Volatile.Read(ref _lastSimulatedNanoseconds) / 1_000_000_000d,
        PendingSeconds = Interlocked.Read(ref _pendingSimulationNanoseconds) / 1_000_000_000d,
        PhysicalPasses = Volatile.Read(ref _lastRenderDrawCalls) == 0 ? 0 : 1,
        GpuVisibilityCulling = true,
    };

    public void SetEmitterPosition(Vector2 position)
    {
        if (!float.IsFinite(position.X) || !float.IsFinite(position.Y)) throw new ArgumentOutOfRangeException(nameof(position));
        lock (_emitterGate) _emitter.Position = position;
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void AdvanceSimulation(double deltaSeconds)
    {
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0 || deltaSeconds > 1) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        Interlocked.Add(ref _pendingSimulationNanoseconds, (long)Math.Round(deltaSeconds * 1_000_000_000d));
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Prepares retained simulation and view uniforms outside the graphics pass.</summary>
    public void PrepareFrame(in RhiFrameContext2D context, in CameraView2D view, int targetWidth, int targetHeight, int viewIndex = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateSettings();
        if (targetWidth < 1 || targetHeight < 1) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if ((uint)viewIndex >= (uint)_maximumViews) throw new ArgumentOutOfRangeException(nameof(viewIndex));

        var frameSlot = (int)(context.FrameNumber % Frames);
        if (_preparedFrame != context.FrameNumber)
        {
            _preparedFrame = context.FrameNumber;
            _simulationRecorded = false;
            _preparedSimulationSlot = frameSlot;
            PrepareSimulation(frameSlot);
            Volatile.Write(ref _lastRenderDrawCalls, 0);
        }

        _preparedRenderSlot = frameSlot * _maximumViews + viewIndex;
        _preparedFormat = TargetFormat();
        _preparedWidth = targetWidth;
        _preparedHeight = targetHeight;
        var pixelToClip = Matrix3x2.CreateScale(2f / targetWidth, -2f / targetHeight) * Matrix3x2.CreateTranslation(-1f, 1f);
        var matrix = view.WorldToPixels * pixelToClip;
        var uniform = new RenderUniform(
            new Vector4(matrix.M11, matrix.M21, matrix.M31, 0f),
            new Vector4(matrix.M12, matrix.M22, matrix.M32, 0f));
        _resources.WriteBuffer(_renderUniforms[_preparedRenderSlot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));
    }

    /// <summary>Records simulation substeps and particle rendering into an already-open unified pass.</summary>
    public void RecordPrepared(RhiRenderPassEncoder2D pass)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_preparedFrame < 0) throw new InvalidOperationException("PrepareFrame must be called before RecordPrepared.");

        if (!_simulationRecorded)
        {
            for (var step = 0; step < _preparedSubsteps; step++)
            {
                var writeIndex = 1 - _readIndex;
                pass.SetPipeline(_simulationPipelines[(int)_preparedFormat, 0]);
                pass.SetVertexBuffer(0, _state[_readIndex], 0, ParticleCapacity * ParticleState.Stride);
                pass.SetBindGroup(GetSimulationGroup(_preparedSimulationSlot));
                pass.SetTransformFeedbackBuffer(_state[writeIndex], 0, ParticleCapacity * ParticleState.Stride);
                pass.BeginTransformFeedback();
                pass.Draw(ParticleCapacity, 1);
                pass.EndTransformFeedback();
                _readIndex = writeIndex;
            }
            _simulationRecorded = true;
            Volatile.Write(ref _lastSimulationDrawCalls, _preparedSubsteps);
            Volatile.Write(ref _lastSimulationSubsteps, _preparedSubsteps);
            Volatile.Write(ref _lastSimulatedNanoseconds, _preparedSimulatedNanoseconds);
        }

        pass.SetPipeline(_renderPipelines[(int)_preparedFormat, 0]);
        pass.SetVertexBuffer(0, _quad, 0, Marshal.SizeOf<QuadVertex>() * 4);
        pass.SetVertexBuffer(1, _state[_readIndex], 0, ParticleCapacity * ParticleState.Stride);
        pass.SetBindGroup(GetRenderGroup(_preparedRenderSlot));
        pass.Draw(4, ParticleCapacity);
        Volatile.Write(ref _lastRenderDrawCalls, 1);
    }

    /// <summary>Standalone compatibility entry point; still emits exactly one physical graphics pass.</summary>
    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var size = TargetSize(context);
        var view = _scene.CapturePublishedCamera().CreateView(new Vector2(size.Width, size.Height), 1f);
        PrepareFrame(context, view, size.Width, size.Height);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(RenderTarget, LoadOperation, StoreOperation, ColorRgba2D.Transparent, label: "gpu-particle-unified"));
        pass.SetViewport(new RhiViewport2D(0, 0, size.Width, size.Height));
        pass.DisableScissor();
        RecordPrepared(pass);
    }

    public void Restart()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ResetParticleState(notify: true);
    }

    private void PrepareSimulation(int slot)
    {
        var emitter = CaptureEmitter();
        var pending = Interlocked.Exchange(ref _pendingSimulationNanoseconds, 0);
        _preparedSubsteps = 0;
        _preparedSimulatedNanoseconds = 0;
        Volatile.Write(ref _lastSimulationDrawCalls, 0);
        Volatile.Write(ref _lastSimulationSubsteps, 0);
        Volatile.Write(ref _lastSimulatedNanoseconds, 0);

        var scaledSeconds = pending > 0 ? pending / 1_000_000_000d * SimulationTimeScale : 0d;
        if (pending > 0 && SimulationTimeScale == 0f) Interlocked.Add(ref _pendingSimulationNanoseconds, pending);
        if (scaledSeconds <= 0d) return;

        var budget = MaximumSimulationStepSeconds * MaximumSimulationSubsteps;
        var processed = Math.Min(scaledSeconds, budget);
        _preparedSubsteps = Math.Clamp((int)Math.Ceiling(processed / MaximumSimulationStepSeconds), 1, MaximumSimulationSubsteps);
        var dt = (float)(processed / _preparedSubsteps);
        var consumedBase = processed / SimulationTimeScale;
        var remainderBase = Math.Max(0d, pending / 1_000_000_000d - consumedBase);
        if (remainderBase > 0d) Interlocked.Add(ref _pendingSimulationNanoseconds, (long)Math.Round(remainderBase * 1_000_000_000d));
        _time += processed;
        _preparedSimulatedNanoseconds = (long)Math.Round(processed * 1_000_000_000d);

        var uniform = new SimulationUniform(
            new Vector4(dt, (float)(_time % 16384.0), ParticleCapacity, emitter.WarmupWindowSeconds),
            new Vector4(emitter.Position, emitter.MinimumLifetime, emitter.MaximumLifetime),
            new Vector4(emitter.MinimumSpeed, emitter.MaximumSpeed, emitter.Acceleration.X, emitter.Acceleration.Y),
            new Vector4(emitter.MinimumSize, emitter.MaximumSize, emitter.SpawnDirectionRadians, emitter.SpawnSpreadRadians),
            new Vector4(emitter.LinearDrag, emitter.RadialAcceleration, emitter.TangentialAcceleration, 0f),
            ToVector(emitter.StartColor),
            ToVector(emitter.EndColor));
        _resources.WriteBuffer(_simulationUniforms[slot], 0, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref uniform, 1)));
    }

    private void ValidateSettings()
    {
        if (!float.IsFinite(SimulationTimeScale) || SimulationTimeScale < 0 || SimulationTimeScale > 16) throw new InvalidOperationException("Particle time scale is invalid.");
        if (!float.IsFinite(MaximumSimulationStepSeconds) || MaximumSimulationStepSeconds <= 0f || MaximumSimulationStepSeconds > 0.1f) throw new InvalidOperationException("Maximum particle simulation step must be in (0, 0.1].");
        if (MaximumSimulationSubsteps < 1 || MaximumSimulationSubsteps > 64) throw new InvalidOperationException("Maximum particle simulation substeps must be in [1,64].");
    }

    private void OnCameraPublished(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);

    private void OnGpuStateInvalidated(object? sender, RhiGpuStateInvalidatedEventArgs2D e)
    {
        ResetParticleState(notify: false);
        EngineLog2D.Warning("Render2D.Particles", $"GPU context generation changed {e.PreviousGeneration}->{e.ContextGeneration}; transform-feedback particle state was deterministically reseeded.");
    }

    private void ResetParticleState(bool notify)
    {
        var emitter = CaptureEmitter();
        var warmup = Math.Max(emitter.WarmupWindowSeconds, 0.0001f);
        for (var offset = 0; offset < ParticleCapacity; offset += _resetScratch.Length)
        {
            var count = Math.Min(_resetScratch.Length, ParticleCapacity - offset);
            for (var index = 0; index < count; index++)
            {
                var seed = Hash01((uint)(offset + index + 1));
                _resetScratch[index] = new ParticleState(emitter.Position, Vector2.Zero, -seed * warmup, 1f, 1f, seed, Vector4.Zero);
            }
            var bytes = MemoryMarshal.AsBytes(_resetScratch.AsSpan(0, count));
            var byteOffset = checked(offset * ParticleState.Stride);
            _resources.WriteBuffer(_state[0], byteOffset, bytes);
            _resources.WriteBuffer(_state[1], byteOffset, bytes);
        }
        _readIndex = 0;
        _time = 0;
        _preparedFrame = -1;
        _simulationRecorded = false;
        Interlocked.Exchange(ref _pendingSimulationNanoseconds, 0);
        if (notify) Invalidated?.Invoke(this, EventArgs.Empty);
    }

    private RhiResourceHandle2D CreateSimulationPipeline(RhiTextureFormat2D format) => _resources.CreateRenderPipeline(
        new RhiRenderPipelineDescriptor2D(
            _simulationVertexShader,
            _simulationFragmentShader,
            [new RhiVertexBufferLayout2D(0, ParticleState.Stride, RhiVertexStepMode2D.Vertex,
            [
                new RhiVertexAttribute2D("aPosition", 0, RhiVertexFormat2D.Float2, 0),
                new RhiVertexAttribute2D("aVelocity", 1, RhiVertexFormat2D.Float2, 8),
                new RhiVertexAttribute2D("aAge", 2, RhiVertexFormat2D.Float, 16),
                new RhiVertexAttribute2D("aLifetime", 3, RhiVertexFormat2D.Float, 20),
                new RhiVertexAttribute2D("aSize", 4, RhiVertexFormat2D.Float, 24),
                new RhiVertexAttribute2D("aSeed", 5, RhiVertexFormat2D.Float, 28),
                new RhiVertexAttribute2D("aColor", 6, RhiVertexFormat2D.Float4, 32),
            ])],
            [new RhiBindingLayoutEntry2D(0, "ParticleSimulation", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)],
            topology: RhiPrimitiveTopology2D.PointList,
            colorFormat: format,
            label: $"particle-sim-{format}",
            transformFeedbackVaryings: ["tfPosition", "tfVelocity", "tfAge", "tfLifetime", "tfSize", "tfSeed", "tfColor"]));

    private RhiResourceHandle2D CreateRenderPipeline(RhiTextureFormat2D format) => _resources.CreateRenderPipeline(
        new RhiRenderPipelineDescriptor2D(
            _renderVertexShader,
            _renderFragmentShader,
            [
                new RhiVertexBufferLayout2D(0, Marshal.SizeOf<QuadVertex>(), RhiVertexStepMode2D.Vertex,
                    [new RhiVertexAttribute2D("aCorner", 0, RhiVertexFormat2D.Float2, 0)]),
                new RhiVertexBufferLayout2D(1, ParticleState.Stride, RhiVertexStepMode2D.Instance,
                [
                    new RhiVertexAttribute2D("iPosition", 1, RhiVertexFormat2D.Float2, 0),
                    new RhiVertexAttribute2D("iVelocity", 2, RhiVertexFormat2D.Float2, 8),
                    new RhiVertexAttribute2D("iAge", 3, RhiVertexFormat2D.Float, 16),
                    new RhiVertexAttribute2D("iLifetime", 4, RhiVertexFormat2D.Float, 20),
                    new RhiVertexAttribute2D("iSize", 5, RhiVertexFormat2D.Float, 24),
                    new RhiVertexAttribute2D("iSeed", 6, RhiVertexFormat2D.Float, 28),
                    new RhiVertexAttribute2D("iColor", 7, RhiVertexFormat2D.Float4, 32),
                ]),
            ],
            [new RhiBindingLayoutEntry2D(0, "ParticleRender", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Vertex)],
            topology: RhiPrimitiveTopology2D.TriangleStrip,
            blend: RhiBlendState2D.PremultipliedAlpha,
            colorFormat: format,
            label: $"particle-render-{format}"));

    private RhiResourceHandle2D GetSimulationGroup(int slot)
    {
        if (_simulationGroups[slot].IsValid && _resources.IsAlive(_simulationGroups[slot])) return _simulationGroups[slot];
        return _simulationGroups[slot] = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            uniformBuffers: [new RhiUniformBufferBinding2D(0, _simulationUniforms[slot], 0, Marshal.SizeOf<SimulationUniform>())]));
    }

    private RhiResourceHandle2D GetRenderGroup(int slot)
    {
        if (_renderGroups[slot].IsValid && _resources.IsAlive(_renderGroups[slot])) return _renderGroups[slot];
        return _renderGroups[slot] = _resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            uniformBuffers: [new RhiUniformBufferBinding2D(0, _renderUniforms[slot], 0, Marshal.SizeOf<RenderUniform>())]));
    }

    private (int Width, int Height) TargetSize(in RhiFrameContext2D context)
    {
        if (!RenderTarget.IsValid) return (context.PixelWidth, context.PixelHeight);
        var renderTarget = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(RenderTarget);
        var texture = _resources.GetDescriptor<RhiTextureDescriptor2D>(renderTarget.ColorTexture);
        return (texture.Width, texture.Height);
    }

    private RhiTextureFormat2D TargetFormat()
    {
        if (!RenderTarget.IsValid) return RhiTextureFormat2D.Rgba8Unorm;
        var renderTarget = _resources.GetDescriptor<RhiRenderTargetDescriptor2D>(RenderTarget);
        var format = _resources.GetDescriptor<RhiTextureDescriptor2D>(renderTarget.ColorTexture).Format;
        if (format is not (RhiTextureFormat2D.Rgba8Unorm or RhiTextureFormat2D.Rgba8UnormSrgb))
            throw new NotSupportedException($"Particle target {format} is unsupported.");
        return format;
    }

    private EmitterSnapshot CaptureEmitter()
    {
        lock (_emitterGate)
        {
            _emitter.Validate();
            return new EmitterSnapshot(
                _emitter.Position, _emitter.Acceleration, _emitter.MinimumLifetime, _emitter.MaximumLifetime,
                _emitter.MinimumSpeed, _emitter.MaximumSpeed, _emitter.MinimumSize, _emitter.MaximumSize,
                _emitter.SpawnSpreadRadians, _emitter.SpawnDirectionRadians, _emitter.WarmupWindowSeconds,
                _emitter.LinearDrag, _emitter.RadialAcceleration, _emitter.TangentialAcceleration,
                _emitter.StartColor, _emitter.EndColor);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _resources.GpuStateInvalidated -= OnGpuStateInvalidated;
        _scene.CameraPublished -= OnCameraPublished;
        foreach (var group in _simulationGroups) if (group.IsValid && _resources.IsAlive(group)) _resources.Destroy(group);
        foreach (var group in _renderGroups) if (group.IsValid && _resources.IsAlive(group)) _resources.Destroy(group);
        foreach (var pipeline in _simulationPipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var pipeline in _renderPipelines) if (pipeline.IsValid && _resources.IsAlive(pipeline)) _resources.Destroy(pipeline);
        foreach (var shader in new[] { _simulationVertexShader, _simulationFragmentShader, _renderVertexShader, _renderFragmentShader }) if (_resources.IsAlive(shader)) _resources.Destroy(shader);
        foreach (var uniform in _simulationUniforms) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        foreach (var uniform in _renderUniforms) if (_resources.IsAlive(uniform)) _resources.Destroy(uniform);
        if (_resources.IsAlive(_quad)) _resources.Destroy(_quad);
        foreach (var buffer in _state) if (_resources.IsAlive(buffer)) _resources.Destroy(buffer);
        Invalidated = null;
    }

    private readonly record struct EmitterSnapshot(
        Vector2 Position, Vector2 Acceleration, float MinimumLifetime, float MaximumLifetime,
        float MinimumSpeed, float MaximumSpeed, float MinimumSize, float MaximumSize,
        float SpawnSpreadRadians, float SpawnDirectionRadians, float WarmupWindowSeconds,
        float LinearDrag, float RadialAcceleration, float TangentialAcceleration,
        ColorRgba2D StartColor, ColorRgba2D EndColor);

    private static Vector4 ToVector(ColorRgba2D color) => new(color.R, color.G, color.B, color.A);
    private static float Hash01(uint value)
    {
        value ^= value >> 16;
        value *= 0x7feb352du;
        value ^= value >> 15;
        value *= 0x846ca68bu;
        value ^= value >> 16;
        return (value & 0x00ffffffu) / 16777216f;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct QuadVertex(float x, float y)
    {
        public readonly float X = x;
        public readonly float Y = y;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private readonly struct ParticleState
    {
        public const int Stride = 48;
        public ParticleState(Vector2 position, Vector2 velocity, float age, float lifetime, float size, float seed, Vector4 color)
        {
            Position = position; Velocity = velocity; Age = age; Lifetime = lifetime; Size = size; Seed = seed; Color = color;
        }
        public readonly Vector2 Position;
        public readonly Vector2 Velocity;
        public readonly float Age;
        public readonly float Lifetime;
        public readonly float Size;
        public readonly float Seed;
        public readonly Vector4 Color;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct SimulationUniform(Vector4 step, Vector4 emitter, Vector4 motion, Vector4 shape, Vector4 dynamics, Vector4 start, Vector4 end)
    {
        public Vector4 Step = step;
        public Vector4 Emitter = emitter;
        public Vector4 Motion = motion;
        public Vector4 Shape = shape;
        public Vector4 Dynamics = dynamics;
        public Vector4 Start = start;
        public Vector4 End = end;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct RenderUniform(Vector4 x, Vector4 y)
    {
        public Vector4 X = x;
        public Vector4 Y = y;
    }

    private const string SimulationVertexShader = @"#version 300 es
precision highp float;
layout(location=0) in vec2 aPosition; layout(location=1) in vec2 aVelocity; layout(location=2) in float aAge;
layout(location=3) in float aLifetime; layout(location=4) in float aSize; layout(location=5) in float aSeed; layout(location=6) in vec4 aColor;
layout(std140) uniform ParticleSimulation { vec4 uStep; vec4 uEmitter; vec4 uMotion; vec4 uShape; vec4 uDynamics; vec4 uStart; vec4 uEnd; };
out vec2 tfPosition; out vec2 tfVelocity; out float tfAge; out float tfLifetime; out float tfSize; out float tfSeed; out vec4 tfColor;
float hash(float n){ return fract(sin(n*91.3458+17.123)*47453.5453); }
void main(){
 float dt=uStep.x; float age=aAge+dt; float life=aLifetime; vec2 p=aPosition; vec2 v=aVelocity; float size=aSize; float seed=aSeed;
 if(age>=life || (aAge<0.0 && age>=0.0)){
   float h0=hash(seed+uStep.y); float h1=hash(seed*7.31+uStep.y*.13); life=mix(uEmitter.z,uEmitter.w,h0); age=0.0;
   float angle=uShape.z+(h1-.5)*uShape.w; float speed=mix(uMotion.x,uMotion.y,hash(seed*3.17+uStep.y));
   p=uEmitter.xy; v=vec2(cos(angle),sin(angle))*speed; size=mix(uShape.x,uShape.y,hash(seed*5.73));
 } else if(age>=0.0){
   vec2 radial=p-uEmitter.xy; float rl=length(radial); vec2 rn=rl>.0001?radial/rl:vec2(0.0); vec2 tangent=vec2(-rn.y,rn.x);
   v+=(uMotion.zw+rn*uDynamics.y+tangent*uDynamics.z)*dt; v*=1.0/(1.0+uDynamics.x*dt); p+=v*dt;
 }
 float t=age<0.0?0.0:clamp(age/max(life,.0001),0.0,1.0);
 tfPosition=p; tfVelocity=v; tfAge=age; tfLifetime=life; tfSize=size; tfSeed=seed; tfColor=age<0.0?vec4(0.0):mix(uStart,uEnd,t);
 gl_Position=vec4(0.0);
}";

    private const string SimulationFragmentShader = @"#version 300 es
precision highp float; out vec4 outColor; void main(){ outColor=vec4(0.0); }";

    private const string RenderVertexShader = @"#version 300 es
precision highp float;
layout(location=0) in vec2 aCorner; layout(location=1) in vec2 iPosition; layout(location=2) in vec2 iVelocity;
layout(location=3) in float iAge; layout(location=4) in float iLifetime; layout(location=5) in float iSize;
layout(location=6) in float iSeed; layout(location=7) in vec4 iColor;
layout(std140) uniform ParticleRender { vec4 uX; vec4 uY; }; out vec2 vLocal; out vec4 vColor;
void main(){
 if(iAge<0.0 || iAge>=iLifetime || iColor.a<=0.0001){ gl_Position=vec4(2.0,2.0,0.0,1.0); vLocal=vec2(2.0); vColor=vec4(0.0); return; }
 vec2 world=iPosition+aCorner*iSize; vec3 p=vec3(world,1.0); gl_Position=vec4(dot(p,uX.xyz),dot(p,uY.xyz),0.0,1.0); vLocal=aCorner; vColor=iColor;
}";

    private const string RenderFragmentShader = @"#version 300 es
precision highp float; in vec2 vLocal; in vec4 vColor; out vec4 outColor;
void main(){ float d=length(vLocal)*2.0; float a=(1.0-smoothstep(.72,1.0,d))*vColor.a; outColor=vec4(vColor.rgb*a,a); }";
}
