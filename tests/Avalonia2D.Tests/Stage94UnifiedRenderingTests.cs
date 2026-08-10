using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage94UnifiedRenderingTests
{
    [Fact]
    public void DirtyIndexSetBuildsOrderedSparseRangesWithoutSortArray()
    {
        var dirty = new DirtyIndexSet2D();
        dirty.Add(900_001);
        dirty.Add(2);
        dirty.Add(3);
        dirty.Add(512);
        dirty.Add(900_000);
        DirtyIndexRange2D[] ranges = Array.Empty<DirtyIndexRange2D>();

        var count = dirty.BuildRanges(ref ranges, mergeGap: 0, maximumRanges: 16);

        Assert.Equal(3, count);
        Assert.Equal(new DirtyIndexRange2D(2, 2), ranges[0]);
        Assert.Equal(new DirtyIndexRange2D(512, 1), ranges[1]);
        Assert.Equal(new DirtyIndexRange2D(900_000, 2), ranges[2]);
        Assert.True(dirty.AllocatedBytes < 900_002L * (sizeof(bool) + sizeof(int)));
        dirty.Clear();
        Assert.Equal(0, dirty.Count);
    }

    [Fact]
    public void SpritePlannerNeverMergesBatchesAcrossGlobalLayers()
    {
        using var store = new SpriteStore2D(4);
        store.CreateHandle(SpriteDescriptor2D.Default with { Layer = -10, OrderInLayer = 0, Position = new Vector2(-8f, 0f) });
        store.CreateHandle(SpriteDescriptor2D.Default with { Layer = 10, OrderInLayer = 0, Position = new Vector2(8f, 0f) });
        Assert.True(store.PublishSnapshot());

        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(512f), PixelSnapping = false };
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(512f)));

        Assert.Equal(2, plan.BatchCount);
        Assert.Equal(-10, plan.Batches[0].Layer);
        Assert.Equal(10, plan.Batches[1].Layer);
    }

    [Fact]
    public void SpriteOrderingPublicationIgnoresTransformButTracksVisibilityAndLayer()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
        Assert.True(store.PublishSnapshot());
        var initial = store.OrderingPublicationVersion;

        store.SetPosition(sprite, new Vector2(10f, 20f));
        Assert.True(store.PublishSnapshot());
        Assert.Equal(initial, store.OrderingPublicationVersion);

        store.SetFlags(sprite, SpriteFlags2D.None);
        Assert.True(store.PublishSnapshot());
        Assert.True(store.OrderingPublicationVersion > initial);
        var visibility = store.OrderingPublicationVersion;

        store.SetLayerOrder(sprite, 42, 7);
        Assert.True(store.PublishSnapshot());
        Assert.True(store.OrderingPublicationVersion > visibility);
    }

    [Fact]
    public void RenderCanvasTargetRejectsNonRenderTargetHandles()
    {
        var buffer = new RhiResourceHandle2D(1, 1, RhiResourceKind2D.Buffer);
        Assert.Throws<ArgumentException>(() => new RenderCanvasTarget2D(buffer));
    }
}
