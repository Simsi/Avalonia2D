using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage85PublicApiTests
{
    private readonly record struct HealthComponent(int Value);

    [Fact]
    public void BuilderCreatesUnifiedEntityAndBuiltInComponentsWithoutStorePlumbing()
    {
        using var engine = Engine2D.CreateBuilder()
            .WithInitialCapacity(64)
            .WithComponentChangeJournalCapacity(256)
            .Build();

        var player = engine.Scene.CreateEntity("player", transform: new Transform2D(new Vector2(12f, 20f)));
        var sprite = player.AddSprite(SpriteDescriptor2D.Default with { Size = new Vector2(32f, 16f) });
        var shape = player.AddShape(new ShapeDescriptor2D { Size = new Vector2(8f), Position = new Vector2(4f, 3f) });
        var physics = player.AddPhysics(PhysicsBodyComponent2D.DynamicBox(new Vector2(32f, 16f)));
        var cameraEntity = engine.Scene.CreateEntity("camera");
        var camera = cameraEntity.AddCamera(new Camera2D { VirtualResolution = new Vector2(640f, 360f) }, makePrimary: true);
        var tilemapEntity = engine.Scene.CreateEntity("map");
        var tilemap = tilemapEntity.AddTilemap(new TileSet2D());
        var layer = tilemap.AddLayer("ground");
        player.Add(new HealthComponent(100));

        Assert.True(player.HasSprite);
        Assert.True(player.HasShape);
        Assert.True(player.HasPhysics);
        Assert.True(player.Has<HealthComponent>());
        Assert.Equal(100, player.Get<HealthComponent>().Value);
        Assert.Equal(player.Node, sprite.Descriptor.Node);
        Assert.Equal(new Vector2(8f), shape.Descriptor.Size);
        Assert.Equal(PhysicsBodyType2D.Dynamic, physics.Descriptor.BodyType);
        Assert.True(camera.IsPrimary);
        Assert.Same(camera.Value, engine.Scene.Camera);
        Assert.True(layer > 0);
    }


    [Fact]
    public void BuilderSnapshotsMutablePhysicsOptionsInsteadOfRetainingCallerState()
    {
        var options = new PhysicsWorldOptions2D { Gravity = new Vector2(0f, 321f) };
        using var engine = Engine2D.CreateBuilder().WithPhysics(options).Build();

        options.Gravity = new Vector2(999f, 999f);

        Assert.Equal(new Vector2(0f, 321f), engine.Options.Physics.Gravity);
        Assert.Equal(new Vector2(0f, 321f), engine.Advanced.Physics.Gravity);
    }

    [Fact]
    public void DestroyingParentCleansChildBuiltInsFromDenseStores()
    {
        using var engine = Engine2D.CreateBuilder().WithInitialCapacity(32).Build();
        var parent = engine.Scene.CreateEntity("parent");
        var child = parent.CreateChild("child");
        var sprite = child.AddSprite(SpriteDescriptor2D.Default with { Position = new Vector2(5f, 6f) });
        child.AddShape(new ShapeDescriptor2D());
        child.AddTilemap(new TileSet2D());
        engine.Advanced.Shapes.PublishChanges();

        Assert.Equal(1, engine.Advanced.Sprites.Count);
        Assert.Equal(1, engine.Advanced.Shapes.CaptureSnapshot().Shapes.Length);
        parent.Destroy();
        engine.Advanced.Shapes.PublishChanges();

        Assert.False(parent.IsAlive);
        Assert.False(child.IsAlive);
        Assert.False(sprite.IsAlive);
        Assert.Equal(0, engine.Advanced.Sprites.Count);
        Assert.Equal(0, engine.Advanced.Shapes.CaptureSnapshot().Shapes.Length);
    }

    [Fact]
    public void HighThroughputWriterCoalescesSeveralSpriteMutationsToOneJournalRecord()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.Scene.CreateEntity("hot");
        var sprite = entity.AddSprite();
        var before = engine.Advanced.Sprites.ChangeVersion;

        using (var writer = engine.Writers.BeginSpriteMutation())
        {
            writer.SetPosition(sprite.Handle, new Vector2(10f, 20f));
            writer.SetRotation(sprite.Handle, 0.25f);
            writer.SetOpacity(sprite.Handle, 0.5f);
        }

        Span<SpriteChangeRecord2D> changes = stackalloc SpriteChangeRecord2D[4];
        var read = engine.Advanced.Sprites.ReadChangesSince(before, changes);
        Assert.False(read.HasGap);
        Assert.Equal(1, read.Count);
        Assert.Equal(sprite.Handle, changes[0].Handle);
        Assert.True((changes[0].Kind & SpriteChangeKind2D.Transform) != 0);
        Assert.True((changes[0].Kind & SpriteChangeKind2D.Color) != 0);
    }

    [Fact]
    public void PostedAuthoringRunsOnSimulationOwnerBeforeFixedUpdate()
    {
        using var engine = Engine2D.CreateBuilder().WithMaximumPostedCommandsPerStep(8).Build();
        engine.Commands.Post(runtime => runtime.Scene.CreateEntity("posted").AddSprite());

        Assert.Equal(1, engine.Commands.PendingCount);
        Assert.Equal(1, engine.Advanced.World.ActiveNodeCount);
        var step = engine.Step(1d / 60d);

        Assert.Equal(1, step.PostedCommands.Executed);
        Assert.Equal(0, step.PostedCommands.Rejected);
        Assert.Equal(0, step.PostedCommands.Remaining);
        Assert.Equal(2, engine.Advanced.World.ActiveNodeCount);
        Assert.Equal(1, engine.Advanced.Sprites.Count);
    }


    [Fact]
    public void PostedCommandQueueIsCapacityBoundedWithoutTraversingTheConcurrentQueue()
    {
        using var engine = Engine2D.CreateBuilder()
            .WithMaximumQueuedCommands(2)
            .WithMaximumPostedCommandsPerStep(2)
            .Build();

        Assert.True(engine.Commands.TryPost(_ => { }));
        Assert.True(engine.Commands.TryPost(_ => { }));
        Assert.False(engine.Commands.TryPost(_ => { }));
        Assert.Throws<InvalidOperationException>(() => engine.Commands.Post(_ => { }));
        Assert.Equal(2, engine.Commands.PendingCount);

        var step = engine.Step(1d / 60d);
        Assert.Equal(2, step.PostedCommands.Executed);
        Assert.Equal(0, engine.Commands.PendingCount);
    }

    [Fact]
    public void ReleasedRuntimeRejectsDirectMutationUntilOwnershipIsClaimed()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        engine.ReleaseSimulationOwnership();
        Assert.Equal(0, engine.SimulationOwnerThreadId);
        Assert.Throws<InvalidOperationException>(() => engine.Scene.CreateEntity("illegal"));

        engine.ClaimSimulationOwnership();
        var entity = engine.Scene.CreateEntity("legal");
        Assert.True(entity.IsAlive);
    }

    [Fact]
    public void AnimationComponentTargetsSameEntitySpriteAndPublishesThroughNormalStep()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.Scene.CreateEntity("animated");
        var sprite = entity.AddSprite(SpriteDescriptor2D.Default with { Position = Vector2.Zero });
        var track = new AnimationTrack2D(AnimationProperty2D.Position, new[]
        {
            new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(Vector2.Zero)),
            new AnimationKeyframe2D(1f, AnimationValue2D.Vector2(new Vector2(10f, 0f)))
        });
        var clip = new AnimationClip2D("move", 1f, new[] { track }, loop: false);
        entity.AddAnimation(clip);

        engine.Step(0.5d);

        Assert.InRange(sprite.Position.X, 4.99f, 5.01f);
        Assert.True(engine.Advanced.Sprites.Statistics.PublicationVersion > 0);
    }


    [Fact]
    public void DisposeReclaimsAReleasedOwnershipUnitBeforeDestroyingPhysicsBindings()
    {
        var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.Scene.CreateEntity("body");
        entity.AddPhysics(PhysicsBodyComponent2D.DynamicBox(new Vector2(8f)));
        Assert.True(engine.Advanced.PhysicsComponents.BoundBodyCount > 0);

        engine.ReleaseSimulationOwnership();
        Assert.Equal(0, engine.SimulationOwnerThreadId);

        // Dispose must reclaim the released unit before PhysicsComponentSystem2D destroys bodies.
        engine.Dispose();
    }

    [Fact]
    public void CameraComponentCanReplacePrimaryCameraWithoutWorldRebuild()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var baselineStructure = engine.Advanced.World.StructureVersion;
        var entity = engine.Scene.CreateEntity("camera");
        var camera = entity.AddCamera(new Camera2D { Position = new Vector2(100f, 50f) });
        var afterEntityStructure = engine.Advanced.World.StructureVersion;

        camera.MakePrimary();
        Assert.Same(camera.Value, engine.Scene.Camera);
        Assert.Equal(afterEntityStructure, engine.Advanced.World.StructureVersion);
        Assert.True(afterEntityStructure > baselineStructure);
    }

    [Fact]
    public void FailedOwnershipReleaseRollsBackTheWholeSimulationOwnershipUnit()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.Scene.CreateEntity("writer-lock");
        _ = entity.AddSprite();
        var current = Environment.CurrentManagedThreadId;
        var writer = engine.Writers.BeginSpriteMutation();
        try
        {
            var failed = false;
            try
            {
                engine.ReleaseSimulationOwnership();
            }
            catch (InvalidOperationException)
            {
                failed = true;
            }

            Assert.True(failed);
            Assert.Equal(current, engine.Advanced.World.OwnerThreadId);
            Assert.Equal(current, engine.Advanced.Components.OwnerThreadId);
            Assert.Equal(current, engine.Advanced.Sprites.OwnerThreadId);
            Assert.Equal(current, engine.Advanced.Physics.OwnerThreadId);
        }
        finally
        {
            writer.Dispose();
        }
    }


    [Fact]
    public void CompetingStoreClaimCannotLeaveHighLevelOwnershipPartiallyClaimed()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        engine.ReleaseSimulationOwnership();

        using var claimed = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var foreignOwner = Task.Run(() =>
        {
            engine.Advanced.Physics.ClaimOwnership();
            claimed.Set();
            release.Wait(TimeSpan.FromSeconds(5));
            engine.Advanced.Physics.ReleaseOwnership();
        });

        Assert.True(claimed.Wait(TimeSpan.FromSeconds(2)));
        try
        {
            Assert.Throws<InvalidOperationException>(() => engine.ClaimSimulationOwnership());
            Assert.Equal(0, engine.Advanced.World.OwnerThreadId);
            Assert.Equal(0, engine.Advanced.Components.OwnerThreadId);
            Assert.Equal(0, engine.Advanced.Sprites.OwnerThreadId);
            Assert.NotEqual(0, engine.Advanced.Physics.OwnerThreadId);
        }
        finally
        {
            release.Set();
            Assert.True(foreignOwner.Wait(TimeSpan.FromSeconds(2)));
        }

        engine.ClaimSimulationOwnership();
        var current = Environment.CurrentManagedThreadId;
        Assert.Equal(current, engine.Advanced.World.OwnerThreadId);
        Assert.Equal(current, engine.Advanced.Components.OwnerThreadId);
        Assert.Equal(current, engine.Advanced.Sprites.OwnerThreadId);
        Assert.Equal(current, engine.Advanced.Physics.OwnerThreadId);
    }

    [Fact]
    public void DelayedDestroyedGenerationCannotDeleteBindingsOfReusedWorldSlot()
    {
        using var engine = Engine2D.CreateBuilder().WithInitialCapacity(16).Build();
        var original = engine.Scene.CreateEntity("original");
        _ = original.AddSprite(SpriteDescriptor2D.Default with { Tint = new Avalonia2D.Graphics.ColorRgba2D(1f, 0f, 0f, 1f) });
        var oldNode = original.Node;

        // Bypass the high-level lifetime synchronizer intentionally to exercise Advanced interop.
        engine.Advanced.World.DestroyNode(oldNode);
        var replacementNode = engine.Advanced.World.CreateNode("replacement").Handle;
        Assert.Equal(oldNode.Index, replacementNode.Index);
        Assert.NotEqual(oldNode, replacementNode);

        var replacement = engine.ResolveEntity(replacementNode);
        Assert.False(replacement.HasSprite);
        var replacementSprite = replacement.AddSprite(SpriteDescriptor2D.Default with
        {
            Tint = new Avalonia2D.Graphics.ColorRgba2D(0f, 1f, 0f, 1f)
        });
        Assert.True(replacementSprite.IsAlive);

        // Synchronization now consumes the delayed NodeDestroyed(old generation) record. It must
        // not purge the replacement generation's binding from the same sparse slot.
        engine.Step(1d / 60d);
        Assert.True(replacement.IsAlive);
        Assert.True(replacement.HasSprite);
        Assert.True(replacementSprite.IsAlive);
        Assert.Equal(replacementNode, replacementSprite.Descriptor.Node);
    }

}
