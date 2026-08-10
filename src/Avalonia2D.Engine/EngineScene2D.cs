using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Engine;

/// <summary>Entity-oriented scene façade. It never scans the world to implement component lookup.</summary>
public sealed class EngineScene2D
{
    private readonly Engine2D _engine;

    internal EngineScene2D(Engine2D engine) => _engine = engine;

    public Entity2D Root => _engine.ResolveEntity(_engine.Advanced.World.Root);
    public Camera2D Camera => _engine.Advanced.Scene.Camera;

    public Entity2D CreateEntity(string? name = null, Entity2D parent = default, Transform2D? transform = null)
        => _engine.CreateEntity(name, parent, transform);

    public Entity2D Resolve(NodeHandle2D handle) => _engine.ResolveEntity(handle);

    public void SetPrimaryCamera(CameraComponent2D camera) => _engine.SetPrimaryCamera(camera);
}
