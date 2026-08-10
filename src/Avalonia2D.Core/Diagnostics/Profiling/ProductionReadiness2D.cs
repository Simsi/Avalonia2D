namespace Avalonia2D.Core.Diagnostics.Profiling;

/// <summary>Canonical workloads used by the 1.0 release-candidate performance matrix.</summary>
public enum ProductionWorkload2D : byte
{
    Sprites10K = 1,
    Sprites100K = 2,
    Sprites1M = 3,
    MassiveTilemap = 4,
    Text = 5,
    Physics = 6,
    Lighting = 7,
    Particles = 8
}

/// <summary>
/// Frame-pacing counters detached from any UI toolkit. RequestedFrames must describe the same
/// observation interval as SkippedDeadlines. A zero-request sample is considered unmeasured.
/// </summary>
public readonly record struct ProductionFramePacingObservation2D(
    long RequestedFrames,
    long SkippedDeadlines,
    double MaximumLatenessMilliseconds,
    double AveragePresentationJitterMilliseconds = 0d,
    double MaximumPresentationJitterMilliseconds = 0d)
{
    public double SkippedDeadlineRatio => RequestedFrames <= 0
        ? double.NaN
        : SkippedDeadlines / (double)RequestedFrames;
}

/// <summary>All primitive observations required by a production performance gate.</summary>
public readonly record struct ProductionPerformanceObservation2D(
    FrameProfileSummary2D Frames,
    long CpuResidentBytes,
    long LogicalGpuBytes,
    ProductionFramePacingObservation2D FramePacing);

/// <summary>
/// A named release target. These values are acceptance targets, not claimed measurements: a target
/// only passes after real frame samples, GPU timer samples (when bounded), memory counters and frame-pacing
/// samples have all been supplied by the platform under test.
/// </summary>
public readonly record struct ProductionPerformanceBudget2D(
    ProductionWorkload2D Workload,
    PerformanceBudget2D FrameBudget,
    long MaximumCpuResidentBytes,
    long MaximumLogicalGpuBytes,
    double MaximumSkippedDeadlineRatio,
    double MaximumLatenessMilliseconds,
    double MaximumPresentationJitterMilliseconds = double.PositiveInfinity)
{
    public ProductionPerformanceBudgetResult2D Evaluate(in ProductionPerformanceObservation2D observation)
    {
        if (MaximumCpuResidentBytes < 0 || MaximumLogicalGpuBytes < 0)
            throw new InvalidOperationException("Production memory budgets cannot be negative.");
        if (!double.IsFinite(MaximumSkippedDeadlineRatio) || MaximumSkippedDeadlineRatio < 0d || MaximumSkippedDeadlineRatio > 1d)
            throw new InvalidOperationException("MaximumSkippedDeadlineRatio must be finite and in [0, 1].");
        if (!double.IsFinite(MaximumLatenessMilliseconds) || MaximumLatenessMilliseconds < 0d)
            throw new InvalidOperationException("MaximumLatenessMilliseconds must be finite and non-negative.");
        if (double.IsNaN(MaximumPresentationJitterMilliseconds) || MaximumPresentationJitterMilliseconds < 0d)
            throw new InvalidOperationException("MaximumPresentationJitterMilliseconds must be non-negative.");

        var frame = FrameBudget.Evaluate(observation.Frames);
        var cpuMemory = observation.CpuResidentBytes >= 0 && observation.CpuResidentBytes <= MaximumCpuResidentBytes;
        var gpuMemory = observation.LogicalGpuBytes >= 0 && observation.LogicalGpuBytes <= MaximumLogicalGpuBytes;
        var pacingMeasured = observation.FramePacing.RequestedFrames > 0 && observation.FramePacing.SkippedDeadlines >= 0;
        var pacing = pacingMeasured && observation.FramePacing.SkippedDeadlineRatio <= MaximumSkippedDeadlineRatio &&
                     observation.FramePacing.MaximumLatenessMilliseconds >= 0d &&
                     double.IsFinite(observation.FramePacing.MaximumLatenessMilliseconds) &&
                     observation.FramePacing.MaximumLatenessMilliseconds <= MaximumLatenessMilliseconds &&
                     double.IsFinite(observation.FramePacing.AveragePresentationJitterMilliseconds) &&
                     observation.FramePacing.AveragePresentationJitterMilliseconds >= 0d &&
                     double.IsFinite(observation.FramePacing.MaximumPresentationJitterMilliseconds) &&
                     observation.FramePacing.MaximumPresentationJitterMilliseconds >= 0d &&
                     observation.FramePacing.MaximumPresentationJitterMilliseconds <= MaximumPresentationJitterMilliseconds;
        return new ProductionPerformanceBudgetResult2D(
            Workload,
            frame.Passed && cpuMemory && gpuMemory && pacing,
            frame,
            cpuMemory,
            gpuMemory,
            pacing,
            observation);
    }
}

