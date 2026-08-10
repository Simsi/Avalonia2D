using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Render2D.Shapes;

public enum ShapeKind2D : byte { Rectangle = 1, RoundedRectangle = 2, Ellipse = 3, Capsule = 4 }

public readonly record struct ShapeHandle2D(uint SceneId, int Index, uint Generation)
{
    public bool IsValid => SceneId != 0 && Index >= 0 && Generation != 0;
    public static ShapeHandle2D Invalid => default;
}

public sealed record ShapeDescriptor2D
{
    public ShapeKind2D Kind { get; init; } = ShapeKind2D.Rectangle;
    public Vector2 Position { get; init; }
    public Vector2 Size { get; init; } = Vector2.One;
    public float Rotation { get; init; }
    public Vector2 Pivot { get; init; } = new(0.5f);
    public float CornerRadius { get; init; }
    public float StrokeWidth { get; init; }
    public float EdgeSoftnessPixels { get; init; } = 1f;
    public ColorRgba2D Fill { get; init; } = ColorRgba2D.White;
    public ColorRgba2D Stroke { get; init; } = ColorRgba2D.Transparent;
    public int Layer { get; init; }
    public int OrderInLayer { get; init; }
    public bool Visible { get; init; } = true;
    /// <summary>Optional structural scene-node binding. Engine2D always binds built-in shapes to their owning entity.</summary>
    public NodeHandle2D Node { get; init; }

    public void Validate()
    {
        if (!Enum.IsDefined(Kind)) throw new ArgumentOutOfRangeException(nameof(Kind));
        if (!IsFinite(Position) || !IsFinite(Size) || !IsFinite(Pivot) || Size.X <= 0f || Size.Y <= 0f || !float.IsFinite(Rotation)) throw new ArgumentOutOfRangeException(nameof(Size));
        if (!float.IsFinite(CornerRadius) || CornerRadius < 0f || CornerRadius > MathF.Min(Size.X, Size.Y) * 0.5f) throw new ArgumentOutOfRangeException(nameof(CornerRadius));
        if (!float.IsFinite(StrokeWidth) || StrokeWidth < 0f || StrokeWidth > MathF.Min(Size.X, Size.Y) * 0.5f) throw new ArgumentOutOfRangeException(nameof(StrokeWidth));
        if (!float.IsFinite(EdgeSoftnessPixels) || EdgeSoftnessPixels < 0.25f || EdgeSoftnessPixels > 8f) throw new ArgumentOutOfRangeException(nameof(EdgeSoftnessPixels));
        ValidateColor(Fill); ValidateColor(Stroke);
    }
    private static bool IsFinite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    private static void ValidateColor(ColorRgba2D c) { if (!float.IsFinite(c.R)||!float.IsFinite(c.G)||!float.IsFinite(c.B)||!float.IsFinite(c.A)) throw new ArgumentOutOfRangeException(nameof(c)); }
}

public readonly record struct ShapeSnapshot2D(ShapeHandle2D Handle, ShapeDescriptor2D Descriptor, ulong StableSequence);
public readonly record struct ShapeRendererStatistics2D(int ShapeCount, int DrawCalls, int UploadedBytes, long RetainedGpuBytes);
