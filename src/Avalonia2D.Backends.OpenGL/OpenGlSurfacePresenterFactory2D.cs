using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Graphics;

namespace Avalonia2D.Backends.OpenGL;

public sealed class OpenGlSurfacePresenterFactory2D : IRenderSurfacePresenterFactory2D
{
    public BackendKind2D Kind => BackendKind2D.OpenGlDesktop;
    public IRenderSurfacePresenter2D CreatePresenter() => new OpenGlSurfacePresenter2D();
}
