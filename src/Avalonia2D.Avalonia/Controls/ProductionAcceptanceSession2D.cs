using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Diagnostics;
using Avalonia2D.Scene.Input;

namespace Avalonia2D.Avalonia.Controls;

/// <summary>
/// Attaches a production recorder to a live GpuSurfaceControl2D. It does not manufacture pass/fail evidence:
/// completion requires the requested number of real presented frames and the caller explicitly reports runtime/recovery status.
/// </summary>
public sealed class ProductionAcceptanceSession2D : IDisposable
{
    private readonly GpuSurfaceControl2D _surface;
    private readonly ProductionFrameRecorder2D _recorder;
    private long _lastSimulationAllocatedBytesTotal;
    private double _lastSimulationStepMillisecondsTotal;
    private Exception? _runtimeFault;
    private int _lifecycleEventCount;
    private int _lastPixelWidth = -1;
    private int _lastPixelHeight = -1;
    private long _lastInputSequence = long.MinValue;
    private bool _disposed;

    public ProductionAcceptanceSession2D(
        GpuSurfaceControl2D surface,
        ProductionWorkload2D workload,
        int targetFramesPerSecond,
        ProductionAcceptanceScenario2D scenario = ProductionAcceptanceScenario2D.SteadyState,
        int warmupFrames = 120,
        int captureFrames = 600)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        _recorder = new ProductionFrameRecorder2D(workload, targetFramesPerSecond, scenario, warmupFrames, captureFrames);
        _surface.TargetFramesPerSecond = targetFramesPerSecond;
        _surface.ResetFramePacingStatistics();
        _lastSimulationAllocatedBytesTotal = _surface.Simulation.ManagedAllocatedBytesTotal;
        _lastSimulationStepMillisecondsTotal = _surface.Simulation.TotalStepMilliseconds;
        _surface.FrameRendered += OnFrameRendered;
        _surface.RuntimeFaulted += OnRuntimeFaulted;
    }

    public ProductionWorkload2D Workload => _recorder.Workload;
    public ProductionAcceptanceScenario2D Scenario => _recorder.Scenario;
    public int TargetFramesPerSecond => _recorder.TargetFramesPerSecond;
    public int CapturedFrames => _recorder.CapturedFrames;
    public int RemainingFrames => _recorder.RemainingFrames;
    public bool IsComplete => _recorder.IsComplete;
    public int LifecycleEventCount => Volatile.Read(ref _lifecycleEventCount);
    public Exception? RuntimeFault => Volatile.Read(ref _runtimeFault);

    /// <summary>Marks one or more externally executed lifecycle actions, such as hot reload or visibility transitions.</summary>
    public void MarkLifecycleEvent(int count = 1)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        Interlocked.Add(ref _lifecycleEventCount, count);
    }

    public ProductionRunEvidence2D BuildEvidence(string engineVersion, bool completedWithoutRuntimeFault, bool requiredRecoveryObserved = false)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var capabilities = _surface.DeviceCapabilities;
        var backend = capabilities?.Backend.ToString() ?? _surface.ActiveBackend?.ToString() ?? "Unknown";
        var device = capabilities is { } resolved
            ? $"{resolved.AdapterName} | {resolved.ApiVersion}"
            : "Presenter capabilities unavailable";
        var pacing = _surface.FramePacingStatistics;
        return _recorder.BuildEvidence(
            engineVersion,
            OperatingSystem.IsBrowser() ? "Browser" : Environment.OSVersion.ToString(),
            backend,
            device,
            _surface.Surface.Resources.CaptureStatistics(),
            new ProductionFramePacingObservation2D(
                pacing.RequestedFrames,
                pacing.SkippedDeadlines,
                pacing.MaximumLatenessMilliseconds,
                pacing.AveragePresentationJitterMilliseconds,
                pacing.MaximumPresentationJitterMilliseconds),
            completedWithoutRuntimeFault && _runtimeFault is null,
            requiredRecoveryObserved || (Scenario == ProductionAcceptanceScenario2D.ContextLossRestore && _recorder.ContextGenerationChanges > 0),
            ResolveLifecycleEventCount());
    }

    public void WriteEvidence(Stream destination, string engineVersion, bool completedWithoutRuntimeFault, bool requiredRecoveryObserved = false, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var evidence = BuildEvidence(engineVersion, completedWithoutRuntimeFault, requiredRecoveryObserved);
        System.Text.Json.JsonSerializer.Serialize(destination, evidence,
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = indented,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            });
    }

    public void WriteDiagnosticBundle(
        Stream destination,
        string engineVersion,
        RecentEngineLogSink2D recentLogs,
        bool completedWithoutRuntimeFault,
        bool requiredRecoveryObserved = false,
        Exception? exception = null)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(recentLogs);
        var evidence = BuildEvidence(engineVersion, completedWithoutRuntimeFault, requiredRecoveryObserved);
        var options = new System.Text.Json.JsonSerializerOptions
        {
            NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
        };
        var bundle = new EngineDiagnosticBundle2D()
            .AddLogs(recentLogs.Snapshot())
            .AddSection("production-evidence", System.Text.Json.JsonSerializer.Serialize(evidence, options))
            .AddSection("rhi-resources", System.Text.Json.JsonSerializer.Serialize(_surface.Surface.Resources.CaptureStatistics(), options))
            .AddSection("frame-pacing", System.Text.Json.JsonSerializer.Serialize(_surface.FramePacingStatistics, options))
            .AddSection("device-capabilities", System.Text.Json.JsonSerializer.Serialize(_surface.DeviceCapabilities, options));
        if (exception is not null) bundle.AddException(exception);
        else if (_runtimeFault is not null) bundle.AddException(_runtimeFault);
        bundle.Write(destination, engineVersion);
    }

    private void OnFrameRendered(object? sender, FrameRenderedEventArgs2D e)
    {
        ObserveScenarioSignals(e.Statistics);
        var simulationAllocatedTotal = _surface.Simulation.ManagedAllocatedBytesTotal;
        var simulationAllocatedDelta = Math.Max(0L, simulationAllocatedTotal - _lastSimulationAllocatedBytesTotal);
        _lastSimulationAllocatedBytesTotal = simulationAllocatedTotal;
        var simulationMillisecondsTotal = _surface.Simulation.TotalStepMilliseconds;
        var simulationMillisecondsDelta = Math.Max(0d, simulationMillisecondsTotal - _lastSimulationStepMillisecondsTotal);
        _lastSimulationStepMillisecondsTotal = simulationMillisecondsTotal;
        var contextIdentity = ((long)_surface.PresenterGeneration << 32) | (uint)e.Statistics.ContextGeneration;
        _recorder.Record(
            e.Statistics,
            checked(e.Statistics.ManagedAllocatedBytes + simulationAllocatedDelta),
            simulationMillisecondsDelta,
            contextIdentity);
    }

    private int ResolveLifecycleEventCount()
    {
        var observed = Volatile.Read(ref _lifecycleEventCount);
        if (Scenario == ProductionAcceptanceScenario2D.ContextLossRestore)
            observed = Math.Max(observed, _recorder.ContextGenerationChanges);
        return observed;
    }

    private void ObserveScenarioSignals(in RenderFrameStatistics2D frame)
    {
        if (Scenario == ProductionAcceptanceScenario2D.Resize)
        {
            if (_lastPixelWidth > 0 && _lastPixelHeight > 0 &&
                (frame.PixelWidth != _lastPixelWidth || frame.PixelHeight != _lastPixelHeight))
                Interlocked.Increment(ref _lifecycleEventCount);
            _lastPixelWidth = frame.PixelWidth;
            _lastPixelHeight = frame.PixelHeight;
        }

        if (Scenario != ProductionAcceptanceScenario2D.InputStress) return;
        var input = _surface.InputSnapshot;
        if (input.Sequence == _lastInputSequence) return;
        _lastInputSequence = input.Sequence;
        var events = (input.KeysPressedMask != 0 ? 1 : 0) + (input.KeysReleasedMask != 0 ? 1 : 0);
        for (var index = 0; index < input.Pointers.Count; index++)
        {
            var pointer = input.Pointers[index];
            if (pointer.LogicalDelta != default) events++;
            if (pointer.Pressed != PointerButtons2D.None) events++;
            if (pointer.Released != PointerButtons2D.None) events++;
            if (Math.Abs(pointer.WheelDelta) > float.Epsilon) events++;
        }
        if (events > 0) Interlocked.Add(ref _lifecycleEventCount, events);
    }

    private void OnRuntimeFaulted(object? sender, GpuSurfaceRuntimeFaultedEventArgs2D e)
        => Interlocked.CompareExchange(ref _runtimeFault, e.Exception, null);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _surface.FrameRendered -= OnFrameRendered;
        _surface.RuntimeFaulted -= OnRuntimeFaulted;
    }
}
