namespace Avalonia2D.Scene.World;

public readonly record struct NodeHandle2D(uint WorldId, int Index, uint Generation)
{
    public static NodeHandle2D Invalid => default;
    public bool IsValid => WorldId != 0 && Index >= 0 && Generation != 0;

    public override string ToString()
        => IsValid ? $"node:{WorldId}/{Index}@{Generation}" : "node:invalid";
}