public readonly record struct ProductionPerformanceBudgetResult2D(
    ProductionWorkload2D Workload,
    bool Passed,
    PerformanceBudgetResult2D Frame,
    bool CpuMemoryPassed,
    bool GpuMemoryPassed,
    bool FramePacingPassed,
    ProductionPerformanceObservation2D Observation);

/// <summary>
/// Default 60 Hz release targets. They deliberately keep GPU timing bounded for GPU-heavy workloads,
/// so an unavailable GPU timer never turns a hardware acceptance run into a false pass.
/// Projects targeting other refresh rates can copy/replace these immutable values.
/// </summary>
public static class ProductionPerformanceProfiles2D
{
    private const long MiB = 1024L * 1024L;

    private static readonly ProductionPerformanceBudget2D[] s_profiles =
    [
        Profile(ProductionWorkload2D.Sprites10K, 2.0, 3.0, 5.0, 2.5, 4.0, 6.0, 0, 48, 384, 192 * MiB, 192 * MiB),
        Profile(ProductionWorkload2D.Sprites100K, 3.5, 5.5, 8.0, 4.5, 7.0, 10.0, 0, 96, 768, 384 * MiB, 384 * MiB),
        Profile(ProductionWorkload2D.Sprites1M, 6.5, 9.0, 13.0, 7.5, 11.0, 15.5, 4096, 192, 1536, 768 * MiB, 768 * MiB),
        Profile(ProductionWorkload2D.MassiveTilemap, 3.5, 5.5, 8.0, 4.0, 6.5, 9.0, 1024, 128, 1024, 512 * MiB, 512 * MiB),
        Profile(ProductionWorkload2D.Text, 4.0, 6.0, 9.0, 4.0, 6.5, 9.0, 2048, 128, 1024, 384 * MiB, 384 * MiB),
        Profile(ProductionWorkload2D.Physics, 5.0, 7.5, 11.0, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, 2048, 64, 1024, 512 * MiB, 256 * MiB),
        Profile(ProductionWorkload2D.Lighting, 3.5, 5.5, 8.0, 5.0, 8.0, 12.0, 1024, 128, 1024, 384 * MiB, 512 * MiB),
        Profile(ProductionWorkload2D.Particles, 3.0, 5.0, 7.5, 4.5, 7.0, 10.5, 1024, 96, 768, 256 * MiB, 512 * MiB)
    ];

    public static ReadOnlySpan<ProductionPerformanceBudget2D> All => s_profiles;

    public static ProductionPerformanceBudget2D Get(ProductionWorkload2D workload)
    {
        foreach (ref readonly var profile in s_profiles.AsSpan())
            if (profile.Workload == workload) return profile;
        throw new ArgumentOutOfRangeException(nameof(workload));
    }

