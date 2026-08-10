using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;

namespace Avalonia2D.Engine;

/// <summary>
/// Explicit low-level escape hatch. Code using this surface opts into store/RHI-oriented contracts;
/// ordinary application code should prefer Engine2D.Scene and Entity2D components.
/// </summary>
public sealed class EngineAdvanced2D
{
    internal EngineAdvanced2D(
        Scene2D scene,
        ComponentWorld2D components,
        SpriteStore2D sprites,
        TextScene2D text,
        ShapeScene2D shapes,
        VectorScene2D vectors,
        AssetManager2D assets,
        PhysicsWorld2D physics,
        PhysicsComponentSystem2D physicsComponents,
        SceneSerializer2D serializer,
        SceneAssetReferenceTable2D assetReferences)
    {
        Scene = scene;
        Components = components;
        Sprites = sprites;
        Text = text;
        Shapes = shapes;
        Vectors = vectors;
        Assets = assets;
        Physics = physics;
        PhysicsComponents = physicsComponents;
        Serializer = serializer;
        AssetReferences = assetReferences;
    }

    public Scene2D Scene { get; }
    public World2D World => Scene.World;
    public ComponentWorld2D Components { get; }
    public SpriteStore2D Sprites { get; }
    public TextScene2D Text { get; }
    public ShapeScene2D Shapes { get; }
    public VectorScene2D Vectors { get; }
    public AssetManager2D Assets { get; }
    public PhysicsWorld2D Physics { get; }
    public PhysicsComponentSystem2D PhysicsComponents { get; }
    public SceneSerializer2D Serializer { get; }
    public SceneAssetReferenceTable2D AssetReferences { get; }
}
