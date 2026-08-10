namespace Avalonia2D.Scene.World;

public sealed class Node2D
{
    internal Node2D(World2D world, NodeHandle2D handle)
    {
        World = world ?? throw new ArgumentNullException(nameof(world));
        Handle = handle;
    }

    public World2D World { get; }
    public NodeHandle2D Handle { get; }
    public bool IsAlive => World.IsAlive(Handle);

    public string? Name
    {
        get => World.GetName(Handle);
        set => World.SetName(Handle, value);
    }

    public Transform2D Transform
    {
        get => World.GetTransform(Handle);
        set => World.SetTransform(Handle, value);
    }

    public bool Enabled
    {
        get => World.GetEnabled(Handle);
        set => World.SetEnabled(Handle, value);
    }

    public NodeHandle2D Parent
    {
        get => World.GetParent(Handle);
        set => World.SetParent(Handle, value);
    }

    public Node2D CreateChild(string? name = null, Transform2D? transform = null)
        => World.CreateNode(name, Handle, transform);

    public NodeHandle2D[] GetChildren() => World.GetChildren(Handle);
    public void Destroy() => World.DestroyNode(Handle);
    public void EnqueueDestroy() => World.EnqueueDestroyNode(Handle);
    public void EnqueueTransform(Transform2D transform) => World.EnqueueSetTransform(Handle, transform);
    public void EnqueueParent(NodeHandle2D parent) => World.EnqueueSetParent(Handle, parent);
    public void EnqueueEnabled(bool enabled) => World.EnqueueSetEnabled(Handle, enabled);
    public void EnqueueName(string? name) => World.EnqueueSetName(Handle, name);

    public override string ToString() => Name is { Length: > 0 } name ? $"{name} ({Handle})" : Handle.ToString();
}
