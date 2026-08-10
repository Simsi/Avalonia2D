using System.Numerics;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Scene.Cameras;

public readonly record struct CameraView2D(
    Matrix3x2 WorldToLogical,
    Matrix3x2 LogicalToWorld,
    Matrix3x2 WorldToPixels,
    Matrix3x2 PixelsToWorld,
    RectF2D LogicalContentRect,
    RectF2D PixelContentRect,
    Vector2 LogicalViewportSize,
    Vector2 PixelViewportSize,
    float DeviceScale,
    long CameraVersion)
{
    public Vector2 WorldToLogicalPoint(Vector2 world) => Vector2.Transform(world, WorldToLogical);
    public Vector2 LogicalToWorldPoint(Vector2 logical) => Vector2.Transform(logical, LogicalToWorld);
    public Vector2 WorldToPixelPoint(Vector2 world) => Vector2.Transform(world, WorldToPixels);
    public Vector2 PixelToWorldPoint(Vector2 pixel) => Vector2.Transform(pixel, PixelsToWorld);
}
