using System.Numerics;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Tests;

public sealed class Camera2DTests
{
    [Theory]
    [InlineData(CameraScalingMode2D.Stretch)]
    [InlineData(CameraScalingMode2D.Fit)]
    [InlineData(CameraScalingMode2D.Fill)]
    [InlineData(CameraScalingMode2D.PixelPerfect)]
    public void ScreenWorldRoundTripIsStable(CameraScalingMode2D mode)
    {
        var camera = new Camera2D
        {
            Position = new Vector2(37.5f, -12.25f),
            Rotation = 0.31f,
            Zoom = 1.75f,
            VirtualResolution = new Vector2(1280f, 720f),
            ScalingMode = mode
        };
        var view = camera.CreateView(new Vector2(853f, 517f), 1.5f);
        var world = new Vector2(142.25f, -88.5f);
        var pixels = view.WorldToPixelPoint(world);
        var roundTrip = view.PixelToWorldPoint(pixels);
        Assert.InRange(Vector2.Distance(world, roundTrip), 0f, 0.001f);
    }

    [Fact]
    public void PixelPerfectUsesIntegralPhysicalScale()
    {
        var camera = new Camera2D
        {
            VirtualResolution = new Vector2(320f, 180f),
            ScalingMode = CameraScalingMode2D.PixelPerfect
        };
        var view = camera.CreateView(new Vector2(1000f, 700f), 1f);
        var scale = view.PixelContentRect.Width / 320f;
        Assert.Equal(MathF.Floor(scale), scale);
        Assert.True(scale >= 1f);
    }
    [Fact]
    public void PixelSnappingRoundsCameraTranslationInPhysicalPixels()
    {
        var camera = new Camera2D
        {
            Position = new Vector2(0.25f, 0.6f),
            VirtualResolution = new Vector2(320f, 180f),
            Origin = CameraOrigin2D.TopLeft,
            ScalingMode = CameraScalingMode2D.PixelPerfect,
            PixelSnapping = true
        };
        var snapped = camera.CreateView(new Vector2(320f, 180f), 1f).WorldToPixelPoint(Vector2.Zero);
        Assert.Equal(MathF.Round(snapped.X), snapped.X);
        Assert.Equal(MathF.Round(snapped.Y), snapped.Y);

        camera.PixelSnapping = false;
        var unsnapped = camera.CreateView(new Vector2(320f, 180f), 1f).WorldToPixelPoint(Vector2.Zero);
        Assert.NotEqual(MathF.Round(unsnapped.X), unsnapped.X);
        Assert.NotEqual(MathF.Round(unsnapped.Y), unsnapped.Y);
    }

}
