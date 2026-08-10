using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Graphics;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Demo.Scenes;

/// <summary>
/// Canonical Stage 8.5 authoring sample. The existing showcase keeps the 100k Stage 8.4 workload
/// as a performance regression gate; new applications should start from this Engine2D API shape.
/// </summary>
public static class Stage85EngineApiExample2D
{
    public static Engine2D Create()
    {
        var engine = Engine2D.CreateBuilder()
            .WithInitialCapacity(4096)
            .WithMaximumPostedCommandsPerStep(2048)
            .Build();

        var cameraEntity = engine.Scene.CreateEntity("Main Camera");
        cameraEntity.AddCamera(new Camera2D
        {
            VirtualResolution = new Vector2(1280f, 720f),
            PixelSnapping = true
        }, makePrimary: true);

        var player = engine.Scene.CreateEntity("Player", transform: new Transform2D(new Vector2(320f, 240f)));
        var sprite = player.AddSprite(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(64f),
            Tint = new ColorRgba2D(0.35f, 0.75f, 1f, 1f)
        });
        player.AddPhysics(PhysicsBodyComponent2D.DynamicBox(new Vector2(64f)));

        var pulse = new AnimationTrack2D(AnimationProperty2D.Opacity, new[]
        {
            new AnimationKeyframe2D(0f, AnimationValue2D.Float(1f)),
            new AnimationKeyframe2D(0.5f, AnimationValue2D.Float(0.55f)),
            new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
        });
        player.AddAnimation(new AnimationClip2D("pulse", 1f, new[] { pulse }));

        engine.Scene.CreateEntity("Backdrop").AddShape(new ShapeDescriptor2D
        {
            Position = new Vector2(640f, 360f),
            Size = new Vector2(1180f, 620f),
            Fill = new ColorRgba2D(0.04f, 0.07f, 0.12f, 1f),
            Layer = -100
        });

        var map = engine.Scene.CreateEntity("World").AddTilemap(new TileSet2D(), new TilemapOptions2D
        {
            ChunkSize = 32,
            TileSize = new Vector2(32f)
        });
        map.RenderLayer = -50;
        map.AddLayer("Ground", order: 0);

        // Cross-thread UI/network code uses engine.Commands.Post(...). Simulation hot loops use
        // engine.Writers.BeginSpriteMutation() and raw SpriteHandle2D values instead of object wrappers.
        _ = sprite;
        return engine;
    }
}
