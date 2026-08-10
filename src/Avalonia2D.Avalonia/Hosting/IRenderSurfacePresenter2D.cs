using Avalonia.Controls;
using Avalonia2D.Graphics;

namespace Avalonia2D.Avalonia.Hosting;

public interface IRenderSurfacePresenter2D : IDisposable
{
    event EventHandler<FrameRenderedEventArgs2D>? FrameRendered;
    BackendKind2D Kind { get; }
    Control View { get; }
    RenderSurface2D Surface { get; set; }
    /// <summary>Requests a frame. Implementations must accept calls from non-UI simulation threads and marshal UI invalidation internally.</summary>
    void RequestRender();
}
