using Avalonia2D.Avalonia.Hosting;

namespace Avalonia2D.Backends.OpenGL;

public static class OpenGlEngine2DExtensions
{
    public static void UseOpenGl2D() => Engine2DPlatform.Configure(new OpenGlSurfacePresenterFactory2D());
}
