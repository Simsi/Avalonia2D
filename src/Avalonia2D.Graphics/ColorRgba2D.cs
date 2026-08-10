namespace Avalonia2D.Graphics;

public readonly record struct ColorRgba2D(float R, float G, float B, float A)
{
    public static ColorRgba2D Black => new(0f, 0f, 0f, 1f);
    public static ColorRgba2D White => new(1f, 1f, 1f, 1f);
    public static ColorRgba2D Transparent => new(0f, 0f, 0f, 0f);

    public ColorRgba2D Clamped()
        => new(Math.Clamp(R, 0f, 1f), Math.Clamp(G, 0f, 1f), Math.Clamp(B, 0f, 1f), Math.Clamp(A, 0f, 1f));
}
