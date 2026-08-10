namespace Avalonia2D.Core.Diagnostics.Profiling;

/// <summary>
/// CPU timing phases captured without changing the aggregate frame-budget semantics.
/// Values are zero when a frame source/backend does not expose that phase.
/// </summary>
public readonly record struct FrameCpuBreakdown2D(
    double RecordMilliseconds,
    double SubmitMilliseconds,
    double SnapshotApplyMilliseconds,
    double ViewPlanningMilliseconds,
    double SpatialQueryMilliseconds,
    double OrderingMilliseconds,
    double UploadPlanningMilliseconds,
    double RegistryDeltaMilliseconds,
    double BackendPrepareMilliseconds,
    double BackendExecuteMilliseconds,
    double SimulationMilliseconds);

public readonly record struct FrameProfileSample2D(
    long FrameNumber,
    double CpuMilliseconds,
    double GpuMilliseconds,
    long ManagedAllocatedBytes,
    int DrawCalls,
    int Commands,
    long TimestampUtcTicks,
    FrameCpuBreakdown2D CpuBreakdown = default);

public readonly record struct FrameProfileSummary2D(
    int SampleCount,
    double CpuAverageMilliseconds,
    double CpuP50Milliseconds,
    double CpuP95Milliseconds,
    double CpuP99Milliseconds,
    double GpuAverageMilliseconds,
    double GpuP50Milliseconds,
    double GpuP95Milliseconds,
    double GpuP99Milliseconds,
    long ManagedAllocatedBytesAverage,
    int DrawCallsAverage,
    int CommandsAverage,
    int GpuSampleCount);

/// <summary>Bounded allocation-stable frame history. Percentiles allocate only when explicitly requested.</summary>
public sealed class FrameProfiler2D
{
    private readonly object _gate = new();
    private readonly FrameProfileSample2D[] _samples;
    private int _write;
    private int _count;

    public FrameProfiler2D(int capacity = 600)
    {
        if (capacity is < 16 or > 100_000) throw new ArgumentOutOfRangeException(nameof(capacity));
        _samples = new FrameProfileSample2D[capacity];
    }

    public int Capacity => _samples.Length;
    public int Count { get { lock (_gate) return _count; } }

    public void Add(in FrameProfileSample2D sample)
    {
        if (sample.FrameNumber < 0) throw new ArgumentOutOfRangeException(nameof(sample), "Frame number cannot be negative.");
        if (!double.IsFinite(sample.CpuMilliseconds) || sample.CpuMilliseconds < 0d) throw new ArgumentOutOfRangeException(nameof(sample), "CPU frame time must be finite and non-negative.");
        if ((!double.IsFinite(sample.GpuMilliseconds) || sample.GpuMilliseconds < 0d) && sample.GpuMilliseconds != -1d) throw new ArgumentOutOfRangeException(nameof(sample), "GPU frame time must be non-negative or -1 when the GPU timer is unavailable.");
        if (sample.ManagedAllocatedBytes < 0 || sample.DrawCalls < 0 || sample.Commands < 0) throw new ArgumentOutOfRangeException(nameof(sample), "Frame counters cannot be negative.");
        lock (_gate)
        {
            _samples[_write] = sample;
            _write = (_write + 1) % _samples.Length;
            if (_count < _samples.Length) _count++;
        }
    }

    public FrameProfileSample2D[] Snapshot()
    {
        lock (_gate)
        {
            var result = new FrameProfileSample2D[_count];
            var start = (_write - _count + _samples.Length) % _samples.Length;
            for (var i = 0; i < _count; i++) result[i] = _samples[(start + i) % _samples.Length];
            return result;
        }
    }

