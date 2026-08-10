using System.Numerics;

namespace Avalonia2D.Scene.World;

public readonly record struct Transform2D(Vector2 Position, float Rotation, Vector2 Scale, Vector2 Pivot)
{
    public static Transform2D Identity => new(Vector2.Zero, 0f, Vector2.One, Vector2.Zero);

    public Transform2D(Vector2 position)
        : this(position, 0f, Vector2.One, Vector2.Zero)
    {
    }

    public Matrix3x2 ToMatrix()
    {
        Validate();
        return Matrix3x2.CreateTranslation(-Pivot)
             * Matrix3x2.CreateScale(Scale)
             * Matrix3x2.CreateRotation(Rotation)
             * Matrix3x2.CreateTranslation(Position);
    }

    public Transform2D WithPosition(Vector2 value) => this with { Position = value };
    public Transform2D WithRotation(float value) => this with { Rotation = value };
    public Transform2D WithScale(Vector2 value) => this with { Scale = value };
    public Transform2D WithPivot(Vector2 value) => this with { Pivot = value };

    public void Validate()
    {
        if (!IsFinite(Position) || !float.IsFinite(Rotation) || !IsFinite(Scale) || !IsFinite(Pivot))
            throw new ArgumentOutOfRangeException(nameof(Transform2D), "Transform values must be finite.");
    }

    private static bool IsFinite(Vector2 value) => float.IsFinite(value.X) && float.IsFinite(value.Y);
}

/// <summary>A prevalidated owner-thread transform mutation used to amortize World2D synchronization locks.</summary>
public readonly record struct WorldTransformUpdate2D(NodeHandle2D Node, Transform2D Transform);
