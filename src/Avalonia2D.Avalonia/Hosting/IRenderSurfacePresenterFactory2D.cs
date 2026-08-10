using Avalonia2D.Graphics;

namespace Avalonia2D.Avalonia.Hosting;

public interface IRenderSurfacePresenterFactory2D
{
    BackendKind2D Kind { get; }
    IRenderSurfacePresenter2D CreatePresenter();
}
