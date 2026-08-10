namespace Avalonia2D.Core.Timing;

public interface IEngineClock2D
{
    long Timestamp { get; }
    long Frequency { get; }
}
