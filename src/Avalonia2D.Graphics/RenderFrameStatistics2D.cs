using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics;

public readonly record struct RenderFrameStatistics2D(
    long FrameNumber,
    BackendKind2D Backend,
    int PixelWidth,
    int PixelHeight,
    double BackendMilliseconds,
    double RecordMilliseconds,
    double SubmitMilliseconds,
    long SurfaceVersion,
    int ContextGeneration,
    RhiSubmissionStatistics2D Rhi,
    long ManagedAllocatedBytes = 0);
