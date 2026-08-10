using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Render2D.Sprites;

public sealed record SpriteRenderView2D
{
    public SpriteRenderView2D(
        int viewId,
        Camera2D camera,
        RhiResourceHandle2D renderTarget = default,
        RhiViewport2D? viewport = null,
        RhiScissorRect2D? scissor = null,
        RhiLoadOperation2D colorLoadOperation = RhiLoadOperation2D.Load,
        RhiStoreOperation2D colorStoreOperation = RhiStoreOperation2D.Store,
        ColorRgba2D? clearColor = null,
        string? label = null)
    {
        if (viewId <= 0) throw new ArgumentOutOfRangeException(nameof(viewId), "Custom render view ids must be positive. View id 0 is reserved for the scene-camera surface view.");
        Camera = camera ?? throw new ArgumentNullException(nameof(camera));
        if (renderTarget.IsValid && renderTarget.Kind != RhiResourceKind2D.RenderTarget)
            throw new ArgumentException("RenderTarget must be an RHI render-target handle or Invalid for the presentation surface.", nameof(renderTarget));
        viewport?.Validate();
        scissor?.Validate();
        if (viewport is { } actualViewport && (actualViewport.Width <= 0f || actualViewport.Height <= 0f))
            throw new ArgumentOutOfRangeException(nameof(viewport), "A custom viewport must have positive dimensions.");
        if (scissor is { } actualScissor && (actualScissor.Width <= 0 || actualScissor.Height <= 0))
            throw new ArgumentOutOfRangeException(nameof(scissor), "A custom scissor must have positive dimensions.");
        ViewId = viewId;
        RenderTarget = renderTarget;
        Viewport = viewport;
        Scissor = scissor;
        ColorLoadOperation = colorLoadOperation;
        ColorStoreOperation = colorStoreOperation;
        ClearColor = (clearColor ?? ColorRgba2D.Transparent).Clamped();
        Label = string.IsNullOrWhiteSpace(label) ? $"sprite-view-{viewId}" : label;
    }

    public int ViewId { get; }
    public Camera2D Camera { get; }
    public RhiResourceHandle2D RenderTarget { get; }
    public RhiViewport2D? Viewport { get; }
    public RhiScissorRect2D? Scissor { get; }
    public RhiLoadOperation2D ColorLoadOperation { get; }
    public RhiStoreOperation2D ColorStoreOperation { get; }
    public ColorRgba2D ClearColor { get; }
    public string Label { get; }
}
