using System.Numerics;
using System.Text.Json;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Editor.Tooling;
using Avalonia2D.Engine;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Scene.World;
using Avalonia2D.Serialization;

namespace Avalonia2D.Tests;

public sealed class Stage70PhysicsSerializationEditorTests
{
    private struct HealthComponent2D { public int Value; }

    private static ComponentCodec2D<HealthComponent2D> HealthCodec() => new(new ComponentTypeId2D("game.health"), 1,
        static (writer, value) => { writer.WriteStartObject(); writer.WriteNumber("value", value.Value); writer.WriteEndObject(); },
        static (element, version) => version == 1 ? new HealthComponent2D { Value = element.GetProperty("value").GetInt32() } : throw new InvalidDataException());

    [Fact]
    public void DenseComponentsSurviveSwapRemoveAndNodeGenerationReuse()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<HealthComponent2D>(HealthCodec());
        var first = components.CreateEntity("first");
        var second = components.CreateEntity("second");
        first.Add(new HealthComponent2D { Value = 10 });
        second.Add(new HealthComponent2D { Value = 20 });
        Assert.Equal(2, components.Count<HealthComponent2D>());
        Assert.True(first.Remove<HealthComponent2D>());
        Assert.Equal(20, second.Get<HealthComponent2D>().Value);
        scene.World.DestroyNode(second.Node);
        Assert.Equal(1, components.CollectGarbage());
        var reused = components.CreateEntity("reused");
        Assert.Equal(second.Node.Index, reused.Node.Index);
        Assert.False(reused.Has<HealthComponent2D>());
    }

    [Fact]
    public void VersionedSceneRoundTripKeepsHierarchyComponentsAndStableAssets()
    {
        using var source = new Scene2D();
        using var components = new ComponentWorld2D(source.World);
        components.Register<HealthComponent2D>(HealthCodec());
        var parent = components.CreateEntity("parent", transform: new Transform2D(new Vector2(4, 5)));
        var child = components.CreateEntity("child", parent.Node, new Transform2D(new Vector2(2, 3)));
        child.Add(new HealthComponent2D { Value = 77 });
        source.World.PublishSnapshot();
        var assets = new SceneAssetReferenceTable2D();
        assets.Set("hero", new StableAssetReference2D("texture", new ResourceKey2D("textures/hero.png")));
        var serializer = new SceneSerializer2D();
        using var stream = new MemoryStream();
        serializer.Save(source, components, stream, assets);
        stream.Position = 0;

        using var destination = new Scene2D();
        using var destinationComponents = new ComponentWorld2D(destination.World);
        destinationComponents.Register<HealthComponent2D>(HealthCodec());
        var loadedAssets = new SceneAssetReferenceTable2D();
        var result = serializer.Load(destination, destinationComponents, stream, loadedAssets);

        Assert.Equal(2, result.LoadedNodeCount);
        Assert.Equal(1, result.LoadedComponentCount);
        Assert.True(loadedAssets.TryGet("hero", out var asset));
        Assert.Equal("textures/hero.png", asset.Key.Value);
        var loadedChild = result.NodesByStableId["n00000002"];
        Assert.Equal(77, destinationComponents.Get<HealthComponent2D>(loadedChild).Value);
        Assert.Equal(new Vector2(2, 3), destination.World.GetTransform(loadedChild).Position);
    }

    [Fact]
    public void SceneSavePublishesLatestAuthoringMutations()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        scene.World.CreateNode("fresh", transform: new Transform2D(new Vector2(12, 34)));
        // Intentionally do not call PublishSnapshot/Step: Save must serialize current owner-thread state.
        using var stream = new MemoryStream();
        new SceneSerializer2D().Save(scene, components, stream);
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        var nodes = document.RootElement.GetProperty("nodes");
        Assert.Equal(1, nodes.GetArrayLength());
        var nodeEnumerator = nodes.EnumerateArray();
        Assert.True(nodeEnumerator.MoveNext());
        var node = nodeEnumerator.Current;
        Assert.Equal("fresh", node.GetProperty("name").GetString());
        var positionEnumerator = node.GetProperty("transform").GetProperty("position").EnumerateArray();
        Assert.True(positionEnumerator.MoveNext());
        Assert.Equal(12f, positionEnumerator.Current.GetSingle());
    }

    [Fact]
    public void PrefabCaptureAndInstantiatePublishLatestAuthoringState()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        var source = scene.World.CreateNode("source", transform: new Transform2D(new Vector2(7, 9))).Handle;
        // Capture must publish the just-created source even without Scene.Step.
        var prefab = Prefab2D.Capture(scene, components, source);
        var clone = prefab.Instantiate(scene, components, rootOverride: new Transform2D(new Vector2(50, 60)));
        using var lease = scene.AcquireSnapshot();
        Assert.Contains(lease.World.Span.ToArray(), node => node.Handle == clone && node.LocalTransform.Position == new Vector2(50, 60));
    }

    [Fact]
    public void AppendSceneLoadPreservesExistingStableAssetAliases()
    {
        using var source = new Scene2D();
        using var sourceComponents = new ComponentWorld2D(source.World);
        source.World.CreateNode("loaded");
        source.World.PublishSnapshot();
        var sourceAssets = new SceneAssetReferenceTable2D();
        sourceAssets.Set("loaded", new StableAssetReference2D("texture", new ResourceKey2D("textures/loaded.png")));
        var serializer = new SceneSerializer2D();
        using var stream = new MemoryStream();
        serializer.Save(source, sourceComponents, stream, sourceAssets);
        stream.Position = 0;

        using var destination = new Scene2D();
        using var destinationComponents = new ComponentWorld2D(destination.World);
        var destinationAssets = new SceneAssetReferenceTable2D();
        destinationAssets.Set("existing", new StableAssetReference2D("texture", new ResourceKey2D("textures/existing.png")));
        serializer.Load(destination, destinationComponents, stream, destinationAssets, SceneLoadMode2D.Append);

        Assert.True(destinationAssets.TryGet("existing", out var existing));
        Assert.Equal("textures/existing.png", existing.Key.Value);
        Assert.True(destinationAssets.TryGet("loaded", out var loaded));
        Assert.Equal("textures/loaded.png", loaded.Key.Value);
    }

    [Fact]
    public void AppendSceneLoadAllowsIdenticalStableAssetAliasButRejectsConflict()
    {
        using var source = new Scene2D();
        using var sourceComponents = new ComponentWorld2D(source.World);
        source.World.CreateNode("loaded");
        var reference = new StableAssetReference2D("texture", new ResourceKey2D("textures/shared.png"), new AssetContentId2D(1, 2));
        var sourceAssets = new SceneAssetReferenceTable2D();
        sourceAssets.Set("shared", reference);
        using var stream = new MemoryStream();
        new SceneSerializer2D().Save(source, sourceComponents, stream, sourceAssets, false);

        using var destination = new Scene2D();
        using var destinationComponents = new ComponentWorld2D(destination.World);
        var destinationAssets = new SceneAssetReferenceTable2D();
        destinationAssets.Set("shared", reference);
        stream.Position = 0;
        new SceneSerializer2D().Load(destination, destinationComponents, stream, destinationAssets, SceneLoadMode2D.Append);

        using var conflictScene = new Scene2D();
        using var conflictComponents = new ComponentWorld2D(conflictScene.World);
        var conflictingAssets = new SceneAssetReferenceTable2D();
        conflictingAssets.Set("shared", new StableAssetReference2D(reference.AssetType, reference.Key, new AssetContentId2D(9, 9)));
        stream.Position = 0;
        Assert.Throws<InvalidDataException>(() => new SceneSerializer2D().Load(conflictScene, conflictComponents, stream, conflictingAssets, SceneLoadMode2D.Append));
    }

    [Fact]
    public void ReplaceSceneLoadPreflightsComponentsBeforeDestroyingLiveScene()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        var existing = scene.World.CreateNode("existing").Handle;
        scene.World.PublishSnapshot();
        const string invalid = """
            {
              "version": 1,
              "format": "Avalonia2D.Scene",
              "assets": [],
              "nodes": [
                {
                  "id": "n00000001",
                  "parent": "root",
                  "name": "bad",
                  "enabled": true,
                  "transform": { "position": [0,0], "rotation": 0, "scale": [1,1], "pivot": [0,0] },
                  "components": [ { "type": "missing.codec", "version": 1, "data": {} } ]
                }
              ]
            }
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid));
        var serializer = new SceneSerializer2D();
        Assert.Throws<InvalidDataException>(() => serializer.Load(scene, components, stream, mode: SceneLoadMode2D.ReplaceChildren));
        Assert.True(scene.World.IsAlive(existing));
        Assert.Single(scene.World.GetChildren(scene.World.Root));
    }

    [Fact]
    public void PrefabCaptureInstantiatesSubtreeAndComponents()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<HealthComponent2D>(HealthCodec());
        var root = components.CreateEntity("enemy", transform: new Transform2D(new Vector2(1, 2)));
        var child = components.CreateEntity("weapon", root.Node, new Transform2D(new Vector2(3, 0)));
        child.Add(new HealthComponent2D { Value = 5 });
        scene.World.PublishSnapshot();
        var prefab = Prefab2D.Capture(scene, components, root.Node);
        var clone = prefab.Instantiate(scene, components, rootOverride: new Transform2D(new Vector2(100, 50)));
        Assert.Equal(new Vector2(100, 50), scene.World.GetTransform(clone).Position);
        var cloneChild = scene.World.GetChildren(clone).Single();
        Assert.Equal(5, components.Get<HealthComponent2D>(cloneChild).Value);
    }

    [Fact]
    public void PhysicsResolvesDynamicBoxAgainstStaticGroundAndPublishesOnlyMovedNode()
    {
        using var world = new World2D();
        var ground = world.CreateNode("ground", transform: new Transform2D(new Vector2(0, 50))).Handle;
        var box = world.CreateNode("box", transform: new Transform2D(new Vector2(0, 0))).Handle;
        world.PublishSnapshot();
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = new Vector2(0, 100), VelocityIterations = 8, PositionIterations = 4 });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(ground, new Vector2(200, 20)));
        var body = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(box, new Vector2(10, 10), 1f));
        var began = 0;
        physics.ContactChanged += (_, e) => { if (e.Phase == PhysicsContactPhase2D.Began) began++; };
        for (var i = 0; i < 240; i++) physics.Step(1f / 120f);
        var transform = world.GetTransform(box);
        Assert.InRange(transform.Position.Y, 34f, 41f);
        Assert.True(began > 0);
        Assert.True(physics.IsAlive(body));
        Assert.True(physics.LastStatistics.Contacts > 0);
        world.PublishSnapshot();
        Assert.True(world.LastPublicationStatistics.SnapshotPatchCount <= 2);
    }

    [Fact]
    public void PhysicsRaycastHitsRotatedBox()
    {
        using var world = new World2D();
        var node = world.CreateNode("box", transform: new Transform2D(new Vector2(10, 0), MathF.PI / 4f, Vector2.One, Vector2.Zero)).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(node, new Vector2(4, 4)));
        Assert.True(physics.Raycast(Vector2.Zero, Vector2.UnitX, 20f, out var hit));
        Assert.InRange(hit.Fraction, 0.3f, 0.6f);
        Assert.True(hit.Normal.LengthSquared() > 0.9f);
    }


    [Fact]
    public void PhysicsRaycastStartingInsideColliderReturnsFiniteNormal()
    {
        using var world = new World2D();
        var circleNode = world.CreateNode("circle", transform: new Transform2D(new Vector2(0, 0))).Handle;
        var boxNode = world.CreateNode("box", transform: new Transform2D(new Vector2(20, 0), MathF.PI / 6f, Vector2.One, Vector2.Zero)).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticCircle(circleNode, 5f));
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(boxNode, new Vector2(10, 8)));

        Assert.True(physics.Raycast(Vector2.Zero, Vector2.UnitX, 100f, out var circleHit));
        Assert.Equal(0f, circleHit.Fraction);
        Assert.True(float.IsFinite(circleHit.Normal.X) && float.IsFinite(circleHit.Normal.Y));
        Assert.InRange(circleHit.Normal.LengthSquared(), 0.99f, 1.01f);

        Assert.True(physics.Raycast(new Vector2(20, 0), Vector2.UnitY, 100f, out var boxHit));
        Assert.Equal(0f, boxHit.Fraction);
        Assert.True(float.IsFinite(boxHit.Normal.X) && float.IsFinite(boxHit.Normal.Y));
        Assert.InRange(boxHit.Normal.LengthSquared(), 0.99f, 1.01f);
    }

    [Fact]
    public void DestroyBodyEndsOnlyItsContactsAndPreservesUnrelatedPairHistory()
    {
        using var world = new World2D();
        var staticA = world.CreateNode("static-a", transform: new Transform2D(new Vector2(0, 0))).Handle;
        var dynamicA = world.CreateNode("dynamic-a", transform: new Transform2D(new Vector2(0, 0))).Handle;
        var staticB = world.CreateNode("static-b", transform: new Transform2D(new Vector2(100, 0))).Handle;
        var dynamicB = world.CreateNode("dynamic-b", transform: new Transform2D(new Vector2(100, 0))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(staticA, new Vector2(20, 20)) with { IsTrigger = true });
        var bodyA = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(dynamicA, new Vector2(10, 10), 1f) with { IsTrigger = true, AllowSleep = false });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(staticB, new Vector2(20, 20)) with { IsTrigger = true });
        var bodyB = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(dynamicB, new Vector2(10, 10), 1f) with { IsTrigger = true, AllowSleep = false });
        var events = new List<PhysicsContactEvent2D>();
        physics.ContactChanged += (_, e) => events.Add(e);

        physics.Step(1f / 120f);
        Assert.Equal(2, events.Count(e => e.Phase == PhysicsContactPhase2D.Began));
        events.Clear();

        physics.DestroyBody(bodyA);
        Assert.Contains(events, e => e.Phase == PhysicsContactPhase2D.Ended && (e.Contact.BodyA == bodyA || e.Contact.BodyB == bodyA));
        events.Clear();

        physics.Step(1f / 120f);
        Assert.DoesNotContain(events, e => e.Phase == PhysicsContactPhase2D.Began && (e.Contact.BodyA == bodyB || e.Contact.BodyB == bodyB));
        Assert.Contains(events, e => e.Phase == PhysicsContactPhase2D.Persisted && (e.Contact.BodyA == bodyB || e.Contact.BodyB == bodyB));
    }

    [Fact]
    public void ReplaceSceneLoadRejectsMalformedTransformBeforeMutatingLiveScene()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        var existing = scene.World.CreateNode("existing").Handle;
        const string invalid = """
            {
              "version": 1, "format": "Avalonia2D.Scene", "assets": [],
              "nodes": [
                { "id": "n1", "parent": "root", "enabled": true,
                  "transform": { "position": [0], "rotation": 0, "scale": [1,1], "pivot": [0,0] },
                  "components": [] }
              ]
            }
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid));
        Assert.Throws<InvalidDataException>(() => new SceneSerializer2D().Load(scene, components, stream));
        Assert.True(scene.World.IsAlive(existing));
        Assert.Single(scene.World.GetChildren(scene.World.Root));
    }

    [Fact]
    public void AppendSceneLoadRejectsAssetAliasCollisionWithoutOverwritingExistingReference()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        var assets = new SceneAssetReferenceTable2D();
        assets.Set("shared", new StableAssetReference2D("texture", new ResourceKey2D("existing.png")));
        const string incoming = """
            {
              "version": 1, "format": "Avalonia2D.Scene",
              "assets": [ { "alias": "shared", "type": "texture", "key": "incoming.png" } ],
              "nodes": []
            }
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(incoming));
        Assert.Throws<InvalidDataException>(() => new SceneSerializer2D().Load(scene, components, stream, assets, SceneLoadMode2D.Append));
        Assert.True(assets.TryGet("shared", out var preserved));
        Assert.Equal("existing.png", preserved.Key.Value);
    }


    [Fact]
    public void ReplaceSceneLoadRejectsInvalidPhysicsPayloadBeforeMutatingLiveScene()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<PhysicsBodyComponent2D>(PhysicsBodyComponent2D.CreateCodec());
        var existing = scene.World.CreateNode("existing").Handle;
        const string invalid = """
            {
              "version": 1, "format": "Avalonia2D.Scene", "assets": [],
              "nodes": [
                { "id": "n1", "parent": "root", "name": "bad", "enabled": true,
                  "transform": { "position": [0,0], "rotation": 0, "scale": [1,1], "pivot": [0,0] },
                  "components": [
                    { "type": "physics.body", "version": 1, "data": {
                      "type": "Dynamic", "shape": "Box", "radius": 0, "halfExtents": [4,4],
                      "velocity": [0,0], "angularVelocity": 0, "mass": 0,
                      "linearDamping": 0, "angularDamping": 0, "gravityScale": 1,
                      "friction": 0.5, "restitution": 0, "layer": 1, "mask": 4294967295,
                      "trigger": false, "sleep": true
                    } }
                  ]
                }
              ]
            }
            """;
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(invalid));
        Assert.Throws<InvalidDataException>(() => new SceneSerializer2D().Load(scene, components, stream));
        Assert.True(scene.World.IsAlive(existing));
        Assert.Single(scene.World.GetChildren(scene.World.Root));
    }

    [Fact]
    public void SceneSaveRejectsInvalidPhysicsAuthoringBeforeWritingPayload()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<PhysicsBodyComponent2D>(PhysicsBodyComponent2D.CreateCodec());
        var entity = components.CreateEntity("invalid-physics");
        var invalid = PhysicsBodyComponent2D.DynamicBox(new Vector2(8, 8), 1f);
        invalid.Mass = 0f;
        entity.Add(invalid);

        using var stream = new MemoryStream();
        Assert.Throws<ArgumentOutOfRangeException>(() => new SceneSerializer2D().Save(scene, components, stream));
    }

    [Fact]
    public void FrameProfilerComputesPercentilesAndBudgetGate()
    {
        var profiler = new FrameProfiler2D(32);
        for (var i = 1; i <= 20; i++) profiler.Add(new FrameProfileSample2D(i, i, i * 0.5, 64, 4, 20, i));
        var summary = profiler.Summarize();
        Assert.InRange(summary.CpuP95Milliseconds, 19, 20);
        Assert.Equal(64, summary.ManagedAllocatedBytesAverage);
        var result = new PerformanceBudget2D(12, 20, 21, 6, 10, 11, 64, 4, 20).Evaluate(summary);
        Assert.True(result.Passed);
        Assert.True(result.CpuP50Passed && result.CpuP95Passed && result.CpuP99Passed);
        Assert.True(result.GpuP50Passed && result.GpuP95Passed && result.GpuP99Passed);
        Assert.True(result.CommandsPassed);
    }

    [Fact]
    public void ProfilerDoesNotTreatUnavailableGpuTimerAsFastGpu()
    {
        var profiler = new FrameProfiler2D(16);
        for (var i = 0; i < 16; i++)
            profiler.Add(new FrameProfileSample2D(i, 2d, -1d, 0, 1, 4, i));

        var summary = profiler.Summarize();
        Assert.Equal(0, summary.GpuSampleCount);
        Assert.True(double.IsNaN(summary.GpuP95Milliseconds));
        Assert.False(new PerformanceBudget2D(3, 4, 5, 3, 4, 5, 0, 2, 8).Evaluate(summary).Passed);
        Assert.True(new PerformanceBudget2D(3, 4, 5, double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity, 0, 2, 8).Evaluate(summary).Passed);
    }

    [Fact]
    public void EditorUndoRedoUsesLiveWorldWithoutShadowScene()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var node = engine.Scene.CreateEntity("editable").Node;
        var editor = new EditorSession2D(engine);
        editor.SetTransform(node, new Transform2D(new Vector2(8, 9)));
        Assert.Equal(new Vector2(8, 9), engine.Advanced.World.GetTransform(node).Position);
        Assert.True(editor.Commands.Undo());
        Assert.Equal(Vector2.Zero, engine.Advanced.World.GetTransform(node).Position);
        Assert.True(editor.Commands.Redo());
        Assert.Equal(new Vector2(8, 9), engine.Advanced.World.GetTransform(node).Position);
    }


    [Fact]
    public void EditorCommandsPublishHierarchyImmediately()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var editor = new EditorSession2D(engine);
        var entity = editor.CreateEntity("new-node");

        var created = Assert.Single(editor.CaptureHierarchy().Where(item => item.Node == entity.Node));
        Assert.Equal("new-node", created.Name);

        editor.SetName(entity.Node, "renamed");
        var renamed = Assert.Single(editor.CaptureHierarchy().Where(item => item.Node == entity.Node));
        Assert.Equal("renamed", renamed.Name);

        Assert.True(editor.Commands.Undo());
        var undone = Assert.Single(editor.CaptureHierarchy().Where(item => item.Node == entity.Node));
        Assert.Equal("new-node", undone.Name);
    }

    [Fact]
    public void HighLevelEngineWorldWiresPhysicsComponentsAndSerialization()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        var entity = engine.Scene.CreateEntity("body", transform: new Transform2D(new Vector2(0, 0)));
        entity.AddPhysics(PhysicsBodyComponent2D.DynamicBox(new Vector2(8, 8)));
        engine.Step(1d / 60d);
        Assert.Equal(1, engine.Advanced.PhysicsComponents.BoundBodyCount);
        using var stream = new MemoryStream();
        engine.Save(stream);
        Assert.True(stream.Length > 64);
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        Assert.Equal("Avalonia2D.Scene", document.RootElement.GetProperty("format").GetString());
    }
}
