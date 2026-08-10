using Avalonia;
using Avalonia.Browser;
using Avalonia2D.Backends.WebGL;
using Avalonia2D.Demo;

internal sealed partial class Program
{
    private static async Task Main(string[] args)
    {
        WebGlEngine2DExtensions.UseWebGl2D();
#if AVALONIA2D_WASM_THREADS
        const bool wasmThreadsEnabled = true;
#else
        const bool wasmThreadsEnabled = false;
#endif
        _ = await WebGlEngine2DExtensions.ProbeSimulationThreadCapabilitiesAsync(wasmThreadsEnabled);
        await BuildAvaloniaApp().WithInterFont().StartBrowserAppAsync("out");
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>();
}
