using System.Runtime.InteropServices.JavaScript;
using Avalonia2D.Core.Diagnostics;

namespace Avalonia2D.Backends.WebGL;

internal static partial class WebGlInterop2D
{
    private static readonly object ImportGate = new();
    private static Task? _importTask;
    private static bool _imported;

    public static Task EnsureImportedAsync()
    {
        lock (ImportGate)
        {
            if (_imported) return Task.CompletedTask;
            return _importTask ??= ImportWithRetryAsync();
        }
    }

    private static async Task ImportWithRetryAsync()
    {
        try
        {
            await ImportCoreAsync().ConfigureAwait(false);
            lock (ImportGate) _imported = true;
        }
        catch
        {
            lock (ImportGate) if (!_imported) _importTask = null;
            throw;
        }
    }

    private static async Task ImportCoreAsync()
    {
        Exception? last = null;
        foreach (var path in new[] { "/2DEngine/avalonia2d.webgl.js", "./2DEngine/avalonia2d.webgl.js", "2DEngine/avalonia2d.webgl.js", "./avalonia2d.webgl.js" })
        {
            try
            {
                await JSHost.ImportAsync("Avalonia2DWebGl", path).ConfigureAwait(false);
                EngineLog2D.Information("WebGL.Interop", $"Raster-RHI module imported from '{path}'.");
                return;
            }
            catch (Exception exception) { last = exception; }
        }
        throw new InvalidOperationException("Unable to import the Avalonia2D WebGL2 raster-RHI module. No fallback backend is available.", last);
    }

    [JSImport("getBrowserThreadCapabilityMask", "Avalonia2DWebGl")]
    internal static partial int GetBrowserThreadCapabilityMask();
    [JSImport("createHost", "Avalonia2DWebGl")]
    internal static partial int CreateHost();
    [JSImport("destroyHost", "Avalonia2DWebGl")]
    internal static partial void DestroyHost(int hostId);
    [JSImport("updateHost", "Avalonia2DWebGl")]
    internal static partial double UpdateHost(int hostId, double x, double y, double width, double height, bool visible);
    [JSImport("submitRhiPacket", "Avalonia2DWebGl")]
    internal static partial double SubmitRhiPacket(int hostId, byte[] packet, int packetLength);
    [JSImport("consumeContextResetFlag", "Avalonia2DWebGl")]
    internal static partial bool ConsumeContextResetFlag(int hostId);
    [JSImport("requestContextLossAndRestore", "Avalonia2DWebGl")]
    internal static partial bool RequestContextLossAndRestore(int hostId);
    [JSImport("getLastGpuMilliseconds", "Avalonia2DWebGl")]
    internal static partial double GetLastGpuMilliseconds(int hostId);
    [JSImport("getRhiFeatureMask", "Avalonia2DWebGl")]
    internal static partial double GetRhiFeatureMask(int hostId);
    [JSImport("getRhiLimit", "Avalonia2DWebGl")]
    internal static partial int GetRhiLimit(int hostId, int limitId);
    [JSImport("getRhiAdapterName", "Avalonia2DWebGl")]
    internal static partial string GetRhiAdapterName(int hostId);
    [JSImport("getRhiApiVersion", "Avalonia2DWebGl")]
    internal static partial string GetRhiApiVersion(int hostId);
}
