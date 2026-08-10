using Avalonia;
using Avalonia2D.Backends.OpenGL;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Demo;

namespace Avalonia2D.Demo.Desktop;

internal static class Program
{
    private static FileEngineLogSink2D? _fileLog;

    [STAThread]
    public static void Main(string[] args)
    {
        _fileLog = new FileEngineLogSink2D(Path.Combine(AppContext.BaseDirectory, "logs", "avalonia2d-stage11.jsonl"));
        EngineLog2D.AddSink(_fileLog);
        OpenGlEngine2DExtensions.UseOpenGl2D();
        try { BuildAvaloniaApp().StartWithClassicDesktopLifetime(args); }
        finally { _fileLog.Dispose(); }
    }

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
