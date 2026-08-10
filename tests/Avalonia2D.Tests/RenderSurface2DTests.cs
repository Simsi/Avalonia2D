using Avalonia2D.Graphics;

namespace Avalonia2D.Tests;

public sealed class RenderSurface2DTests
{
    [Fact]
    public void ClearColor_IsClamped_AndVersioned()
    {
        var surface = new RenderSurface2D();
        var before = surface.Version;
        surface.ClearColor = new ColorRgba2D(-1f, 0.5f, 2f, 1.5f);
        var snapshot = surface.CaptureSnapshot();
        Assert.Equal(new ColorRgba2D(0f, 0.5f, 1f, 1f), snapshot.ClearColor);
        Assert.True(snapshot.Version > before);
    }

    [Fact]
    public void AssigningSameColor_DoesNotIncrementVersion()
    {
        var surface = new RenderSurface2D();
        var color = surface.ClearColor;
        var before = surface.Version;
        surface.ClearColor = color;
        Assert.Equal(before, surface.Version);
    }
}