    public static ProductionPerformanceBudget2D Get(ProductionWorkload2D workload, int targetFramesPerSecond)
    {
        ProductionRefreshRates2D.Validate(targetFramesPerSecond);
        var baseline = Get(workload);
        if (targetFramesPerSecond == 60) return baseline;
        var scale = 60d / targetFramesPerSecond;
        static double Scale(double value, double scale) => double.IsFinite(value) ? value * scale : value;
        var frame = baseline.FrameBudget;
        return baseline with
        {
            FrameBudget = frame with
            {
                CpuP50Milliseconds = Scale(frame.CpuP50Milliseconds, scale),
                CpuP95Milliseconds = Scale(frame.CpuP95Milliseconds, scale),
                CpuP99Milliseconds = Scale(frame.CpuP99Milliseconds, scale),
                GpuP50Milliseconds = Scale(frame.GpuP50Milliseconds, scale),
                GpuP95Milliseconds = Scale(frame.GpuP95Milliseconds, scale),
                GpuP99Milliseconds = Scale(frame.GpuP99Milliseconds, scale)
            },
            MaximumLatenessMilliseconds = Math.Min(baseline.MaximumLatenessMilliseconds, (1000d / targetFramesPerSecond) * 0.5d),
            MaximumPresentationJitterMilliseconds = Math.Min(baseline.MaximumPresentationJitterMilliseconds, (1000d / targetFramesPerSecond) * 0.5d)
        };
    }

    private static ProductionPerformanceBudget2D Profile(
        ProductionWorkload2D workload,
        double cpuP50, double cpuP95, double cpuP99,
        double gpuP50, double gpuP95, double gpuP99,
        long allocations, int draws, int commands,
        long cpuBytes, long gpuBytes)
        => new(
            workload,
            new PerformanceBudget2D(cpuP50, cpuP95, cpuP99, gpuP50, gpuP95, gpuP99, allocations, draws, commands),
            cpuBytes,
            gpuBytes,
            MaximumSkippedDeadlineRatio: 0.005,
            MaximumLatenessMilliseconds: 8.0,
            MaximumPresentationJitterMilliseconds: 8.0);
}

/// <summary>
/// Machine-readable release-candidate evidence for one target platform/device run. The report owns
/// an immutable copy of the supplied budget results and can be attached to a diagnostic bundle or CI artifact.
/// </summary>
public sealed class ProductionReadinessReport2D
{
    private readonly ProductionPerformanceBudgetResult2D[] _results;

    public ProductionReadinessReport2D(
        string engineVersion,
        string platform,
        string backend,
        string device,
        IEnumerable<ProductionPerformanceBudgetResult2D> results,
        DateTimeOffset? capturedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(engineVersion)) throw new ArgumentException("Engine version is required.", nameof(engineVersion));
        if (string.IsNullOrWhiteSpace(platform)) throw new ArgumentException("Platform is required.", nameof(platform));
        if (string.IsNullOrWhiteSpace(backend)) throw new ArgumentException("Backend is required.", nameof(backend));
        ArgumentNullException.ThrowIfNull(results);
        EngineVersion = engineVersion;
        Platform = platform;
        Backend = backend;
        Device = device ?? string.Empty;
        CapturedAtUtc = capturedAtUtc ?? DateTimeOffset.UtcNow;
        _results = results.ToArray();
        if (_results.Length == 0) throw new ArgumentException("At least one production readiness result is required.", nameof(results));
    }

    public string EngineVersion { get; }
    public string Platform { get; }
    public string Backend { get; }
    public string Device { get; }
    public DateTimeOffset CapturedAtUtc { get; }
    public IReadOnlyList<ProductionPerformanceBudgetResult2D> Results => _results;
    public bool Passed => _results.All(static result => result.Passed);

    public void WriteJson(Stream destination, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        System.Text.Json.JsonSerializer.Serialize(destination, this, new System.Text.Json.JsonSerializerOptions { WriteIndented = indented, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals });
    }
}

/// <summary>Refresh-rate targets that must be exercised before an Avalonia2D 1.0 RC is accepted.</summary>
public static class ProductionRefreshRates2D
{
    private static readonly int[] s_required = [60, 120, 144, 165, 240];
    public static ReadOnlySpan<int> Required => s_required;

    public static void Validate(int framesPerSecond)
    {
        if (Array.IndexOf(s_required, framesPerSecond) < 0)
            throw new ArgumentOutOfRangeException(nameof(framesPerSecond), "Production acceptance refresh rate must be one of 60, 120, 144, 165 or 240 Hz.");
    }
}

/// <summary>Non-steady-state acceptance scenarios that catch lifecycle regressions hidden by FPS-only tests.</summary>
public enum ProductionAcceptanceScenario2D : byte
{
    SteadyState = 0,
    Resize = 1,
    ContextLossRestore = 2,
    HotReload = 3,
    VisibilitySuspendResume = 4,
    LongSoak = 5,
    InputStress = 6
}

