using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Engine.Rendering;

/// <summary>
/// One camera-stack entry for EngineRenderer2D. Views reuse retained geometry and differ only in
/// camera visibility, viewport/scissor and destination canvas state.
/// </summary>
public sealed record EngineRenderView2D
{
    public EngineRenderView2D(
        int viewId,
        Camera2D camera,
        RenderCanvasTarget2D? canvas = null,
        RhiLoadOperation2D colorLoadOperation = RhiLoadOperation2D.Clear,
        RhiStoreOperation2D colorStoreOperation = RhiStoreOperation2D.Store,
        ColorRgba2D? clearColor = null,
        string? label = null)
    {
        if (viewId <= 0) throw new ArgumentOutOfRangeException(nameof(viewId), "Custom view ids must be positive; 0 is reserved for the primary scene camera.");
        ViewId = viewId;
        Camera = camera ?? throw new ArgumentNullException(nameof(camera));
        Canvas = canvas ?? RenderCanvasTarget2D.Surface;
        ColorLoadOperation = colorLoadOperation;
        ColorStoreOperation = colorStoreOperation;
        ClearColor = (clearColor ?? ColorRgba2D.Transparent).Clamped();
        Label = string.IsNullOrWhiteSpace(label) ? $"engine-view-{viewId}" : label;
    }

    public int ViewId { get; }
    public Camera2D Camera { get; }
    public RenderCanvasTarget2D Canvas { get; }
    public RhiLoadOperation2D ColorLoadOperation { get; }
    public RhiStoreOperation2D ColorStoreOperation { get; }
    public ColorRgba2D ClearColor { get; }
    public string Label { get; }
}
