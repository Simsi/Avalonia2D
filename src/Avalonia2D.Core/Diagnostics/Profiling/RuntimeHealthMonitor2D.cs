namespace Avalonia2D.Core.Diagnostics.Profiling;

public readonly record struct RuntimeHealthSnapshot2D(
    long ObservedFrames,
    int ContextGeneration,
    int ContextResetCount,
    int ResizeCount,
    int PerformanceBudgetFailures,
    long LastFrameNumber,
    int LastPixelWidth,
    int LastPixelHeight);

/// <summary>
/// Allocation-free steady-state runtime health counters. Feed it one sample per presented frame;
/// expensive percentile analysis remains explicit through <see cref="FrameProfiler2D"/>.
/// </summary>
public sealed class RuntimeHealthMonitor2D
{
    private readonly object _gate = new();
    private long _frames;
    private long _lastFrame;
    private int _contextGeneration;
    private int _contextResets;
    private int _resizes;
    private int _budgetFailures;
    private int _width;
    private int _height;

    public void ObserveFrame(long frameNumber, int contextGeneration, int pixelWidth, int pixelHeight)
    {
        if (frameNumber < 0) throw new ArgumentOutOfRangeException(nameof(frameNumber));
        if (contextGeneration < 0) throw new ArgumentOutOfRangeException(nameof(contextGeneration));
        if (pixelWidth <= 0 || pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        lock (_gate)
        {
            if (_frames != 0 && contextGeneration != _contextGeneration) _contextResets++;
            if (_frames != 0 && (pixelWidth != _width || pixelHeight != _height)) _resizes++;
            _frames++;
            _lastFrame = frameNumber;
            _contextGeneration = contextGeneration;
            _width = pixelWidth;
            _height = pixelHeight;
        }
    }

    public void ObserveBudget(in PerformanceBudgetResult2D result)
    {
        if (result.Passed) return;
        lock (_gate) _budgetFailures++;
    }

    public RuntimeHealthSnapshot2D Snapshot()
    {
        lock (_gate) return new RuntimeHealthSnapshot2D(_frames, _contextGeneration, _contextResets, _resizes, _budgetFailures, _lastFrame, _width, _height);
    }
}
