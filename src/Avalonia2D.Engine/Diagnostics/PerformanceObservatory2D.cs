using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Engine.Diagnostics;

public enum PerformanceScenario2D : byte
{
    Baseline = 0,
    AnimationOff = 1,
    AnimationOn = 2
}

/// <summary>A causally useful frame sample joining simulation, renderer, RHI and GPU counters.</summary>
public readonly record struct PerformanceFrameSample2D(
    long FrameNumber,
    long StepNumber,
    long TimestampUtcTicks,
    PerformanceScenario2D Scenario,
    EngineStepPerformance2D Step,
    double BackendMilliseconds,
    double RecordMilliseconds,
    double SubmitMilliseconds,
    double RegistryDeltaMilliseconds,
    double BackendPrepareMilliseconds,
    double BackendExecuteMilliseconds,
    double GpuMilliseconds,
    double TransportBuildMilliseconds,
    double TransportExecuteMilliseconds,
    long TransportBytes,
    int TransportCommandStreamReuseCount,
    long RhiUploadedBytes,
    int RhiCommands,
    int DrawCalls,
    int PipelineBinds,
    int BindGroupBinds,
    int VisibleSprites,
    int SubmittedSprites,
    int SpriteBatches,
    int SpriteUploadRanges,
    int SpriteUploadedInstanceBytes,
    long VisualAnimationStateUploadedBytes,
    int VisualAnimationStateUploadRanges,
    int VisualAnimationStateHighWater,
    double SpriteSnapshotApplyMilliseconds,
    double SpriteViewPlanningMilliseconds,
    double SpriteSpatialQueryMilliseconds,
    double SpriteOrderingMilliseconds,
    double SpriteUploadPlanningMilliseconds,
    int PreparedSpriteLayerSpans,
    int SingletonSpriteBatches,
    int LargestSpriteBatchSize,
    double SpriteBatchFragmentationRatio,
    int ChunkBoundsRefitLeaves,
    int ChunkBoundsRefitNodes,
    int RenderLayers,
    int RenderPackets,
    int UnifiedBatches,
    long UnifiedUploadedBytes);

public readonly record struct PerformanceScenarioSummary2D(
    PerformanceScenario2D Scenario,
    int SampleCount,
    double TotalCpuAverageMilliseconds,
    double TotalCpuP95Milliseconds,
    double SimulationAverageMilliseconds,
    double AnimationEventAverageMilliseconds,
    double PublicationAverageMilliseconds,
    double RendererPlanningAverageMilliseconds,
    double BackendExecuteAverageMilliseconds,
    double GpuAverageMilliseconds,
    int GpuSampleCount,
    long UploadedBytesAverage,
    int DrawCallsAverage,
    int SpriteBatchesAverage,
    int VisibleSpritesAverage,
    int SubmittedSpritesAverage,
    double SpriteBatchFragmentationAverage,
    int ChunkBoundsRefitNodesAverage);

public readonly record struct AnimationPerformanceComparison2D(
    PerformanceScenarioSummary2D Off,
    PerformanceScenarioSummary2D On,
    double CpuRatio,
    double GpuRatio,
    double SimulationRatio,
    double PublicationRatio,
    double RendererPlanningRatio,
    double UploadedBytesRatio,
    double DrawCallsRatio,
    double BatchRatio,
    double BatchFragmentationRatio)
{
    public bool IsComplete => Off.SampleCount > 0 && On.SampleCount > 0;
}

/// <summary>
/// Stage 11.1 bounded performance observatory. Record() performs only fixed-size struct writes and does not allocate
/// after construction. JSONL/export and percentile calculation are explicit diagnostic operations.
/// </summary>
public sealed class PerformanceObservatory2D
{
    private readonly object _gate = new();
    private readonly PerformanceFrameSample2D[] _samples;
    private int _write;
    private int _count;

    public PerformanceObservatory2D(int capacity = 2400)
    {
        if (capacity is < 32 or > 100_000) throw new ArgumentOutOfRangeException(nameof(capacity));
        _samples = new PerformanceFrameSample2D[capacity];
    }

    public int Capacity => _samples.Length;
    public int Count { get { lock (_gate) return _count; } }

