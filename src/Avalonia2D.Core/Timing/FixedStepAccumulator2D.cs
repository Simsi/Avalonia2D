namespace Avalonia2D.Core.Timing;

public sealed class FixedStepAccumulator2D
{
    private readonly IEngineClock2D _clock;
    private long _lastTimestamp;
    private double _accumulatorSeconds;

    public FixedStepAccumulator2D(IEngineClock2D? clock = null)
    {
        _clock = clock ?? StopwatchEngineClock2D.Shared;
    }

    public double FixedStepSeconds { get; set; } = 1d / 60d;
    public int MaximumCatchUpSteps { get; set; } = 4;
    public double TimeScale { get; set; } = 1d;
    public bool IsPaused { get; set; }

    public void Reset()
    {
        _lastTimestamp = _clock.Timestamp;
        _accumulatorSeconds = 0d;
    }

    public int Advance(Action<double> fixedUpdate)
    {
        ArgumentNullException.ThrowIfNull(fixedUpdate);
        if (FixedStepSeconds <= 0d || !double.IsFinite(FixedStepSeconds))
            throw new InvalidOperationException("FixedStepSeconds must be finite and greater than zero.");
        if (MaximumCatchUpSteps < 1)
            throw new InvalidOperationException("MaximumCatchUpSteps must be at least one.");

        var now = _clock.Timestamp;
        if (_lastTimestamp == 0)
        {
            _lastTimestamp = now;
            return 0;
        }

        var elapsed = (now - _lastTimestamp) / (double)_clock.Frequency;
        _lastTimestamp = now;
        if (IsPaused) return 0;
        elapsed = Math.Clamp(elapsed * Math.Max(TimeScale, 0d), 0d, FixedStepSeconds * MaximumCatchUpSteps);
        _accumulatorSeconds += elapsed;

        var steps = 0;
        while (_accumulatorSeconds >= FixedStepSeconds && steps < MaximumCatchUpSteps)
        {
            fixedUpdate(FixedStepSeconds);
            _accumulatorSeconds -= FixedStepSeconds;
            steps++;
        }
        return steps;
    }
}
