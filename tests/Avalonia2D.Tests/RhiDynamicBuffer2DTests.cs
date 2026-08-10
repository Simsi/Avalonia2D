using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class RhiDynamicBuffer2DTests
{
    [Fact]
    public void UsesDisjointAlignedFrameRegions()
    {
        using var resources = new RhiResourceRegistry2D();
        using var ring = new RhiDynamicBuffer2D(resources, 100, RhiBufferUsage2D.Vertex, framesInFlight: 3);

        ring.BeginFrame(0);
        var first = ring.Write(new byte[7], alignment: 16);
        var second = ring.Write(new byte[5], alignment: 16);
        ring.BeginFrame(1);
        var nextFrame = ring.Write(new byte[9], alignment: 16);

        Assert.Equal(0, first.Offset);
        Assert.Equal(16, second.Offset);
        Assert.Equal(ring.CapacityPerFrame, nextFrame.Offset);
        Assert.Equal(256, ring.CapacityPerFrame);
    }

    [Fact]
    public void RejectsFrameCapacityOverflow()
    {
        using var resources = new RhiResourceRegistry2D();
        using var ring = new RhiDynamicBuffer2D(resources, 64, RhiBufferUsage2D.Uniform);
        ring.BeginFrame(0);
        ring.Write(new byte[240], alignment: 16);
        Assert.Throws<InvalidOperationException>(() => ring.Write(new byte[32], alignment: 16));
    }

    [Fact]
    public void WriteRequiresExplicitFrameBegin()
    {
        using var resources = new RhiResourceRegistry2D();
        using var ring = new RhiDynamicBuffer2D(resources, 64, RhiBufferUsage2D.Vertex);
        Assert.Throws<InvalidOperationException>(() => ring.Write(new byte[4]));
    }
}
