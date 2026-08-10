using Avalonia2D.Core.Timing;

namespace Avalonia2D.Avalonia.Scheduling;

public enum RenderFramePacingMode2D : byte
{
    FixedDeadline = 0,
    PresentationFeedback = 1
}

public readonly record struct RenderFramePacingStatistics2D(
    long RequestedFrames,
    long SkippedDeadlines,
    double MaximumLatenessMilliseconds,
    double LastLatenessMilliseconds,
    double TargetFramesPerSecond,
    long ObservedPresentations,
    double AveragePresentationJitterMilliseconds,
    double MaximumPresentationJitterMilliseconds,
    RenderFramePacingMode2D Mode);

/// <summary>
/// Deadline-based display request scheduler. Deadlines advance from the previous target rather than from
/// wall-clock "now", preventing cumulative drift at 120/144/165/240 Hz. PresentationFeedback mode gently
/// phase-locks future deadlines to actual completed presentations without allowing one late callback to reset
/// the entire cadence.
/// </summary>
public sealed class RenderSurfaceScheduler2D
{
    private readonly IEngineClock2D _clock;
    private long _nextFrameTimestamp;
    private long _requestedFrames;
    private long _skippedDeadlines;
    private long _maximumLatenessTicks;
    private long _lastLatenessTicks;
    private long _lastPresentationTimestamp;
    private long _observedPresentations;
    private long _presentationJitterTicksTotal;
    private long _maximumPresentationJitterTicks;

    public RenderSurfaceScheduler2D(IEngineClock2D? clock = null)
    {
        _clock = clock ?? StopwatchEngineClock2D.Shared;
        if (_clock.Frequency <= 0) throw new ArgumentException("Engine clock frequency must be greater than zero.", nameof(clock));
    }

    public double TargetFramesPerSecond { get; set; } = 60d;
    public RenderFramePacingMode2D Mode { get; set; } = RenderFramePacingMode2D.PresentationFeedback;

    public void Reset()
    {
        _nextFrameTimestamp = 0;
        ResetStatistics();
    }

    /// <summary>Resets measured pacing counters without changing the current deadline phase.</summary>
    public void ResetStatistics()
    {
        _requestedFrames = 0;
        _skippedDeadlines = 0;
        _maximumLatenessTicks = 0;
        _lastLatenessTicks = 0;
        _lastPresentationTimestamp = 0;
        _observedPresentations = 0;
        _presentationJitterTicksTotal = 0;
        _maximumPresentationJitterTicks = 0;
    }

    public bool ShouldRequestFrame()
    {
        var interval = ResolveInterval();
        var now = _clock.Timestamp;
        if (_nextFrameTimestamp == 0)
        {
            _nextFrameTimestamp = checked(now + interval);
            _requestedFrames++;
            return true;
        }
        if (now < _nextFrameTimestamp) return false;

        var lateness = now - _nextFrameTimestamp;
        _lastLatenessTicks = lateness;
        if (lateness > _maximumLatenessTicks) _maximumLatenessTicks = lateness;
        var skipped = lateness / interval;
        _skippedDeadlines = checked(_skippedDeadlines + skipped);
        _nextFrameTimestamp = checked(_nextFrameTimestamp + checked((skipped + 1) * interval));
        _requestedFrames++;
        return true;
    }

    /// <summary>
    /// Supplies actual presentation completion feedback from the platform presenter. The correction is bounded to
    /// one quarter of a target interval so noisy UI callbacks cannot create cadence oscillation.
    /// </summary>
    public void NotifyPresented()
    {
        var interval = ResolveInterval();
        var now = _clock.Timestamp;
        if (_lastPresentationTimestamp != 0)
        {
            var observed = Math.Max(0, now - _lastPresentationTimestamp);
            var jitter = Math.Abs(observed - interval);
            _presentationJitterTicksTotal = checked(_presentationJitterTicksTotal + jitter);
            if (jitter > _maximumPresentationJitterTicks) _maximumPresentationJitterTicks = jitter;
        }
        _lastPresentationTimestamp = now;
        _observedPresentations++;

        if (Mode != RenderFramePacingMode2D.PresentationFeedback || _nextFrameTimestamp == 0) return;
        var desiredNext = checked(now + interval);
        var error = desiredNext - _nextFrameTimestamp;
        var maximumCorrection = Math.Max(1L, interval / 4);
        var correction = Math.Clamp(error, -maximumCorrection, maximumCorrection);
        _nextFrameTimestamp = checked(_nextFrameTimestamp + correction);
    }

    public RenderFramePacingStatistics2D CaptureStatistics()
    {
        var scale = 1000d / _clock.Frequency;
        var jitterSamples = Math.Max(0L, _observedPresentations - 1L);
        return new RenderFramePacingStatistics2D(
            _requestedFrames,
            _skippedDeadlines,
            _maximumLatenessTicks * scale,
            _lastLatenessTicks * scale,
            TargetFramesPerSecond,
            _observedPresentations,
            jitterSamples == 0 ? 0d : (_presentationJitterTicksTotal / (double)jitterSamples) * scale,
            _maximumPresentationJitterTicks * scale,
            Mode);
    }

    private long ResolveInterval()
    {
        var fps = TargetFramesPerSecond;
        if (!double.IsFinite(fps) || fps <= 0d || fps > 1000d)
            throw new InvalidOperationException("TargetFramesPerSecond must be finite and in the range (0, 1000].");
        if (!Enum.IsDefined(Mode)) throw new InvalidOperationException("Render frame pacing mode is invalid.");
        return Math.Max(1L, (long)Math.Round(_clock.Frequency / fps));
    }
}