    public FrameProfileSummary2D Summarize()
    {
        var snapshot = Snapshot();
        if (snapshot.Length == 0) return default;
        var cpu = new double[snapshot.Length];
        var gpu = new double[snapshot.Length];
        double cpuTotal = 0, gpuTotal = 0;
        var gpuCount = 0;
        long allocations = 0, draws = 0, commands = 0;
        for (var i = 0; i < snapshot.Length; i++)
        {
            cpu[i] = snapshot[i].CpuMilliseconds;
            cpuTotal += cpu[i];
            if (snapshot[i].GpuMilliseconds >= 0d)
            {
                gpu[gpuCount++] = snapshot[i].GpuMilliseconds;
                gpuTotal += snapshot[i].GpuMilliseconds;
            }
            allocations += snapshot[i].ManagedAllocatedBytes; draws += snapshot[i].DrawCalls; commands += snapshot[i].Commands;
        }
        Array.Sort(cpu);
        if (gpuCount != 0) Array.Sort(gpu, 0, gpuCount);
        var gpuAverage = gpuCount == 0 ? double.NaN : gpuTotal / gpuCount;
        return new FrameProfileSummary2D(snapshot.Length, cpuTotal / snapshot.Length, Percentile(cpu, snapshot.Length, 0.50), Percentile(cpu, snapshot.Length, 0.95), Percentile(cpu, snapshot.Length, 0.99),
            gpuAverage, Percentile(gpu, gpuCount, 0.50), Percentile(gpu, gpuCount, 0.95), Percentile(gpu, gpuCount, 0.99), allocations / snapshot.Length, (int)(draws / snapshot.Length), (int)(commands / snapshot.Length), gpuCount);
    }

    private static double Percentile(double[] sorted, int count, double percentile)
    {
        if (count == 0) return double.NaN;
        var rank = percentile * (count - 1);
        var lower = (int)Math.Floor(rank); var upper = (int)Math.Ceiling(rank);
        if (lower == upper) return sorted[lower];
        var t = rank - lower; return sorted[lower] + (sorted[upper] - sorted[lower]) * t;
    }
}

public readonly record struct PerformanceBudget2D(
    double CpuP50Milliseconds,
    double CpuP95Milliseconds,
    double CpuP99Milliseconds,
    double GpuP50Milliseconds,
    double GpuP95Milliseconds,
    double GpuP99Milliseconds,
    long ManagedAllocatedBytesAverage,
    int MaximumDrawCalls,
    int MaximumCommands = int.MaxValue)
{
    /// <summary>Compatibility constructor for a p95-only budget; p50/p99 stay unbounded.</summary>
    public PerformanceBudget2D(double cpuP95Milliseconds, double gpuP95Milliseconds, long managedAllocatedBytesAverage, int maximumDrawCalls)
        : this(double.PositiveInfinity, cpuP95Milliseconds, double.PositiveInfinity, double.PositiveInfinity, gpuP95Milliseconds, double.PositiveInfinity, managedAllocatedBytesAverage, maximumDrawCalls, int.MaxValue)
    {
    }

    public PerformanceBudgetResult2D Evaluate(in FrameProfileSummary2D summary)
    {
        var hasSamples = summary.SampleCount > 0;
        var gpuAvailable = summary.GpuSampleCount > 0;
        var cpu50 = hasSamples && summary.CpuP50Milliseconds <= CpuP50Milliseconds;
        var cpu95 = hasSamples && summary.CpuP95Milliseconds <= CpuP95Milliseconds;
        var cpu99 = hasSamples && summary.CpuP99Milliseconds <= CpuP99Milliseconds;
        var gpu50 = !double.IsFinite(GpuP50Milliseconds) || (gpuAvailable && summary.GpuP50Milliseconds <= GpuP50Milliseconds);
        var gpu95 = !double.IsFinite(GpuP95Milliseconds) || (gpuAvailable && summary.GpuP95Milliseconds <= GpuP95Milliseconds);
        var gpu99 = !double.IsFinite(GpuP99Milliseconds) || (gpuAvailable && summary.GpuP99Milliseconds <= GpuP99Milliseconds);
        var allocation = hasSamples && summary.ManagedAllocatedBytesAverage <= ManagedAllocatedBytesAverage;
        var draws = hasSamples && summary.DrawCallsAverage <= MaximumDrawCalls;
        var commands = hasSamples && summary.CommandsAverage <= MaximumCommands;
        var cpu = cpu50 && cpu95 && cpu99;
        var gpu = gpu50 && gpu95 && gpu99;
        return new PerformanceBudgetResult2D(cpu && gpu && allocation && draws && commands, cpu, gpu, cpu50, cpu95, cpu99, gpu50, gpu95, gpu99, allocation, draws, commands, summary);
    }
}

public readonly record struct PerformanceBudgetResult2D(
    bool Passed,
    bool CpuPassed,
    bool GpuPassed,
    bool CpuP50Passed,
    bool CpuP95Passed,
    bool CpuP99Passed,
    bool GpuP50Passed,
    bool GpuP95Passed,
    bool GpuP99Passed,
    bool AllocationPassed,
    bool DrawCallsPassed,
    bool CommandsPassed,
    FrameProfileSummary2D Summary);
