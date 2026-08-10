using Avalonia2D.Core.Timing;

namespace Avalonia2D.Tests;

public sealed class FixedStepAccumulator2DTests
{
    [Fact]
    public void Advance_RespectsCatchUpLimit()
    {
        var clock = new ManualClock { Frequency = 8, Timestamp = 8 };
        var accumulator = new FixedStepAccumulator2D(clock) { FixedStepSeconds = 0.125, MaximumCatchUpSteps = 3 };
        accumulator.Reset();
        clock.Timestamp += 8;
        var callbacks = 0;
        var steps = accumulator.Advance(_ => callbacks++);
        Assert.Equal(3, steps);
        Assert.Equal(3, callbacks);
    }

    private sealed class ManualClock : IEngineClock2D
    {
        public long Timestamp { get; set; }
        public long Frequency { get; set; }
    }
}
