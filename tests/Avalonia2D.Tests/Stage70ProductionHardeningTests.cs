using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Diagnostics.Profiling;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Composition;
using Avalonia2D.Serialization;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage70ProductionHardeningTests
{
    private struct MarkerComponent2D { public int Value; }

    private static ComponentCodec2D<MarkerComponent2D> Codec() => new(new ComponentTypeId2D("test.marker"), 1,
        static (writer, value) => { writer.WriteStartObject(); writer.WriteNumber("value", value.Value); writer.WriteEndObject(); },
        static (element, version) => version == 1 ? new MarkerComponent2D { Value = element.GetProperty("value").GetInt32() } : throw new InvalidDataException());

    [Fact]
    public void ComponentLifetimeTracksWorldStructuralChangesWithoutPerFrameMutation()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<MarkerComponent2D>(Codec());
        var entity = components.CreateEntity("owned");
        entity.Add(new MarkerComponent2D { Value = 3 });
        var version = components.GetChangeVersion<MarkerComponent2D>();
        Assert.Equal(0, components.SynchronizeLifetime());
        Assert.Equal(version, components.GetChangeVersion<MarkerComponent2D>());
        scene.World.DestroyNode(entity.Node);
        Assert.Equal(1, components.SynchronizeLifetime());
        Assert.True(components.GetChangeVersion<MarkerComponent2D>() > version);
    }

    [Fact]
    public void ComponentWorldOwnershipTransfersToSimulationThreadWithoutSharedMutation()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        var entity = components.CreateEntity("owned-component");
        entity.Add(new MarkerComponent2D { Value = 1 });
        components.ReleaseOwnership();
        Assert.Equal(0, components.OwnerThreadId);
        Assert.Throws<InvalidOperationException>(() => components.Count<MarkerComponent2D>());

        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                components.ClaimOwnership();
                entity.Set(new MarkerComponent2D { Value = 7 });
                Assert.Equal(7, entity.Get<MarkerComponent2D>().Value);
                components.ReleaseOwnership();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.Start();
        thread.Join();
        Assert.Null(failure);

        components.ClaimOwnership();
        Assert.Equal(7, entity.Get<MarkerComponent2D>().Value);
    }

    [Fact]
    public void ComponentChangeJournalReportsOnlyMutationsAndExplicitHistoryGap()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World, changeJournalCapacity: 16);
        var a = components.CreateEntity("a");
        var b = components.CreateEntity("b");
        a.Add(new MarkerComponent2D { Value = 1 });
        b.Add(new MarkerComponent2D { Value = 2 });
        Span<NodeHandle2D> initial = stackalloc NodeHandle2D[4];
        var first = components.ReadChanges<MarkerComponent2D>(0, initial);
        Assert.False(first.HistoryGap);
        Assert.Equal(2, first.WrittenCount);

        var version = first.CurrentVersion;
        a.Set(new MarkerComponent2D { Value = 3 });
        Span<NodeHandle2D> one = stackalloc NodeHandle2D[1];
        var delta = components.ReadChanges<MarkerComponent2D>(version, one);
        Assert.Equal(1, delta.WrittenCount);
        Assert.Equal(a.Node, one[0]);

        for (var i = 0; i < 20; i++) a.Set(new MarkerComponent2D { Value = 10 + i });
        Assert.True(components.ReadChanges<MarkerComponent2D>(version, one).HistoryGap);
    }

    [Fact]
    public void PhysicsComponentSynchronizationUsesMutationDeltaAfterInitialScan()
    {
        using var world = new World2D();
        using var components = new ComponentWorld2D(world, changeJournalCapacity: 64);
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero }, 64);
        using var binding = new PhysicsComponentSystem2D(components, physics);
        var entities = new ComponentEntity2D[32];
        for (var i = 0; i < entities.Length; i++)
        {
            entities[i] = components.CreateEntity($"body-{i}", transform: new Transform2D(new Vector2(i * 20f, 0f)));
            entities[i].Add(PhysicsBodyComponent2D.DynamicCircle(5f));
        }
        var initial = binding.Synchronize();
        Assert.True(initial.FullScan);
        Assert.Equal(32, initial.BodiesCreated);

        var changed = entities[7].Get<PhysicsBodyComponent2D>();
        changed.Material = new PhysicsMaterial2D(0.9f, 0.2f);
        entities[7].Set(changed);
        var delta = binding.Synchronize();
        Assert.False(delta.FullScan);
        Assert.False(delta.HistoryGap);
        Assert.Equal(1, delta.ChangeRecords);
        Assert.Equal(1, delta.BodiesRecreated);
        Assert.Equal(0, delta.BodiesCreated);
    }

    [Fact]
    public void PrefabFormatRoundTripsVersionedComponentPayloads()
    {
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        components.Register<MarkerComponent2D>(Codec());
        var entity = components.CreateEntity("template");
        entity.Add(new MarkerComponent2D { Value = 42 });
        scene.World.PublishSnapshot();
        var prefab = Prefab2D.Capture(scene, components, entity.Node);
        using var stream = new MemoryStream();
        prefab.Save(stream, false);
        stream.Position = 0;
        var loaded = Prefab2D.Load(stream);
        var clone = loaded.Instantiate(scene, components);
        Assert.Equal(42, components.Get<MarkerComponent2D>(clone).Value);
    }

    [Fact]
    public void SceneMigrationRegistryUpgradesSequentially()
    {
        var migrations = new SceneMigrationRegistry2D();
        migrations.Register(new VersionZeroToOne());
        var serializer = new SceneSerializer2D(migrations);
        using var scene = new Scene2D();
        using var components = new ComponentWorld2D(scene.World);
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"version\":0,\"nodes\":[]}"));
        var result = serializer.Load(scene, components, stream);
        Assert.Equal(0, result.LoadedNodeCount);
    }

    [Fact]
    public void ResourceInspectorReportsRetainedCpuBytesAndLifetime()
    {
        using var resources = new RhiResourceRegistry2D();
        var handle = resources.CreateBuffer(new RhiBufferDescriptor2D(256, RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination));
        var live = resources.CaptureStatistics();
        Assert.Equal(1, live.Buffers);
        Assert.Equal(0, live.RetainedCpuBytes);
        Assert.Equal(1, live.StreamingResources);
        Assert.Equal(256, live.LogicalGpuBytes);
        resources.Destroy(handle);
        Assert.Equal(0, resources.CaptureStatistics().TotalResources);
    }

    [Fact]
    public void RuntimeHealthCountsContextResetResizeAndBudgetFailure()
    {
        var health = new RuntimeHealthMonitor2D();
        health.ObserveFrame(1, 1, 800, 600);
        health.ObserveFrame(2, 1, 1024, 768);
        health.ObserveFrame(3, 2, 1024, 768);
        var summary = new FrameProfileSummary2D(1, 20, 20, 20, 20, 20, 20, 20, 20, 1024, 50, 100, 1);
        health.ObserveBudget(new PerformanceBudget2D(16, 16, 0, 10).Evaluate(summary));
        var snapshot = health.Snapshot();
        Assert.Equal(3, snapshot.ObservedFrames);
        Assert.Equal(1, snapshot.ResizeCount);
        Assert.Equal(1, snapshot.ContextResetCount);
        Assert.Equal(1, snapshot.PerformanceBudgetFailures);
    }

    [Fact]
    public void RhiResourceLifetimeSoakReturnsToZero()
    {
        using var resources = new RhiResourceRegistry2D();
        var handles = new RhiResourceHandle2D[256];
        for (var pass = 0; pass < 8; pass++)
        {
            for (var i = 0; i < handles.Length; i++) handles[i] = resources.CreateBuffer(new RhiBufferDescriptor2D(64 + i, RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination));
            Assert.Equal(handles.Length, resources.CaptureStatistics().Buffers);
            for (var i = handles.Length - 1; i >= 0; i--) resources.Destroy(handles[i]);
            var snapshot = resources.CaptureStatistics();
            Assert.Equal(0, snapshot.TotalResources);
            Assert.Equal(0, snapshot.RetainedCpuBytes);
        }
    }

    [Fact]
    public void DiagnosticBundleIsStructuredAndContainsLogs()
    {
        var sink = new RecentEngineLogSink2D(8);
        sink.Write(EngineLogEntry2D.Create(EngineLogLevel2D.Error, "hardening", "test failure", new InvalidOperationException("boom")));
        using var stream = new MemoryStream();
        new EngineDiagnosticBundle2D().AddSection("health", "ok").AddLogs(sink.Snapshot()).AddException(new ApplicationException("fatal")).Write(stream, "test-version");
        stream.Position = 0;
        using var document = JsonDocument.Parse(stream);
        Assert.Equal("Avalonia2D.Diagnostics", document.RootElement.GetProperty("format").GetString());
        Assert.Equal("test-version", document.RootElement.GetProperty("engineVersion").GetString());
        Assert.Equal(1, document.RootElement.GetProperty("logs").GetArrayLength());
        Assert.Equal(typeof(ApplicationException).FullName, document.RootElement.GetProperty("exception").GetProperty("type").GetString());
    }

    [Fact]
    public void PhysicsSoakRemainsFiniteAcrossRepeatedContactsAndSleepCycles()
    {
        using var world = new World2D();
        var ground = world.CreateNode("ground", transform: new Transform2D(new Vector2(0f, 160f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = new Vector2(0f, 180f),
            VelocityIterations = 8,
            PositionIterations = 4,
            SleepSeconds = 0.2f
        }, 64);
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(ground, new Vector2(600f, 30f)));
        var bodies = new PhysicsBodyHandle2D[24];
        for (var i = 0; i < bodies.Length; i++)
        {
            var x = (i % 6 - 2.5f) * 18f;
            var y = 120f - (i / 6) * 18f;
            var node = world.CreateNode($"body-{i}", transform: new Transform2D(new Vector2(x, y))).Handle;
            bodies[i] = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(node, new Vector2(14f, 14f), 1f));
        }

        for (var step = 0; step < 1800; step++) physics.Step(1f / 120f);

        foreach (var handle in bodies)
        {
            var body = physics.GetDescriptor(handle);
            Assert.True(float.IsFinite(body.Position.X));
            Assert.True(float.IsFinite(body.Position.Y));
            Assert.True(float.IsFinite(body.Rotation));
            Assert.True(float.IsFinite(body.LinearVelocity.X));
            Assert.True(float.IsFinite(body.LinearVelocity.Y));
        }
        Assert.InRange(physics.LastStatistics.BroadPhasePairs, 0, 512);
        Assert.InRange(physics.LastStatistics.Contacts, 0, 256);
    }

    private sealed class VersionZeroToOne : ISceneMigration2D
    {
        public int FromVersion => 0;
        public int ToVersion => 1;
        public JsonObject Migrate(JsonObject document)
        {
            document["format"] = "Avalonia2D.Scene";
            return document;
        }
    }
}
