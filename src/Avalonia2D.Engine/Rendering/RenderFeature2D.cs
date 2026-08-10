using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Engine.Rendering;

/// <summary>
/// Stable insertion points inside EngineRenderer2D's single graphics pass. A render feature never owns
/// a separate fallback pass; it records GPU work into the already-open unified pass.
/// </summary>
public enum RenderFeatureInsertionPoint2D : byte
{
    BeforeSprites = 0,
    AfterSprites = 1,
    AfterTilemaps = 2,
    AfterShapes = 3,
    AfterVectors = 4,
    AfterText = 5
}

public readonly record struct RenderFeatureInitializationContext2D(
    Engine2D Engine,
    RhiResourceRegistry2D Resources,
    SpriteTextureRegistry2D Textures);

/// <summary>Immutable per-view state supplied to custom GPU draw producers.</summary>
public readonly record struct RenderFeatureViewContext2D(
    RhiFrameContext2D Frame,
    CameraSnapshot2D Camera,
    RhiResourceHandle2D RenderTarget,
    RhiViewport2D Viewport,
    RhiScissorRect2D? Scissor,
    uint StencilReference,
    int ViewIndex,
    int ViewId,
    string Label);

/// <summary>
/// Advanced GPU extension point for EngineRenderer2D. Factories are registered on Engine2DBuilder,
/// so every renderer receives its own feature instance and retained GPU resources. Implementations
/// prepare outside the graphics pass and record only draw/state commands inside the unified pass.
/// </summary>
public abstract class RenderFeature2D : IDisposable
{
    private bool _initialized;
    private bool _disposed;
    private bool _enabled = true;

    protected RenderFeature2D(
        int layer = 0,
        RenderFeatureInsertionPoint2D insertionPoint = RenderFeatureInsertionPoint2D.AfterText,
        int orderInLayer = 0,
        string? label = null)
    {
        if (!Enum.IsDefined(insertionPoint)) throw new ArgumentOutOfRangeException(nameof(insertionPoint));
        Layer = layer;
        InsertionPoint = insertionPoint;
        OrderInLayer = orderInLayer;
        Label = string.IsNullOrWhiteSpace(label) ? GetType().Name : label;
    }

    public event EventHandler? Invalidated;
    public int Layer { get; }
    public RenderFeatureInsertionPoint2D InsertionPoint { get; }
    public int OrderInLayer { get; }
    public string Label { get; }
    public bool Enabled
    {
        get => _enabled;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_enabled == value) return;
            _enabled = value;
            Invalidate();
        }
    }

    protected void Invalidate() => Invalidated?.Invoke(this, EventArgs.Empty);

    protected virtual void OnInitialize(in RenderFeatureInitializationContext2D context) { }
    protected virtual void OnPrepare(in RenderFeatureViewContext2D context) { }
    protected abstract void OnRecord(RhiRenderPassEncoder2D pass, in RenderFeatureViewContext2D context);
    protected virtual void OnDispose() { }

    internal void InitializeCore(in RenderFeatureInitializationContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized) throw new InvalidOperationException($"Render feature '{Label}' is already initialized.");
        OnInitialize(context);
        _initialized = true;
    }

    internal void PrepareCore(in RenderFeatureViewContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) throw new InvalidOperationException($"Render feature '{Label}' is not initialized.");
        if (Enabled) OnPrepare(context);
    }

    internal void RecordCore(RhiRenderPassEncoder2D pass, in RenderFeatureViewContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_initialized) throw new InvalidOperationException($"Render feature '{Label}' is not initialized.");
        if (Enabled) OnRecord(pass, context);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Invalidated = null;
        if (_initialized) OnDispose();
        _initialized = false;
        GC.SuppressFinalize(this);
    }
}
