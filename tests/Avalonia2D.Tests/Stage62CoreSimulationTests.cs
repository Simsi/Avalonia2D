using System.Numerics;
using Avalonia2D.Core.Hosting;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage62CoreSimulationTests
{
    [Fact]
    public void CommandRecorderReusesStorageAndHasNoBoxedPayloadProperty()
    {
        using var resources = new RhiResourceRegistry2D();
        var encoder = new RhiCommandEncoder2D(resources);

        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black))) { }
        var first = encoder.Finish();
        var commandCapacity = encoder.CommandCapacity;
        var referenceCapacity = encoder.ReferenceCapacity;

        encoder.Reset();
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black))) { }
        var second = encoder.Finish();

        Assert.Equal(first.CommandCount, second.CommandCount);
        Assert.Equal(commandCapacity, encoder.CommandCapacity);
        Assert.Equal(referenceCapacity, encoder.ReferenceCapacity);
        Assert.Null(typeof(RhiCommand2D).GetProperty("Payload"));
        Assert.True(typeof(RhiRenderPassEncoder2D).IsByRefLike);
    }

    [Fact]
    public void AutomaticSimulationUsesDedicatedWorkerOutsideBrowser()
    {
        using var host = new SimulationHost2D();
        if (OperatingSystem.IsBrowser())
            Assert.Equal(SimulationExecutionMode2D.Cooperative, host.ResolvedMode);
        else
            Assert.Equal(SimulationExecutionMode2D.DedicatedThread, host.ResolvedMode);
    }

    [Fact]
    public void DedicatedSimulationCanStopFromItsOwnFixedUpdateCallback()
    {
        using var stopped = new ManualResetEventSlim(false);
        using var host = new SimulationHost2D(mode: SimulationExecutionMode2D.DedicatedThread)
        {
            FixedUpdatesPerSecond = 240d
        };
        host.FixedUpdate += (_, _) =>
        {
            host.Stop();
            stopped.Set();
        };

        host.Start();

        Assert.True(stopped.Wait(TimeSpan.FromSeconds(2)));
        Assert.True(SpinWait.SpinUntil(() => !host.CaptureSnapshot().WorkerAlive, TimeSpan.FromSeconds(2)));
        Assert.False(host.IsRunning);
    }

    [Fact]
    public void SpriteCommandsCrossOwnershipBoundaryAndFlushOnOwner()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle();
        store.EnqueueSetTransform(sprite, new Vector2(10f, 20f), new Vector2(4f, 5f), 0.25f, new Vector2(0.5f));

        var result = store.FlushCommands();

        Assert.Equal(1, result.Applied);
        Assert.Equal(0, result.Rejected);
        Assert.Equal(0, result.Remaining);
        Assert.Equal(new Vector2(10f, 20f), store.GetDescriptor(sprite).Position);
    }

    [Fact]
    public void MovingOneWorldNodePatchesOnlyItsAttachedSprites()
    {
        using var world = new World2D(16);
        var left = world.CreateNode("left").Handle;
        var right = world.CreateNode("right").Handle;
        Assert.True(world.PublishSnapshot());

        using var sprites = new SpriteStore2D(16);
        for (var i = 0; i < 4; i++)
            sprites.CreateHandle(SpriteDescriptor2D.Default with { Node = left, Position = new Vector2(i * 2f, 0f), OrderInLayer = i });
        for (var i = 0; i < 4; i++)
            sprites.CreateHandle(SpriteDescriptor2D.Default with { Node = right, Position = new Vector2(i * 2f, 20f), OrderInLayer = i + 4 });
        Assert.True(sprites.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(2048f), PixelSnapping = false };
        using (var initialWorld = world.AcquireSnapshot())
        using (var initialSprites = sprites.AcquireSnapshot())
        {
            planner.BeginFrame(in initialWorld);
            planner.ApplySnapshot(initialSprites);
            var first = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));
            Assert.Equal(8, first.InstanceCount);
            Assert.True(first.StructureChanged);
        }

        world.SetTransform(left, new Transform2D(new Vector2(1f, 1f), 0f, Vector2.One, Vector2.Zero));
        Assert.True(world.PublishSnapshot());
        using var changedWorld = world.AcquireSnapshot();
        using var unchangedSprites = sprites.AcquireSnapshot();
        planner.BeginFrame(in changedWorld);
        Assert.False(planner.LastWorldLookupFullScan);
        Assert.Equal(1, planner.LastWorldLookupSlotCount);
        planner.ApplySnapshot(unchangedSprites);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.False(patched.StructureChanged);
        Assert.Equal(4, patched.PatchedInstanceCount);
    }

    [Fact]
    public void WorldRenderChangeJournalAggregatesSkippedPublications()
    {
        using var world = new World2D(16);
        var left = world.CreateNode("left").Handle;
        var right = world.CreateNode("right").Handle;
        Assert.True(world.PublishSnapshot());
        using var baseline = world.AcquireSnapshot();
        var baselinePublication = baseline.PublicationVersion;

        world.SetTransform(left, new Transform2D(new Vector2(3f, 0f), 0f, Vector2.One, Vector2.Zero));
        Assert.True(world.PublishSnapshot());
        world.SetName(right, "right-renamed");
        Assert.True(world.PublishSnapshot());

        using var latest = world.AcquireSnapshot();
        Span<int> slots = stackalloc int[8];
        var changes = latest.ReadChangedSlotsSince(baselinePublication, slots);

        Assert.False(changes.HasGap);
        Assert.False(changes.Truncated);
        Assert.Equal(latest.PublicationVersion, changes.LatestPublicationVersion);
        Assert.Equal(2, changes.Count);
        Assert.Contains(left.Index, slots[..changes.Count].ToArray());
        Assert.Contains(right.Index, slots[..changes.Count].ToArray());
    }

    [Fact]
    public void WorldTransformUpdateTouchesAffectedSubtreeNotUnrelatedSibling()
    {
        using var world = new World2D(16);
        var parent = world.CreateNode("parent").Handle;
        var child = world.CreateNode("child", parent).Handle;
        var sibling = world.CreateNode("sibling").Handle;
        Assert.True(world.PublishSnapshot());
        using var before = world.AcquireSnapshot();
        Assert.True(before.TryGet(child, out var childBefore));
        Assert.True(before.TryGet(sibling, out var siblingBefore));

        world.SetTransform(parent, new Transform2D(new Vector2(5f, 0f), 0f, Vector2.One, Vector2.Zero));
        Assert.True(world.PublishSnapshot());
        using var after = world.AcquireSnapshot();
        Assert.True(after.TryGet(child, out var childAfter));
        Assert.True(after.TryGet(sibling, out var siblingAfter));

        Assert.True(childAfter.WorldVersion > childBefore.WorldVersion);
        Assert.Equal(siblingBefore.WorldVersion, siblingAfter.WorldVersion);
        Assert.Equal(2, world.LastPublicationStatistics.TransformVisitedNodeCount);
        Assert.Equal(2, world.LastPublicationStatistics.SnapshotPatchCount);
        Assert.False(world.LastPublicationStatistics.FullSnapshot);
    }

    [Fact]
    public void NestedDirtyRootsCollapseToHighestChangedAncestor()
    {
        using var world = new World2D(16);
        var parent = world.CreateNode("parent").Handle;
        var child = world.CreateNode("child", parent).Handle;
        Assert.True(world.PublishSnapshot());

        world.SetTransform(child, new Transform2D(new Vector2(1f, 0f), 0f, Vector2.One, Vector2.Zero));
        world.SetTransform(parent, new Transform2D(new Vector2(2f, 0f), 0f, Vector2.One, Vector2.Zero));
        Assert.True(world.PublishSnapshot());

        Assert.Equal(2, world.LastPublicationStatistics.TransformVisitedNodeCount);
        Assert.Equal(2, world.LastPublicationStatistics.SnapshotPatchCount);
    }

    [Fact]
    public void LeasedWorldSnapshotRemainsImmutableWhilePatchBuffersCatchUp()
    {
        using var world = new World2D();
        using var original = world.AcquireSnapshot();
        Assert.True(original.TryGet(world.Root, out var originalRoot));
        Assert.Equal("Root", originalRoot.Name);

        world.SetName(world.Root, "patched");
        Assert.True(world.PublishSnapshot());
        using var latest = world.AcquireSnapshot();

        Assert.True(original.TryGet(world.Root, out var stillOriginal));
        Assert.Equal("Root", stillOriginal.Name);
        Assert.True(latest.TryGet(world.Root, out var patched));
        Assert.Equal("patched", patched.Name);
        Assert.Equal(1, world.LastPublicationStatistics.SnapshotPatchCount);
        Assert.False(world.LastPublicationStatistics.FullSnapshot);
    }
}
