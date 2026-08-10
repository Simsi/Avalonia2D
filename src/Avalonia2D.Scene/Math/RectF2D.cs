using System.Numerics;

namespace Avalonia2D.Scene.Math;

public readonly record struct RectF2D(float X, float Y, float Width, float Height)
{
    public float Left => X;
    public float Top => Y;
    public float Right => X + Width;
    public float Bottom => Y + Height;
    public Vector2 Position => new(X, Y);
    public Vector2 Size => new(Width, Height);
    public bool IsEmpty => Width <= 0f || Height <= 0f;

    public bool Contains(Vector2 point)
        => point.X >= Left && point.X <= Right && point.Y >= Top && point.Y <= Bottom;
}