/// <summary>Transport/render counters accompanying one measured frame interval.</summary>
public readonly record struct ProductionPipelineTelemetry2D(
    long UploadedBytesTotal,
    long TransportBytesTotal,
    double TransportBuildMillisecondsAverage,
    double TransportExecuteMillisecondsAverage,
    int RenderPassesAverage,
    int ResourceChangesAverage,
    int PipelineBindsAverage,
    int BindGroupBindsAverage,
    long MaximumUploadedBytesPerFrame,
    long MaximumTransportBytesPerFrame,
    int ContextGenerationChanges);

/// <summary>
/// Machine-readable evidence from one real runtime run. Passed is intentionally not serialized as a mutable claim;
/// it is recomputed from the current acceptance policy.
/// </summary>
public sealed record ProductionRunEvidence2D
{
    public required string EngineVersion { get; init; }
    public required string Platform { get; init; }
    public required string Backend { get; init; }
    public required string Device { get; init; }
    public required ProductionWorkload2D Workload { get; init; }
    public required ProductionAcceptanceScenario2D Scenario { get; init; }
    public required int TargetFramesPerSecond { get; init; }
    public required ProductionPerformanceObservation2D Observation { get; init; }
    public required ProductionPipelineTelemetry2D Pipeline { get; init; }
    public required int CapturedFrames { get; init; }
    public required int WarmupFrames { get; init; }
    public bool CompletedWithoutRuntimeFault { get; init; }
    public bool RequiredRecoveryObserved { get; init; }
    /// <summary>Observed scenario-specific lifecycle/input events. Steady-state runs do not require this counter.</summary>
    public int LifecycleEventCount { get; init; }
    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    public ProductionPerformanceBudgetResult2D EvaluatePerformance()
        => ProductionPerformanceProfiles2D.Get(Workload, TargetFramesPerSecond).Evaluate(Observation);

    public bool Passed
    {
        get
        {
            if (!CompletedWithoutRuntimeFault || CapturedFrames <= 0) return false;
            if (Scenario != ProductionAcceptanceScenario2D.SteadyState)
            {
                return Scenario switch
                {
                    ProductionAcceptanceScenario2D.Resize => LifecycleEventCount > 0,
                    ProductionAcceptanceScenario2D.ContextLossRestore =>
                        LifecycleEventCount > 0 && RequiredRecoveryObserved && Pipeline.ContextGenerationChanges > 0,
                    ProductionAcceptanceScenario2D.HotReload => LifecycleEventCount > 0,
                    ProductionAcceptanceScenario2D.VisibilitySuspendResume => LifecycleEventCount >= 2,
                    ProductionAcceptanceScenario2D.LongSoak => CapturedFrames >= 36_000,
                    ProductionAcceptanceScenario2D.InputStress => LifecycleEventCount >= 100,
                    _ => false
                };
            }
            var budgetProfile = ProductionPerformanceProfiles2D.Get(Workload, TargetFramesPerSecond);
            var budget = budgetProfile.Evaluate(Observation);
            if (!budget.Passed) return false;
            // Browser/WebGL acceptance must include transport evidence. A run with a zero-byte packet stream
            // is not evidence for the production interop path, even if its frame timings look healthy.
            if (Platform.Contains("Browser", StringComparison.OrdinalIgnoreCase) &&
                Backend.Contains("WebGl", StringComparison.OrdinalIgnoreCase))
            {
                if (Pipeline.TransportBytesTotal <= 0 || Pipeline.MaximumTransportBytesPerFrame <= 0 ||
                    !double.IsFinite(Pipeline.TransportBuildMillisecondsAverage) || Pipeline.TransportBuildMillisecondsAverage < 0d ||
                    !double.IsFinite(Pipeline.TransportExecuteMillisecondsAverage) || Pipeline.TransportExecuteMillisecondsAverage < 0d)
                    return false;
            }
            // A bounded GPU budget requires timing coverage for every captured frame. Partial timer coverage
            // cannot be used to make a release build look faster by dropping slow/invalid samples.
            var requiresGpu = double.IsFinite(budgetProfile.FrameBudget.GpuP95Milliseconds);
            return !requiresGpu || budget.Frame.Summary.GpuSampleCount == CapturedFrames;
        }
    }
}

