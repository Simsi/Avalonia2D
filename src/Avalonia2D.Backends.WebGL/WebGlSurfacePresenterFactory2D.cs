using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Graphics;

namespace Avalonia2D.Backends.WebGL;

public sealed class WebGlSurfacePresenterFactory2D : IRenderSurfacePresenterFactory2D
{
    public BackendKind2D Kind => BackendKind2D.WebGl2Browser;
    public IRenderSurfacePresenter2D CreatePresenter() => new WebGlSurfacePresenter2D();
}
