using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Core.Hosting;

namespace Avalonia2D.Backends.WebGL;

public static class WebGlEngine2DExtensions
{
    public static void UseWebGl2D() => Engine2DPlatform.Configure(new WebGlSurfacePresenterFactory2D());

    /// <summary>
    /// Probes browser host requirements for dedicated simulation workers. The caller must truthfully pass
    /// whether this WebAssembly build was compiled with threads; cross-origin isolation and SharedArrayBuffer
    /// are read from the browser. No capability is inferred or emulated.
    /// </summary>
    public static async Task<BrowserSimulationThreadCapabilities2D> ProbeSimulationThreadCapabilitiesAsync(bool wasmThreadsEnabled)
    {
        await WebGlInterop2D.EnsureImportedAsync().ConfigureAwait(false);
        var mask = WebGlInterop2D.GetBrowserThreadCapabilityMask();
        var capabilities = new BrowserSimulationThreadCapabilities2D(
            wasmThreadsEnabled,
            (mask & 1) != 0,
            (mask & 2) != 0);
        SimulationThreadCapabilities2D.ConfigureBrowserWorker(capabilities);
        return capabilities;
    }
}
