using System.Numerics;
using Avalonia2D.Render2D.Particles;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Engine.Rendering;

/// <summary>
/// First-class unified-pass integration for the GPU-authoritative transform-feedback particle system.
/// The feature never opens a graphics pass and therefore composes with the Stage 10.2 render queue.
/// </summary>
public sealed class GpuParticleRenderFeature2D : RenderFeature2D
{
    private readonly int _particleCapacity;
    private readonly int _maximumViews;
    private GpuParticleSystem2D? _particles;
    private long _lastAdvancedFrame = -1;

    public GpuParticleRenderFeature2D(
        int particleCapacity = 65_536,
        int layer = 0,
        RenderFeatureInsertionPoint2D insertionPoint = RenderFeatureInsertionPoint2D.AfterVectors,
        int orderInLayer = 0,
        int maximumViews = 16,
        string? label = null)
        : base(layer, insertionPoint, orderInLayer, label)
    {
        if (particleCapacity < 1 || particleCapacity > 4_000_000) throw new ArgumentOutOfRangeException(nameof(particleCapacity));
        if (maximumViews < 1 || maximumViews > 256) throw new ArgumentOutOfRangeException(nameof(maximumViews));
        _particleCapacity = particleCapacity;
        _maximumViews = maximumViews;
    }

    /// <summary>When enabled, the feature advances GPU simulation from the frame elapsed time once per frame.</summary>
    public bool AdvanceFromFrameElapsed { get; set; } = true;

    public GpuParticleSystem2D Particles
        => _particles ?? throw new InvalidOperationException("The particle feature has not been initialized by EngineRenderer2D yet.");

    protected override void OnInitialize(in RenderFeatureInitializationContext2D context)
    {
        _particles = new GpuParticleSystem2D(context.Engine.Advanced.Scene, context.Resources, _particleCapacity, _maximumViews);
        _particles.Invalidated += OnParticlesInvalidated;
    }

    protected override void OnPrepare(in RenderFeatureViewContext2D context)
    {
        var particles = Particles;
        particles.RenderTarget = context.RenderTarget;
        if (AdvanceFromFrameElapsed && _lastAdvancedFrame != context.Frame.FrameNumber)
        {
            _lastAdvancedFrame = context.Frame.FrameNumber;
            particles.AdvanceSimulation(Math.Clamp(context.Frame.ElapsedSeconds, 0d, 1d));
        }

        var width = Math.Max(1, (int)MathF.Ceiling(context.Viewport.Width));
        var height = Math.Max(1, (int)MathF.Ceiling(context.Viewport.Height));
        var view = context.Camera.CreateView(new Vector2(width, height), 1f);
        particles.PrepareFrame(context.Frame, view, width, height, context.ViewIndex);
    }

    protected override void OnRecord(RhiRenderPassEncoder2D pass, in RenderFeatureViewContext2D context)
        => Particles.RecordPrepared(pass);

    protected override void OnDispose()
    {
        if (_particles is null) return;
        _particles.Invalidated -= OnParticlesInvalidated;
        _particles.Dispose();
        _particles = null;
    }

    private void OnParticlesInvalidated(object? sender, EventArgs e) => Invalidate();
}
