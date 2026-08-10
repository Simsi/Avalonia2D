using System.Numerics;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class World2DTests
{
    [Fact]
    public void HierarchyPublishesComposedWorldTransform()
    {
        using var world = new World2D();
        var parent = world.CreateNode("parent", transform: new Transform2D(new Vector2(10f, 20f)));
        var child = world.CreateNode("child", parent.Handle, new Transform2D(new Vector2(5f, -2f)));
        Assert.True(world.PublishSnapshot());
        using var snapshot = world.AcquireSnapshot();
        Assert.True(snapshot.TryGet(child.Handle, out var state));
        Assert.Equal(15f, state.WorldMatrix.M31, 4);
        Assert.Equal(18f, state.WorldMatrix.M32, 4);
        Assert.Equal(2, state.Depth);
    }

    [Fact]
    public void DestroyedHandleCannotAliasReusedSlot()
    {
        using var world = new World2D(initialCapacity: 2);
        var first = world.CreateNode("first").Handle;
        world.DestroyNode(first);
        var second = world.CreateNode("second").Handle;
        Assert.Equal(first.Index, second.Index);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.False(world.IsAlive(first));
        Assert.Throws<InvalidOperationException>(() => world.GetTransform(first));
    }

    [Fact]
    public void ReparentingToDescendantIsRejected()
    {
        using var world = new World2D();
        var parent = world.CreateNode("parent");
        var child = world.CreateNode("child", parent.Handle);
        Assert.Throws<InvalidOperationException>(() => world.SetParent(parent.Handle, child.Handle));
    }

    [Fact]
    public void ReservedHandleBecomesAliveWhenCommandsFlush()
    {
        using var world = new World2D();
        var handle = world.EnqueueCreateNode("queued", transform: new Transform2D(new Vector2(3f, 4f)));
        Assert.True(world.IsReserved(handle));
        Assert.False(world.IsAlive(handle));
        var result = world.FlushCommands();
        Assert.Equal(1, result.Applied);
        Assert.Equal(0, result.Rejected);
        Assert.True(world.IsAlive(handle));
        Assert.Equal(new Vector2(3f, 4f), world.GetTransform(handle).Position);
    }

    [Fact]
    public void TripleBufferSkipsPublishWhenEverySnapshotIsLeased()
    {
        using var world = new World2D();
        using var first = world.AcquireSnapshot();
        world.SetName(world.Root, "one");
        Assert.True(world.PublishSnapshot());
        using var second = world.AcquireSnapshot();
        world.SetName(world.Root, "two");
        Assert.True(world.PublishSnapshot());
        using var third = world.AcquireSnapshot();
        world.SetName(world.Root, "three");
        Assert.False(world.PublishSnapshot());
    }

    [Fact]
    public void ChangeJournalReportsGapAfterCapacityIsExceeded()
    {
        using var world = new World2D(changeJournalCapacity: 64);
        for (var index = 0; index < 100; index++) world.SetName(world.Root, $"root-{index}");
        Span<WorldChange2D> changes = stackalloc WorldChange2D[64];
        var result = world.ReadChanges(0, changes);
        Assert.True(result.HasGap);
        Assert.Equal(64, result.Count);
        Assert.True(result.LatestVersion >= 101);
    }
    [Fact]
    public void CopiedSnapshotLeaseReleasesReaderOnlyOnce()
    {
        using var world = new World2D();
        var first = world.AcquireSnapshot();
        var copy = first;
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => _ = copy.Count);
        copy.Dispose();

        world.SetName(world.Root, "after-copy-dispose");
        Assert.True(world.PublishSnapshot());
        using var latest = world.AcquireSnapshot();
        Assert.True(latest.TryGet(world.Root, out var root));
        Assert.Equal("after-copy-dispose", root.Name);
    }

    [Fact]
    public void InitialBulkAllocationUsesAllSlotsWithoutAliasing()
    {
        using var world = new World2D(initialCapacity: 16);
        var handles = new HashSet<NodeHandle2D>();
        for (var index = 0; index < 10_000; index++)
            Assert.True(handles.Add(world.CreateNode().Handle));
        Assert.Equal(10_001, world.ActiveNodeCount);
    }

}
