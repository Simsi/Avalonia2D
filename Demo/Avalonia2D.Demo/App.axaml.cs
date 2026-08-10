using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia2D.Core.Diagnostics;

namespace Avalonia2D.Demo;

public partial class App : Application
{
    public static RecentEngineLogSink2D RecentLogs { get; } = new(1024);

    public override void Initialize()
    {
        EngineDiagnostics2D.Mode = EngineDiagnosticsMode2D.Profiling;
        EngineLog2D.AddSink(RecentLogs);
        EngineLog2D.Information("Demo.Diagnostics", $"Diagnostics mode: {EngineDiagnostics2D.Mode}; managed allocation and GPU timing telemetry enabled for the showcase.");
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainView = new MainView();
            desktop.MainWindow = new Window
            {
                Title = "Avalonia2D — Stage 10.4 Texture Arrays + Retained Text 3.0",
                Width = 1280,
                Height = 800,
                MinWidth = 820,
                MinHeight = 520,
                Content = mainView
            };
            desktop.Exit += (_, _) => mainView.Dispose();
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            singleView.MainView = new MainView();
        }
        base.OnFrameworkInitializationCompleted();
    }
}
