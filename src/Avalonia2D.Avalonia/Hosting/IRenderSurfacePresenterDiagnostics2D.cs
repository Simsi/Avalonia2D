using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Avalonia.Hosting;

public interface IRenderSurfacePresenterDiagnostics2D
{
    event EventHandler<RenderSurfacePresenterFaultedEventArgs2D>? Faulted;
    RhiDeviceCapabilities2D? Capabilities { get; }
    PresenterSnapshot2D CaptureSnapshot();
    void ResetFaultState();
}

public sealed class RenderSurfacePresenterFaultedEventArgs2D : EventArgs
{
    public RenderSurfacePresenterFaultedEventArgs2D(Exception exception, PresenterSnapshot2D snapshot)
    {
        Exception = exception;
        Snapshot = snapshot;
    }

    public Exception Exception { get; }
    public PresenterSnapshot2D Snapshot { get; }
}
