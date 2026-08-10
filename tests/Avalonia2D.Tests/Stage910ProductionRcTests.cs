using Avalonia2D.Avalonia.Scheduling;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Core.Timing;

namespace Avalonia2D.Tests;

public sealed class Stage910ProductionRcTests
{
    [Theory]
    [InlineData(60d)]
    [InlineData(120d)]
    [InlineData(144d)]
    [InlineData(165d)]
    [InlineData(240d)]
    public void RenderSchedulerKeepsDeadlineCadenceWithoutCumulativeDrift(double fps)
    {
        var clock = new ManualClock { Frequency = 10_000_000, Timestamp = 1_000_000 };
        var scheduler = new RenderSurfaceScheduler2D(clock) { TargetFramesPerSecond = fps };
        var interval = Math.Max(1L, (long)Math.Round(clock.Frequency / fps));

        Assert.True(scheduler.ShouldRequestFrame());
        for (var frame = 0; frame < 2_000; frame++)
        {
            clock.Timestamp += interval;
            Assert.True(scheduler.ShouldRequestFrame());
        }

        var statistics = scheduler.CaptureStatistics();
        Assert.Equal(2_001, statistics.RequestedFrames);
        Assert.Equal(0, statistics.SkippedDeadlines);
        Assert.Equal(0d, statistics.MaximumLatenessMilliseconds);
    }

    [Fact]
    public void RenderSchedulerAccountsForMissedDeadlinesWithoutMovingCadenceToNow()
    {
        var clock = new ManualClock { Frequency = 1_000_000, Timestamp = 10 };
        var scheduler = new RenderSurfaceScheduler2D(clock) { TargetFramesPerSecond = 100d };
        Assert.True(scheduler.ShouldRequestFrame());

        clock.Timestamp += 35_000; // intended deadline was +10 ms: 25 ms late => two skipped deadlines.
        Assert.True(scheduler.ShouldRequestFrame());
        Assert.Equal(2, scheduler.CaptureStatistics().SkippedDeadlines);

        // Scheduler advanced to the original +40 ms deadline rather than now +10 ms.
        clock.Timestamp = 40_010;
        Assert.True(scheduler.ShouldRequestFrame());
    }


    [Fact]
    public void RenderSchedulerRejectsInvalidClockFrequencyAtConstruction()
    {
        Assert.Throws<ArgumentException>(() => new RenderSurfaceScheduler2D(new ManualClock { Frequency = 0 }));
    }

    [Fact]
    public void ProductionGpuWorkloadCannotPassWithoutGpuTimerSamples()
    {
        var budget = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites100K);
        var frames = Summary(cpuP50: 1, cpuP95: 2, cpuP99: 3, gpuP50: double.NaN, gpuP95: double.NaN, gpuP99: double.NaN, gpuSamples: 0);
        var observation = new ProductionPerformanceObservation2D(
            frames,
            64L * 1024 * 1024,
            64L * 1024 * 1024,
            new ProductionFramePacingObservation2D(10_000, 0, 0));