    public void Record(
        in EngineStepResult2D step,
        in RenderFrameStatistics2D frame,
        EngineRenderer2D renderer,
        PerformanceScenario2D scenario = PerformanceScenario2D.Baseline)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        Record(step.Performance, step.StepNumber, frame, renderer.Sprites.LastStatistics, renderer.Statistics, scenario);
    }

    /// <summary>
    /// Records already-collected phase/counter structs. This overload lets low-level SpriteRenderer showcases use the
    /// same OFF/ON observatory without constructing an EngineRenderer2D or adding work to the render hot path.
    /// </summary>
    public void Record(
        in EngineStepPerformance2D stepPerformance,
        long stepNumber,
        in RenderFrameStatistics2D frame,
        in SpriteRendererStatistics2D sprite,
        in UnifiedRenderStatistics2D unified,
        PerformanceScenario2D scenario = PerformanceScenario2D.Baseline)
    {
        var rhi = frame.Rhi;
        var sample = new PerformanceFrameSample2D(
            frame.FrameNumber,
            stepNumber,
            DateTimeOffset.UtcNow.UtcDateTime.Ticks,
            scenario,
            stepPerformance,
            frame.BackendMilliseconds,
            frame.RecordMilliseconds,
            frame.SubmitMilliseconds,
            rhi.RegistryDeltaMilliseconds,
            rhi.BackendPrepareMilliseconds,
            rhi.BackendExecuteMilliseconds,
            rhi.GpuMilliseconds,
            rhi.TransportBuildMilliseconds,
            rhi.TransportExecuteMilliseconds,
            rhi.TransportBytes,
            rhi.TransportCommandStreamReuseCount,
            rhi.UploadedBytes,
            rhi.CommandCount,
            rhi.DrawCallCount,
            rhi.PipelineBindCount,
            rhi.BindGroupBindCount,
            sprite.VisibleSprites,
            sprite.SubmittedSprites,
            sprite.BatchCount,
            sprite.UploadRangeCount,
            sprite.UploadedInstanceBytes,
            sprite.VisualAnimationStateUploadedBytes,
            sprite.VisualAnimationStateUploadRanges,
            sprite.VisualAnimationStateHighWater,
            sprite.SnapshotApplyMilliseconds,
            sprite.ViewPlanningMilliseconds,
            sprite.SpatialQueryMilliseconds,
            sprite.OrderingMilliseconds,
            sprite.UploadPlanningMilliseconds,
            sprite.PreparedLayerSpanCount,
            sprite.SingletonBatchCount,
            sprite.LargestBatchSize,
            sprite.BatchFragmentationRatio,
            sprite.ChunkBoundsRefitLeaves,
            sprite.ChunkBoundsRefitNodes,
            unified.LayerCount,
            unified.RenderPacketCount,
            unified.BatchCount,
            unified.UploadedBytes);
        lock (_gate)
        {
            _samples[_write] = sample;
            _write = (_write + 1) % _samples.Length;
            if (_count < _samples.Length) _count++;
        }
    }

    public PerformanceFrameSample2D[] Snapshot()
    {
        lock (_gate)
        {
            var result = new PerformanceFrameSample2D[_count];
            var start = (_write - _count + _samples.Length) % _samples.Length;
            for (var index = 0; index < _count; index++) result[index] = _samples[(start + index) % _samples.Length];
            return result;
        }
    }

    public PerformanceScenarioSummary2D Summarize(PerformanceScenario2D scenario)
        => Summarize(Snapshot(), scenario);

    public AnimationPerformanceComparison2D CompareAnimation()
        => CompareAnimation(Snapshot());

    /// <summary>Creates a portable JSON diagnostic bundle suitable for Desktop logs or browser download/clipboard UI.</summary>
    public string ExportDiagnosticJson(bool indented = true)
    {
        var snapshot = Snapshot();
        var payload = new
        {
            schema = "Avalonia2D.PerformanceObservatory/2",
            generatedUtc = DateTimeOffset.UtcNow,
            animationComparison = CompareAnimation(snapshot),
            samples = snapshot
        };
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = indented, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals });
    }

    /// <summary>Exports one compact JSON object per line for low-friction runtime diagnostics.</summary>
    public string ExportJsonLines()
    {
        var snapshot = Snapshot();
        var builder = new StringBuilder(Math.Max(256, snapshot.Length * 256));
        var options = new JsonSerializerOptions { WriteIndented = false, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
        foreach (var sample in snapshot) builder.AppendLine(JsonSerializer.Serialize(sample, options));
        return builder.ToString();
    }


    private static AnimationPerformanceComparison2D CompareAnimation(PerformanceFrameSample2D[] snapshot)
    {
        var off = Summarize(snapshot, PerformanceScenario2D.AnimationOff);
        var on = Summarize(snapshot, PerformanceScenario2D.AnimationOn);
        return new AnimationPerformanceComparison2D(
            off, on,
            Ratio(on.TotalCpuAverageMilliseconds, off.TotalCpuAverageMilliseconds),
            Ratio(on.GpuAverageMilliseconds, off.GpuAverageMilliseconds),
            Ratio(on.SimulationAverageMilliseconds, off.SimulationAverageMilliseconds),
            Ratio(on.PublicationAverageMilliseconds, off.PublicationAverageMilliseconds),
            Ratio(on.RendererPlanningAverageMilliseconds, off.RendererPlanningAverageMilliseconds),
            Ratio(on.UploadedBytesAverage, off.UploadedBytesAverage),
            Ratio(on.DrawCallsAverage, off.DrawCallsAverage),
            Ratio(on.SpriteBatchesAverage, off.SpriteBatchesAverage),
            Ratio(on.SpriteBatchFragmentationAverage, off.SpriteBatchFragmentationAverage));
    }

    private static PerformanceScenarioSummary2D Summarize(PerformanceFrameSample2D[] samples, PerformanceScenario2D scenario)
    {
        var cpu = new double[samples.Length];
        var count = 0;
        var gpuCount = 0;
        double totalCpu = 0d, simulation = 0d, animation = 0d, publication = 0d, planning = 0d, backendExecute = 0d, gpu = 0d;
        long uploaded = 0, draws = 0, batches = 0, visible = 0, submitted = 0, refitNodes = 0;
        double fragmentation = 0d;
        foreach (ref readonly var sample in samples.AsSpan())
        {
            if (sample.Scenario != scenario) continue;
            var cpuMs = sample.Step.TotalMilliseconds + sample.BackendMilliseconds;
            cpu[count++] = cpuMs;
            totalCpu += cpuMs;
            // Keep the causal buckets exclusive: publication and visual-animation event service have their own
            // ratios below. Counting either inside "simulation" can misdiagnose animation regressions.
            simulation += Math.Max(0d, sample.Step.TotalMilliseconds - sample.Step.PublicationMilliseconds - sample.Step.VisualAnimationEventMilliseconds);
            animation += sample.Step.VisualAnimationEventMilliseconds;
            publication += sample.Step.PublicationMilliseconds;
            planning += sample.SpriteSnapshotApplyMilliseconds + sample.SpriteViewPlanningMilliseconds + sample.SpriteSpatialQueryMilliseconds + sample.SpriteOrderingMilliseconds + sample.SpriteUploadPlanningMilliseconds;
            backendExecute += sample.BackendExecuteMilliseconds;
            if (sample.GpuMilliseconds >= 0d) { gpu += sample.GpuMilliseconds; gpuCount++; }
            uploaded += sample.RhiUploadedBytes;
            draws += sample.DrawCalls;
            batches += sample.SpriteBatches;
            visible += sample.VisibleSprites;
            submitted += sample.SubmittedSprites;
            fragmentation += sample.SpriteBatchFragmentationRatio;
            refitNodes += sample.ChunkBoundsRefitNodes;
        }
        if (count == 0) return new PerformanceScenarioSummary2D(scenario, 0, 0d, 0d, 0d, 0d, 0d, 0d, 0d, double.NaN, 0, 0, 0, 0, 0, 0, 0d, 0);
        Array.Sort(cpu, 0, count);
        return new PerformanceScenarioSummary2D(
            scenario, count, totalCpu / count, Percentile(cpu, count, .95), simulation / count, animation / count,
            publication / count, planning / count, backendExecute / count, gpuCount == 0 ? double.NaN : gpu / gpuCount, gpuCount,
            uploaded / count, checked((int)(draws / count)), checked((int)(batches / count)), checked((int)(visible / count)), checked((int)(submitted / count)),
            fragmentation / count, checked((int)(refitNodes / count)));
    }

    private static double Percentile(double[] sorted, int count, double percentile)
    {
        if (count == 0) return double.NaN;
        var rank = percentile * (count - 1);
        var lower = (int)Math.Floor(rank);
        var upper = (int)Math.Ceiling(rank);
        if (lower == upper) return sorted[lower];
        return sorted[lower] + (sorted[upper] - sorted[lower]) * (rank - lower);
    }

    private static double Ratio(double value, double baseline)
        => !double.IsFinite(value) || !double.IsFinite(baseline) || baseline <= 0d ? double.NaN : value / baseline;
}
