using System.Diagnostics;

namespace Avalonia2D.Core.Timing;

public sealed class StopwatchEngineClock2D : IEngineClock2D
{
    public static StopwatchEngineClock2D Shared { get; } = new();
    private StopwatchEngineClock2D() { }
    public long Timestamp => Stopwatch.GetTimestamp();
    public long Frequency => Stopwatch.Frequency;
}