        var result = budget.Evaluate(observation);
        Assert.False(result.Passed);
        Assert.False(result.Frame.GpuPassed);
    }

    [Fact]
    public void ProductionGateIncludesMemoryAndFramePacingInsteadOfTimingOnly()
    {
        var budget = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites10K);
        var frames = Summary(cpuP50: 1, cpuP95: 2, cpuP99: 3, gpuP50: 1, gpuP95: 2, gpuP99: 3, gpuSamples: 600);
        var good = new ProductionPerformanceObservation2D(
            frames,
            64L * 1024 * 1024,
            64L * 1024 * 1024,
            new ProductionFramePacingObservation2D(10_000, 1, 2));
        Assert.True(budget.Evaluate(good).Passed);

        var memoryFailure = good with { LogicalGpuBytes = budget.MaximumLogicalGpuBytes + 1 };
        Assert.False(budget.Evaluate(memoryFailure).Passed);

        var pacingFailure = good with { FramePacing = new ProductionFramePacingObservation2D(100, 2, 2) };
        Assert.False(budget.Evaluate(pacingFailure).Passed);
    }

    [Fact]
    public void EveryCanonicalReleaseWorkloadHasExactlyOneBudget()
    {
        var expected = Enum.GetValues<ProductionWorkload2D>();
        var actual = ProductionPerformanceProfiles2D.All.ToArray();
        Assert.Equal(expected.Length, actual.Length);
        Assert.Equal(expected.OrderBy(static value => value), actual.Select(static item => item.Workload).OrderBy(static value => value));
        Assert.All(actual, static budget =>
        {
            Assert.True(budget.MaximumCpuResidentBytes > 0);
            Assert.True(budget.MaximumLogicalGpuBytes > 0);
        });
    }

    [Fact]
    public void ProductionReadinessReportIsMachineReadableAndDoesNotHideFailures()
    {
        var budget = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites10K);
        var frames = Summary(cpuP50: 1, cpuP95: 2, cpuP99: 3, gpuP50: 1, gpuP95: 2, gpuP99: 3, gpuSamples: 600);
        var observation = new ProductionPerformanceObservation2D(
            frames,
            64L * 1024 * 1024,
            64L * 1024 * 1024,
            new ProductionFramePacingObservation2D(10_000, 0, 1));
        var passed = budget.Evaluate(observation);
        var failed = passed with { Passed = false, GpuMemoryPassed = false };
        var report = new ProductionReadinessReport2D("0.1.0-alpha.9.10", "Windows", "OpenGL", "test-gpu", new[] { passed, failed }, DateTimeOffset.UnixEpoch);
        Assert.False(report.Passed);

        using var stream = new MemoryStream();
        report.WriteJson(stream, false);
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("\"EngineVersion\":\"0.1.0-alpha.9.10\"", json);
        Assert.Contains("\"Backend\":\"OpenGL\"", json);
        Assert.Contains("\"Passed\":false", json);
    }

    [Fact]
    public void ProductionReadinessReportSerializesUnavailableGpuSamples()
    {
        var budget = ProductionPerformanceProfiles2D.Get(ProductionWorkload2D.Sprites100K);
        var result = budget.Evaluate(new ProductionPerformanceObservation2D(
            Summary(1, 2, 3, double.NaN, double.NaN, double.NaN, 0),
            64L * 1024 * 1024,
            64L * 1024 * 1024,
            new ProductionFramePacingObservation2D(1_000, 0, 0)));
        Assert.False(result.Passed);
        using var stream = new MemoryStream();
        new ProductionReadinessReport2D("0.1.0-alpha.9.10", "Browser", "WebGL2", "unknown", new[] { result }).WriteJson(stream, false);
        var json = System.Text.Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("NaN", json);
        Assert.Contains("\"Passed\":false", json);
    }

    private static FrameProfileSummary2D Summary(
        double cpuP50, double cpuP95, double cpuP99,
        double gpuP50, double gpuP95, double gpuP99,
        int gpuSamples)
        => new(
            SampleCount: 600,
            CpuAverageMilliseconds: cpuP50,
            CpuP50Milliseconds: cpuP50,
            CpuP95Milliseconds: cpuP95,
            CpuP99Milliseconds: cpuP99,
            GpuAverageMilliseconds: gpuSamples == 0 ? double.NaN : gpuP50,
            GpuP50Milliseconds: gpuP50,
            GpuP95Milliseconds: gpuP95,
            GpuP99Milliseconds: gpuP99,
            ManagedAllocatedBytesAverage: 0,
            DrawCallsAverage: 1,
            CommandsAverage: 8,
            GpuSampleCount: gpuSamples);

    private sealed class ManualClock : IEngineClock2D
    {
        public long Timestamp { get; set; }
        public long Frequency { get; set; }
    }
}
