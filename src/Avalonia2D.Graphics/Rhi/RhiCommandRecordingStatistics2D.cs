namespace Avalonia2D.Graphics.Rhi;

/// <summary>Per-frame command-recording telemetry captured on the render thread.</summary>
public readonly record struct RhiCommandRecordingStatistics2D(
    int CommandCount,
    int DrawCallCount,
    int RenderPassCount,
    int CommandCapacity,
    int ReferenceCapacity,
    long ManagedAllocatedBytes);
