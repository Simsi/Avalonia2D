namespace Avalonia2D.Graphics;

public sealed class FrameRenderedEventArgs2D : EventArgs
{
    public FrameRenderedEventArgs2D(RenderFrameStatistics2D statistics) => Statistics = statistics;
    public RenderFrameStatistics2D Statistics { get; }
}
