using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Scene.Cameras;

public readonly record struct CameraSnapshot2D(
    Vector2 Position,
    float Rotation,
    float Zoom,
    Vector2 VirtualResolution,
    CameraScalingMode2D ScalingMode,
    CameraOrigin2D Origin,
    bool PixelSnapping,
    long Version)
{
    public CameraView2D CreateView(Vector2 logicalViewportSize, float deviceScale = 1f)
    {
        RequirePositiveFinite(logicalViewportSize, nameof(logicalViewportSize));
        if (!float.IsFinite(deviceScale) || deviceScale <= 0f || deviceScale > 16f)
            throw new ArgumentOutOfRangeException(nameof(deviceScale), "Device scale must be finite and in the range (0, 16].");

        var pixelViewport = logicalViewportSize * deviceScale;
        var pixelScaleX = pixelViewport.X / VirtualResolution.X;
        var pixelScaleY = pixelViewport.Y / VirtualResolution.Y;
        var pixelContentScale = ScalingMode switch
        {
            CameraScalingMode2D.Stretch => Vector2.Zero,
            CameraScalingMode2D.Fill => new Vector2(MathF.Max(pixelScaleX, pixelScaleY)),
            CameraScalingMode2D.PixelPerfect => new Vector2(MathF.Max(1f, MathF.Floor(MathF.Min(pixelScaleX, pixelScaleY)))),
            _ => new Vector2(MathF.Min(pixelScaleX, pixelScaleY))
        };

        Vector2 logicalScale;
        Vector2 logicalContentSize;
        if (ScalingMode == CameraScalingMode2D.Stretch)
        {
            logicalScale = new Vector2(logicalViewportSize.X / VirtualResolution.X, logicalViewportSize.Y / VirtualResolution.Y);
            logicalContentSize = logicalViewportSize;
        }
        else
        {
            logicalScale = pixelContentScale / deviceScale;
            logicalContentSize = VirtualResolution * logicalScale;
        }

        var logicalOffset = (logicalViewportSize - logicalContentSize) * 0.5f;
        var logicalContentRect = new RectF2D(logicalOffset.X, logicalOffset.Y, logicalContentSize.X, logicalContentSize.Y);
        var pixelContentRect = new RectF2D(
            logicalOffset.X * deviceScale,
            logicalOffset.Y * deviceScale,
            logicalContentSize.X * deviceScale,
            logicalContentSize.Y * deviceScale);
        var originOffset = Origin == CameraOrigin2D.Center ? VirtualResolution * 0.5f : Vector2.Zero;
        var worldToLogical = Matrix3x2.CreateTranslation(-Position)
                           * Matrix3x2.CreateRotation(-Rotation)
                           * Matrix3x2.CreateScale(Zoom)
                           * Matrix3x2.CreateTranslation(originOffset)
                           * Matrix3x2.CreateScale(logicalScale)
                           * Matrix3x2.CreateTranslation(logicalOffset);
        var worldToPixels = worldToLogical * Matrix3x2.CreateScale(deviceScale);
        if (PixelSnapping)
        {
            worldToPixels.M31 = MathF.Round(worldToPixels.M31);
            worldToPixels.M32 = MathF.Round(worldToPixels.M32);
            worldToLogical = worldToPixels * Matrix3x2.CreateScale(1f / deviceScale);
        }
        if (!Matrix3x2.Invert(worldToLogical, out var logicalToWorld))
            throw new InvalidOperationException("Camera transform is not invertible.");
        if (!Matrix3x2.Invert(worldToPixels, out var pixelsToWorld))
            throw new InvalidOperationException("Camera pixel transform is not invertible.");

        return new CameraView2D(
            worldToLogical,
            logicalToWorld,
            worldToPixels,
            pixelsToWorld,
            logicalContentRect,
            pixelContentRect,
            logicalViewportSize,
            pixelViewport,
            deviceScale,
            Version);
    }

    private static void RequirePositiveFinite(Vector2 value, string parameter)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || value.X <= 0f || value.Y <= 0f)
            throw new ArgumentOutOfRangeException(parameter);
    }
}
