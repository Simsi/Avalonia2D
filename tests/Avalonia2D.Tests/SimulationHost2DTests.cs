using Avalonia2D.Core.Hosting;
using Avalonia2D.Core.Timing;

namespace Avalonia2D.Tests;

public sealed class SimulationHost2DTests
{
    [Fact]
    public void Advance_PublishesMonotonicFixedSteps()
    {
        var clock = new ManualClock { Frequency = 8, Timestamp = 8 };
        using var host = new SimulationHost2D(clock, SimulationExecutionMode2D.Cooperative)
        {
            FixedUpdatesPerSecond = 8,
            MaximumCatchUpSteps = 2
        };
        var observed = new List<long>();
        host.FixedUpdate += (_, args) => observed.Add(args.StepNumber);
        host.Start();
        clock.Timestamp += 4;
        Assert.Equal(2, host.Advance());
        Assert.Equal([1L, 2L], observed);
    }


    [Fact]
    public void CooperativeStopRaisesExecutionEndingExactlyOnceAndAllowsRestart()
    {
        var clock = new ManualClock { Frequency = 60, Timestamp = 60 };
        using var host = new SimulationHost2D(clock, SimulationExecutionMode2D.Cooperative);
        var endingCount = 0;
        var endingThread = 0;
        host.ExecutionEnding += (_, _) =>
        {
            endingCount++;
            endingThread = Environment.CurrentManagedThreadId;
        };

        host.Start();
        host.Stop();
        host.Stop();
        Assert.Equal(1, endingCount);
        Assert.Equal(Environment.CurrentManagedThreadId, endingThread);

        host.Start();
        host.Stop();
        Assert.Equal(2, endingCount);
    }

    [Fact]
    public void CooperativeFaultStopsExecutionAndRaisesEndingBeforeRethrow()
    {
        var clock = new ManualClock { Frequency = 60, Timestamp = 60 };
        using var host = new SimulationHost2D(clock, SimulationExecutionMode2D.Cooperative);
        var endingCount = 0;
        host.FixedUpdatesPerSecond = 60d;
        host.FixedUpdate += (_, _) => throw new InvalidOperationException("simulation fault");
        host.ExecutionEnding += (_, _) => endingCount++;

        host.Start();
        clock.Timestamp += 2;
        Assert.Throws<InvalidOperationException>(() => host.Advance());
        Assert.False(host.IsRunning);
        Assert.Equal(1, endingCount);
        Assert.Equal(1, host.CaptureSnapshot().FaultCount);
    }

    [Fact]
    public void FixedUpdatePayloadIsAValueType()
    {
        Assert.True(typeof(FixedUpdateEventArgs2D).IsValueType);
    }

    private sealed class ManualClock : IEngineClock2D
    {
        public long Timestamp { get; set; }
        public long Frequency { get; set; }
    }
}
