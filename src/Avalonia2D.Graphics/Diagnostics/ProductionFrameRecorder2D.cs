using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics.Diagnostics;

/// <summary>
/// Allocation-bounded collector for one production acceptance run. Warmup frames are discarded; capture frames are
/// retained only in FrameProfiler2D's bounded ring. The caller supplies platform pacing and final registry residency.
/// </summary>
public sealed class ProductionFrameRecorder2D
{
    private readonly FrameProfiler2D _frames;
    private readonly int _warmupFrames;
    private readonly int _captureFrames;
    private int _seenFrames;
    private long _uploadedBytes;
    private long _transportBytes;
    private double _transportBuildMilliseconds;
    private double _transportExecuteMilliseconds;
    private long _renderPasses;
    private long _resourceChanges;
    private long _pipelineBinds;
    private long _bindGroupBinds;
    private long _maxUploadedBytes;
    private long _maxTransportBytes;
    private int _contextGenerationChanges;
    private long _lastContextIdentity = long.MinValue;

    public ProductionFrameRecorder2D(
        ProductionWorkload2D workload,
        int targetFramesPerSecond,
        ProductionAcceptanceScenario2D scenario = ProductionAcceptanceScenario2D.SteadyState,
        int warmupFrames = 120,
        int captureFrames = 600)
    {
        ProductionRefreshRates2D.Validate(targetFramesPerSecond);
        if (warmupFrames < 0 || warmupFrames > 100_000) throw new ArgumentOutOfRangeException(nameof(warmupFrames));
        if (captureFrames < 60 || captureFrames > 100_000) throw new ArgumentOutOfRangeException(nameof(captureFrames));
        Workload = workload;
        TargetFramesPerSecond = targetFramesPerSecond;
        Scenario = scenario;
        _warmupFrames = warmupFrames;
        _captureFrames = captureFrames;
        _frames = new FrameProfiler2D(captureFrames);
    }

    public ProductionWorkload2D Workload { get; }
    public int TargetFramesPerSecond { get; }
    public ProductionAcceptanceScenario2D Scenario { get; }
    public int WarmupFrames => _warmupFrames;
    public int CapturedFrames => _frames.Count;
    public int RemainingFrames => Math.Max(0, _warmupFrames + _captureFrames - _seenFrames);
    public bool IsComplete => _frames.Count >= _captureFrames;
    public int ContextGenerationChanges => _contextGenerationChanges;

    public void Record(in RenderFrameStatistics2D frame, long managedAllocatedBytes, double simulationMilliseconds = 0d, long contextIdentity = long.MinValue)
    {
        if (managedAllocatedBytes < 0) throw new ArgumentOutOfRangeException(nameof(managedAllocatedBytes));
        if (!double.IsFinite(simulationMilliseconds) || simulationMilliseconds < 0d) throw new ArgumentOutOfRangeException(nameof(simulationMilliseconds));
        if (IsComplete) return;
        _seenFrames++;
        var resolvedContextIdentity = contextIdentity == long.MinValue ? frame.ContextGeneration : contextIdentity;
        if (_seenFrames <= _warmupFrames)
        {
            _lastContextIdentity = resolvedContextIdentity;
            return;
        }

        if (_lastContextIdentity != long.MinValue && resolvedContextIdentity != _lastContextIdentity) _contextGenerationChanges++;
        _lastContextIdentity = resolvedContextIdentity;
        var rhi = frame.Rhi;
        _uploadedBytes = checked(_uploadedBytes + rhi.UploadedBytes);
        _transportBytes = checked(_transportBytes + rhi.TransportBytes);
        _transportBuildMilliseconds += rhi.TransportBuildMilliseconds;
        _transportExecuteMilliseconds += rhi.TransportExecuteMilliseconds;
        _renderPasses += rhi.RenderPassCount;
        _resourceChanges += rhi.ResourceChangeCount;
        _pipelineBinds += rhi.PipelineBindCount;
        _bindGroupBinds += rhi.BindGroupBindCount;
        _maxUploadedBytes = Math.Max(_maxUploadedBytes, rhi.UploadedBytes);
        _maxTransportBytes = Math.Max(_maxTransportBytes, rhi.TransportBytes);

        _frames.Add(new FrameProfileSample2D(
            frame.FrameNumber,
            frame.BackendMilliseconds + simulationMilliseconds,
            rhi.GpuMilliseconds,
            managedAllocatedBytes,
            rhi.DrawCallCount,
            rhi.CommandCount,
            DateTimeOffset.UtcNow.UtcDateTime.Ticks,
            new FrameCpuBreakdown2D(
                frame.RecordMilliseconds,
                frame.SubmitMilliseconds,
                0d, 0d, 0d, 0d, 0d,
                rhi.RegistryDeltaMilliseconds,
                rhi.BackendPrepareMilliseconds,
                rhi.BackendExecuteMilliseconds,
                simulationMilliseconds)));
    }

    public ProductionRunEvidence2D BuildEvidence(
        string engineVersion,
        string platform,
        string backend,
        string device,
        in RhiResourceRegistrySnapshot2D resources,
        in ProductionFramePacingObservation2D framePacing,
        bool completedWithoutRuntimeFault,
        bool requiredRecoveryObserved = false,
        int lifecycleEventCount = 0)
    {
        if (!IsComplete) throw new InvalidOperationException($"Production capture is incomplete: {_frames.Count}/{_captureFrames} measured frames.");
        var count = _frames.Count;
        var pipeline = new ProductionPipelineTelemetry2D(
            _uploadedBytes,
            _transportBytes,
            _transportBuildMilliseconds / count,
            _transportExecuteMilliseconds / count,
            checked((int)(_renderPasses / count)),
            checked((int)(_resourceChanges / count)),
            checked((int)(_pipelineBinds / count)),
            checked((int)(_bindGroupBinds / count)),
            _maxUploadedBytes,
            _maxTransportBytes,
            _contextGenerationChanges);
        return new ProductionRunEvidence2D
        {
            EngineVersion = engineVersion,
            Platform = platform,
            Backend = backend,
            Device = device,
            Workload = Workload,
            Scenario = Scenario,
            TargetFramesPerSecond = TargetFramesPerSecond,
            Observation = new ProductionPerformanceObservation2D(
                _frames.Summarize(),
                resources.RetainedCpuBytes + resources.BootstrapCpuBytes + resources.StagingAllocatedBytes,
                resources.LogicalGpuBytes,
                framePacing),
            Pipeline = pipeline,
            CapturedFrames = count,
            WarmupFrames = _warmupFrames,
            CompletedWithoutRuntimeFault = completedWithoutRuntimeFault,
            RequiredRecoveryObserved = requiredRecoveryObserved,
            LifecycleEventCount = lifecycleEventCount
        };
    }
}
