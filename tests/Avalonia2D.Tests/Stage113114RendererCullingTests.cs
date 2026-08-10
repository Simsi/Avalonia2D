using System.Numerics;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage113114RendererCullingTests
{
    [Fact]
    public void PreparedLayerSpansMapDirectlyToContiguousBatchRanges()
    {
        using var store = new SpriteStore2D(8);
        for (var index = 0; index < 3; index++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2(index * 8f, 0f),
                Size = new Vector2(6f),
                Layer = 0,
                OrderInLayer = index
            });
        }
        for (var index = 0; index < 2; index++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2(index * 8f, 16f),
                Size = new Vector2(6f),
                Layer = 7,
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 4096f);
        var camera = new Camera2D { VirtualResolution = new Vector2(4096f), PixelSnapping = false };
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.Equal(2, plan.LayerSpanCount);
        Assert.Equal(0, plan.LayerSpans[0].Layer);
        Assert.Equal(0, plan.LayerSpans[0].FirstBatch);
        Assert.Equal(1, plan.LayerSpans[0].BatchCount);
        Assert.Equal(7, plan.LayerSpans[1].Layer);
        Assert.Equal(1, plan.LayerSpans[1].FirstBatch);
        Assert.Equal(1, plan.LayerSpans[1].BatchCount);
        Assert.Equal(2, plan.BatchCount);
        Assert.Equal(0, plan.SingletonBatchCount);
        Assert.Equal(3, plan.LargestBatchSize);
    }

    [Fact]
    public void ChunkBoundsRefitShrinksAfterDistantSpriteMovesBackWithoutStructuralRebuild()
    {
        using var store = new SpriteStore2D(4);
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(32f),
            OrderInLayer = 0
        });
        var moving = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(1000f, 0f),
            Size = new Vector2(32f),
            OrderInLayer = 1
        });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 5000f);
        var camera = new Camera2D
        {
            VirtualResolution = new Vector2(160f, 90f),
            Position = new Vector2(1000f, 0f),
            PixelSnapping = false
        };

        long structureVersion;
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            var first = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
            structureVersion = first.StructureVersion;
            Assert.Equal(1, first.RenderChunkCount);
            Assert.Equal(1, first.SubmittedRenderChunkCount);
            Assert.Equal(2, first.InstanceCount);
        }

        store.SetPosition(moving, new Vector2(64f, 0f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var moved = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));

        Assert.False(moved.StructureChanged);
        Assert.Equal(structureVersion, moved.StructureVersion);
        Assert.Equal(1, moved.PatchCount);
        Assert.Equal(1, moved.ChunkBoundsRefitLeaves);
        Assert.InRange(moved.ChunkBoundsRefitNodes, 1, 2);
        Assert.Equal(0, moved.SubmittedRenderChunkCount);
        Assert.Equal(0, moved.InstanceCount);
    }

    [Fact]
    public void SparseTransformMutationRefitsOnlyLogarithmicChunkNodes()
    {
        const int spriteCount = 256;
        using var store = new SpriteStore2D(spriteCount);
        var handles = new SpriteHandle2D[spriteCount];
        for (var index = 0; index < spriteCount; index++)
        {
            handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2(index * 2f, 0f),
                Size = Vector2.One,
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 100_000f);
        var camera = new Camera2D { VirtualResolution = new Vector2(10_000f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));
        }

        store.SetPosition(handles[127], new Vector2(253.5f, 4f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.Equal(1, patched.ChunkBoundsRefitLeaves);
        Assert.InRange(patched.ChunkBoundsRefitNodes, 1, 8);
        Assert.Equal(1, patched.PatchCount);
        Assert.False(patched.StructureChanged);
    }
    [Fact]
    public void InteriorTransformPatchReusesCachedViewVisibilityAndStillDeliversGpuPatch()
    {
        using var store = new SpriteStore2D(4);
        store.CreateHandle(SpriteDescriptor2D.Default with { Position = Vector2.Zero, Size = new Vector2(8f), OrderInLayer = 0 });
        var middle = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(100f, 0f), Size = new Vector2(8f), OrderInLayer = 1 });
        store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(200f, 0f), Size = new Vector2(8f), OrderInLayer = 2 });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 4096f);
        var camera = new Camera2D { VirtualResolution = new Vector2(2048f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));
        }

        store.SetPosition(middle, new Vector2(101f, 1f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.Equal(1, patched.PatchCount);
        Assert.Equal(1, patched.PatchedInstanceCount);
        Assert.Equal(1, patched.ChunkBoundsRefitLeaves);
        Assert.Equal(0d, patched.SpatialQueryMilliseconds);
        Assert.Equal(0d, patched.OrderingMilliseconds);
        Assert.False(patched.StructureChanged);
    }

    [Fact]
    public void TextureLayerOnlyChangePatchesInstanceWithoutInvalidatingCachedVisibility()
    {
        using var store = new SpriteStore2D(2);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(16f),
            BatchGroup = 1,
            BatchMode = SpriteBatchMode2D.Reorderable
        });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 4096f);
        var camera = new Camera2D { VirtualResolution = new Vector2(512f), PixelSnapping = false };
        long structureVersion;
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            structureVersion = planner.BuildView(0, camera.CreateView(new Vector2(512f))).StructureVersion;
        }

        store.SetTexture(sprite, SpriteTextureHandle2D.Invalid, 3, SpriteSampling2D.Linear);
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(512f)));

        Assert.False(patched.StructureChanged);
        Assert.Equal(structureVersion, patched.StructureVersion);
        Assert.Equal(1, patched.PatchCount);
        Assert.Equal(1, patched.PatchedInstanceCount);
        Assert.Equal(0d, patched.SpatialQueryMilliseconds);
        Assert.Equal(3u, patched.Instances[0].TextureLayerAndMotion & 0xffffu);
    }

    [Fact]
    public void RepeatedMotionDoesNotAccumulateHistoricalChunkVisibility()
    {
        using var store = new SpriteStore2D(4);
        store.CreateHandle(SpriteDescriptor2D.Default with { Position = Vector2.Zero, Size = new Vector2(24f), OrderInLayer = 0 });
        var moving = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(64f, 0f), Size = new Vector2(24f), OrderInLayer = 1 });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 5000f);
        var camera = new Camera2D { VirtualResolution = new Vector2(160f, 90f), Position = new Vector2(1000f, 0f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            var first = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
            Assert.Equal(0, first.SubmittedRenderChunkCount);
        }

        for (var cycle = 0; cycle < 64; cycle++)
        {
            store.SetPosition(moving, new Vector2(1000f, 0f));
            Assert.True(store.PublishSnapshot());
            using (var distant = store.AcquireSnapshot())
            {
                planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
                planner.ApplySnapshot(distant);
                var visible = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
                Assert.Equal(1, visible.SubmittedRenderChunkCount);
            }

            store.SetPosition(moving, new Vector2(64f, 0f));
            Assert.True(store.PublishSnapshot());
            using var returned = store.AcquireSnapshot();
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(returned);
            var hiddenAgain = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
            Assert.Equal(0, hiddenAgain.SubmittedRenderChunkCount);
            Assert.Equal(0, hiddenAgain.InstanceCount);
        }
    }

}
