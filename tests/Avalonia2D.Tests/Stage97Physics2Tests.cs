using System.Numerics;
using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage97Physics2Tests
{
    [Fact]
    public void FixtureBodiesSupportPolygonCapsuleChainAndFilteredTreeQueries()
    {
        using var world = new World2D();
        var compoundNode = world.CreateNode("compound", transform: new Transform2D(new Vector2(10f, 10f))).Handle;
        var chainNode = world.CreateNode("chain", transform: new Transform2D(new Vector2(0f, 30f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });

        var polygon = new PhysicsFixtureDescriptor2D(
            ColliderShape2D.Polygon(new Vector2[] { new(-4f, -3f), new(4f, -3f), new(5f, 2f), new(0f, 5f), new(-5f, 2f) }),
            PhysicsMaterial2D.Default,
            CollisionLayer: 1u << 3,
            CollisionMask: uint.MaxValue,
            Density: 1f);
        var capsule = new PhysicsFixtureDescriptor2D(
            ColliderShape2D.Capsule(new Vector2(-7f, 0f), new Vector2(7f, 0f), 2f),
            PhysicsMaterial2D.Default,
            CollisionLayer: 1u << 3,
            CollisionMask: uint.MaxValue,
            Density: 0.5f);
        var compound = physics.CreateBody(PhysicsBodyDescriptor2D.Dynamic(compoundNode, new[] { polygon, capsule }, 3f));
        physics.CreateBody(PhysicsBodyDescriptor2D.Static(chainNode,
        new PhysicsFixtureDescriptor2D[]
        {
            new(
                ColliderShape2D.Chain(new Vector2[] { new(-40f, 0f), Vector2.Zero, new(40f, -4f) }, oneSided: true, radius: 0.25f),
                PhysicsMaterial2D.Default,
                CollisionLayer: 1u << 5,
                CollisionMask: uint.MaxValue)
        }));

        Span<PhysicsFixtureHandle2D> fixtures = stackalloc PhysicsFixtureHandle2D[4];
        Assert.Equal(2, physics.CopyFixtures(compound, fixtures));
        Assert.True(physics.IsAlive(fixtures[0]));
        Assert.True(physics.IsAlive(fixtures[1]));

        Span<PhysicsBodyHandle2D> hits = stackalloc PhysicsBodyHandle2D[8];
        Assert.Equal(1, physics.OverlapAabb(new Vector2(0f), new Vector2(20f), hits, 1u << 3));
        Assert.Equal(compound, hits[0]);
        Assert.Equal(0, physics.OverlapAabb(new Vector2(0f), new Vector2(20f), hits, 1u << 5));
        Assert.Equal(3, physics.FixtureCount);
        Assert.Equal(3, physics.Step(1f / 120f).BroadPhaseProxies);
    }

    [Fact]
    public void ShapeCastAndRaycastResolveFixtureLevelGeometry()
    {
        using var world = new World2D();
        var wallNode = world.CreateNode("wall", transform: new Transform2D(new Vector2(20f, 0f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        var wall = physics.CreateBody(PhysicsBodyDescriptor2D.Static(wallNode,
        new PhysicsFixtureDescriptor2D[]
        {
            new(
                ColliderShape2D.Polygon(new Vector2[] { new(-1f, -10f), new(1f, -10f), new(1f, 10f), new(-1f, 10f) }),
                PhysicsMaterial2D.Default,
                CollisionLayer: 4u,
                CollisionMask: uint.MaxValue)
        }));

        Assert.True(physics.Raycast(Vector2.Zero, Vector2.UnitX, 100f, out var ray, 4u));
        Assert.Equal(wall, ray.Body);
        Assert.True(ray.Fixture.IsValid);
        Assert.InRange(ray.Fraction, 0.18f, 0.22f);

        Assert.True(physics.ShapeCast(ColliderShape2D.Circle(2f), Vector2.Zero, 0f, new Vector2(40f, 0f), out var cast, 4u));
        Assert.Equal(wall, cast.Body);
        Assert.True(cast.Fixture.IsValid);
        Assert.InRange(cast.Fraction, 0.35f, 0.55f);
    }

    [Fact]
    public void RaycastTieBreaksByStableFixtureSlotAndShapeCastIncludesEndpointTouch()
    {
        using var world = new World2D();
        var firstNode = world.CreateNode("first", transform: new Transform2D(new Vector2(10f, 0f))).Handle;
        var secondNode = world.CreateNode("second", transform: new Transform2D(new Vector2(10f, 0f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        var first = physics.CreateBody(PhysicsBodyDescriptor2D.StaticCircle(firstNode, 1f));
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticCircle(secondNode, 1f));
        Span<PhysicsFixtureHandle2D> fixtures = stackalloc PhysicsFixtureHandle2D[1];
        Assert.Equal(1, physics.CopyFixtures(first, fixtures));

        Assert.True(physics.Raycast(Vector2.Zero, Vector2.UnitX, 20f, out var ray));
        Assert.Equal(fixtures[0], ray.Fixture);

        // The moving circle touches the first target exactly at t=1. Endpoint hits are part of the cast interval.
        using var endpointWorld = new World2D();
        var wallNode = endpointWorld.CreateNode("wall", transform: new Transform2D(new Vector2(10f, 0f))).Handle;
        using var endpointPhysics = new PhysicsWorld2D(endpointWorld, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        endpointPhysics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(wallNode, new Vector2(2f, 2f)));
        Assert.True(endpointPhysics.ShapeCast(ColliderShape2D.Circle(1f), Vector2.Zero, 0f, new Vector2(8f, 0f), out var endpoint));
        Assert.InRange(endpoint.Fraction, 0.99999f, 1f);
    }

    [Fact]
    public void OffsetCapsuleUsesParallelAxisInertiaAboutBodyOrigin()
    {
        using var world = new World2D();
        var centeredNode = world.CreateNode("centered").Handle;
        var offsetNode = world.CreateNode("offset", transform: new Transform2D(new Vector2(100f, 0f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero });
        var centeredFixture = new PhysicsFixtureDescriptor2D(ColliderShape2D.Capsule(new Vector2(-1f, 0f), new Vector2(1f, 0f), 1f), PhysicsMaterial2D.Default);
        var offsetFixture = new PhysicsFixtureDescriptor2D(ColliderShape2D.Capsule(new Vector2(9f, 0f), new Vector2(11f, 0f), 1f), PhysicsMaterial2D.Default);
        var centered = physics.CreateBody(PhysicsBodyDescriptor2D.Dynamic(centeredNode, new[] { centeredFixture }, 1f));
        var offset = physics.CreateBody(PhysicsBodyDescriptor2D.Dynamic(offsetNode, new[] { offsetFixture }, 1f));

        physics.AddImpulse(centered, Vector2.UnitY, new Vector2(1f, 0f));
        physics.AddImpulse(offset, Vector2.UnitY, new Vector2(101f, 0f));
        var centeredAngular = MathF.Abs(physics.GetDescriptor(centered).AngularVelocity);
        var offsetAngular = MathF.Abs(physics.GetDescriptor(offset).AngularVelocity);

        Assert.True(centeredAngular > offsetAngular * 10f, $"Expected offset-collider inertia to reduce angular response: centered={centeredAngular}, offset={offsetAngular}.");
    }

    [Fact]
    public void ContinuousBodyStopsAtThinWallAndReportsToi()
    {
        using var world = new World2D();
        var wallNode = world.CreateNode("thin-wall", transform: new Transform2D(new Vector2(15f, 0f))).Handle;
        var bulletNode = world.CreateNode("bullet", transform: new Transform2D(Vector2.Zero)).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = Vector2.Zero,
            MaxTranslationPerStep = 1000f,
            CcdIterations = 16,
            VelocityIterations = 8,
            PositionIterations = 4
        });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(wallNode, new Vector2(1f, 30f)));
        var bullet = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicCircle(bulletNode, 1f, 1f) with
        {
            LinearVelocity = new Vector2(1200f, 0f),
            Continuous = true,
            AllowSleep = false
        });

        var stats = physics.Step(1f / 60f);
        var transform = world.GetTransform(bulletNode);
        Assert.True(physics.IsAlive(bullet));
        Assert.True(stats.ToiEvents > 0);
        Assert.InRange(transform.Position.X, 0f, 15f);
    }

    [Fact]
    public void PersistentContactsWarmStartAndDistanceJointParticipatesInSolver()
    {
        using var world = new World2D();
        var groundNode = world.CreateNode("ground", transform: new Transform2D(new Vector2(0f, 20f))).Handle;
        var firstNode = world.CreateNode("first", transform: new Transform2D(new Vector2(-5f, 12f))).Handle;
        var secondNode = world.CreateNode("second", transform: new Transform2D(new Vector2(5f, 12f))).Handle;
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D
        {
            Gravity = new Vector2(0f, 120f),
            VelocityIterations = 10,
            PositionIterations = 5,
            WarmStarting = true
        });
        physics.CreateBody(PhysicsBodyDescriptor2D.StaticBox(groundNode, new Vector2(100f, 4f)));
        var first = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(firstNode, new Vector2(4f), 1f) with { AllowSleep = false });
        var second = physics.CreateBody(PhysicsBodyDescriptor2D.DynamicBox(secondNode, new Vector2(4f), 1f) with { AllowSleep = false });
        var joint = physics.CreateJoint(PhysicsJointDescriptor2D.Distance(first, second, Vector2.Zero, Vector2.Zero, 10f));
        physics.AddImpulse(second, new Vector2(20f, 0f));

        var sawWarmStart = false;
        PhysicsStepStatistics2D stats = default;
        for (var i = 0; i < 180; i++)
        {
            stats = physics.Step(1f / 120f);
            sawWarmStart |= stats.WarmStartedContacts > 0;
        }

        Assert.True(physics.IsAlive(joint));
        Assert.Equal(1, stats.JointConstraints);
        Assert.True(sawWarmStart);
        var distance = Vector2.Distance(world.GetTransform(firstNode).Position, world.GetTransform(secondNode).Position);
        Assert.InRange(distance, 7.5f, 12.5f);
    }

    [Fact]
    public void PhysicsPublishesDynamicTransformsInOneBulkWorldMutation()
    {
        using var world = new World2D();
        var nodes = new NodeHandle2D[32];
        using var physics = new PhysicsWorld2D(world, new PhysicsWorldOptions2D { Gravity = Vector2.Zero }, initialCapacity: 64);
        for (var i = 0; i < nodes.Length; i++)
        {
            nodes[i] = world.CreateNode($"body-{i}", transform: new Transform2D(new Vector2(i * 10f, 0f))).Handle;
            physics.CreateBody(PhysicsBodyDescriptor2D.DynamicCircle(nodes[i], 1f) with
            {
                LinearVelocity = new Vector2(0f, i + 1f),
                AllowSleep = false
            });
        }

        var stats = physics.Step(1f / 60f);
        Assert.Equal(nodes.Length, stats.PublishedNodeTransforms);
        for (var i = 0; i < nodes.Length; i++) Assert.True(world.GetTransform(nodes[i]).Position.Y > 0f);
    }
}
