using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;

namespace Avalonia2D.Avalonia.Hosting;

public static class Engine2DPlatform
{
    private static readonly object Gate = new();
    private static IRenderSurfacePresenterFactory2D? _factory;

    public static bool IsConfigured => Volatile.Read(ref _factory) is not null;
    public static BackendKind2D? ConfiguredBackend => Volatile.Read(ref _factory)?.Kind;

    public static void Configure(IRenderSurfacePresenterFactory2D factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        lock (Gate)
        {
            if (_factory is not null && _factory.Kind != factory.Kind)
                throw new InvalidOperationException($"Avalonia2D is already configured for {_factory.Kind} and cannot switch to {factory.Kind} in-process.");
            _factory = factory;
        }
        EngineLog2D.Information("Platform", $"Configured backend {factory.Kind}.");
    }

    public static IRenderSurfacePresenter2D CreatePresenter()
    {
        var factory = Volatile.Read(ref _factory)
            ?? throw new InvalidOperationException("Avalonia2D has no configured GPU backend. Configure OpenGL on desktop or WebGL2 in the browser before creating controls.");
        return factory.CreatePresenter();
    }
}