/// <summary>Strict matrix evaluator. Missing workload/rate/scenario evidence is a failure, never an implicit skip.</summary>
public sealed class ProductionAcceptanceMatrixReport2D
{
    private readonly ProductionRunEvidence2D[] _runs;
    private readonly string[] _missing;

    public ProductionAcceptanceMatrixReport2D(IEnumerable<ProductionRunEvidence2D> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        _runs = runs.ToArray();
        _missing = FindMissing(_runs);
    }

    public IReadOnlyList<ProductionRunEvidence2D> Runs => _runs;
    public IReadOnlyList<string> MissingRequirements => _missing;
    public bool Passed => _missing.Length == 0 && _runs.All(static run => run.Passed);

    public void WriteJson(Stream destination, bool indented = true)
    {
        ArgumentNullException.ThrowIfNull(destination);
        System.Text.Json.JsonSerializer.Serialize(destination, this,
            new System.Text.Json.JsonSerializerOptions
            {
                WriteIndented = indented,
                NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals
            });
    }

    private static string[] FindMissing(ReadOnlySpan<ProductionRunEvidence2D> runs)
    {
        var missing = new List<string>();
        var targets = new SortedDictionary<string, List<ProductionRunEvidence2D>>(StringComparer.Ordinal);
        var hasDesktopOpenGl = false;
        var hasBrowserWebGl = false;
        for (var index = 0; index < runs.Length; index++)
        {
            var run = runs[index];
            var target = $"{run.Platform}|{run.Backend}|{run.Device}";
            if (!targets.TryGetValue(target, out var targetRuns)) targets[target] = targetRuns = new List<ProductionRunEvidence2D>();
            targetRuns.Add(run);
            hasBrowserWebGl |= run.Platform.Contains("Browser", StringComparison.OrdinalIgnoreCase) && run.Backend.Contains("WebGl", StringComparison.OrdinalIgnoreCase);
            hasDesktopOpenGl |= !run.Platform.Contains("Browser", StringComparison.OrdinalIgnoreCase) && run.Backend.Contains("OpenGl", StringComparison.OrdinalIgnoreCase);
        }
        if (!hasDesktopOpenGl) missing.Add("required-target:Desktop/OpenGL");
        if (!hasBrowserWebGl) missing.Add("required-target:Browser/WebGL2");
        foreach (var target in targets)
        {
            var targetRuns = target.Value.ToArray();
            foreach (var workload in Enum.GetValues<ProductionWorkload2D>())
            {
                foreach (var rate in ProductionRefreshRates2D.Required)
                {
                    if (!Contains(targetRuns, workload, ProductionAcceptanceScenario2D.SteadyState, rate))
                        missing.Add($"{target.Key}:{workload}@{rate}Hz/SteadyState");
                }
            }
            foreach (var scenario in Enum.GetValues<ProductionAcceptanceScenario2D>())
            {
                if (scenario == ProductionAcceptanceScenario2D.SteadyState) continue;
                if (!ContainsAnyWorkload(targetRuns, scenario, 60)) missing.Add($"{target.Key}:AnyWorkload@60Hz/{scenario}");
            }
        }
        return missing.ToArray();
    }

    private static bool Contains(ReadOnlySpan<ProductionRunEvidence2D> runs, ProductionWorkload2D workload, ProductionAcceptanceScenario2D scenario, int rate)
    {
        for (var index = 0; index < runs.Length; index++)
            if (runs[index].Workload == workload && runs[index].Scenario == scenario && runs[index].TargetFramesPerSecond == rate) return true;
        return false;
    }

    private static bool ContainsAnyWorkload(ReadOnlySpan<ProductionRunEvidence2D> runs, ProductionAcceptanceScenario2D scenario, int rate)
    {
        for (var index = 0; index < runs.Length; index++)
            if (runs[index].Scenario == scenario && runs[index].TargetFramesPerSecond == rate) return true;
        return false;
    }
}
