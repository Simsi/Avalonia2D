namespace Avalonia2D.Avalonia.Hosting;

/// <summary>
/// Optional presenter diagnostic used only by production acceptance tooling. Implementations must request
/// a real GPU-context loss/restore when the platform exposes one; returning false means the operation is unavailable.
/// Rendering must never switch to a CPU/software fallback while the context is unavailable.
/// </summary>
public interface IRenderSurfaceContextRecoveryTest2D
{
    bool RequestContextLossAndRestore();
}
