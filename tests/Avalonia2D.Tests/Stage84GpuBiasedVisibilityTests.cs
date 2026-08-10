using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage84GpuBiasedVisibilityTests
{
    [Fact]
    public void CameraMotionReusesPersistentMasterOrderWithoutSortingOrInstancePatches()
    {
        const int spriteCount = 16_384;
        using var store = new SpriteStore2D(spriteCount);
        for (var index = 0; index < spriteCount; index++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2((index % 128) * 12f, (index / 128) * 12f),
                Size = new Vector2(8f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 1024f);
        var camera = new Camera2D { VirtualResolution = new Vector2(512f, 512f), PixelSnapping = false };
        using (var snapshot = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(snapshot);
            var initial = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));
            Assert.True(initial.StructureChanged);
            Assert.Equal(spriteCount, initial.RetainedInstanceCount);
            Assert.True(initial.RenderChunkCount > 1);
        }

        camera.Position = new Vector2(240f, 96f);
        var moved = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));

        Assert.False(moved.StructureChanged);
        Assert.Equal(0, moved.PatchCount);
        Assert.Equal(0, moved.PatchedInstanceCount);
        Assert.Equal(0d, moved.OrderingMilliseconds);
        Assert.InRange(moved.ChunkTests, 1, moved.RenderChunkCount * 2 + 64);
        Assert.InRange(moved.SubmittedRenderChunkCount, 1, moved.RenderChunkCount);
        Assert.Equal(spriteCount, moved.RetainedInstanceCount);
    }

    [Fact]
    public void TransformMutationPatchesMasterInstanceWithoutChangingOrderStructure()
    {
        const int spriteCount = 512;
        using var store = new SpriteStore2D(spriteCount);
        var handles = new SpriteHandle2D[spriteCount];
        for (var index = 0; index < spriteCount; index++)
        {
            handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2(index * 4f, 0f),
                Size = new Vector2(3f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(100_000f), PixelSnapping = false };
        long structureVersion;
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            structureVersion = planner.BuildView(0, camera.CreateView(new Vector2(1024f))).StructureVersion;
        }

        store.SetPosition(handles[37], new Vector2(148.5f, 2f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.False(patched.StructureChanged);
        Assert.Equal(structureVersion, patched.StructureVersion);
        Assert.Equal(1, patched.PatchedInstanceCount);
        Assert.Equal(1, patched.PatchCount);
        Assert.Equal(37, patched.PatchIndices[0]);
        Assert.Equal(spriteCount, patched.RetainedInstanceCount);
    }

    [Fact]
    public void OrderingMutationUsesExplicitStructuralPathAndPreservesStrictOrder()
    {
        using var store = new SpriteStore2D(4);
        var red = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            OrderInLayer = 0,
            Tint = new ColorRgba2D(1f, 0f, 0f, 1f)
        });
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            OrderInLayer = 1,
            Tint = new ColorRgba2D(0f, 1f, 0f, 1f)
        });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(10_000f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));
        }

        store.SetLayerOrder(red, 0, 2);
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var rebuilt = planner.BuildView(0, camera.CreateView(new Vector2(1024f)));

        Assert.True(rebuilt.StructureChanged);
        Assert.Equal(0, rebuilt.PatchCount);
        Assert.Equal(0xFF00FF00u, rebuilt.Instances[0].PackedColor);
        Assert.Equal(0xFF0000FFu, rebuilt.Instances[1].PackedColor);
    }

    [Fact]
    public void SpatiallyDistantOrderedSpritesSplitIntoIndependentGpuClipChunks()
    {
        using var store = new SpriteStore2D(2);
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(32f),
            OrderInLayer = 0
        });
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(50_000f, 50_000f),
            Size = new Vector2(32f),
            OrderInLayer = 1
        });
        Assert.True(store.PublishSnapshot());

        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 1024f);
        var camera = new Camera2D { VirtualResolution = new Vector2(1280f, 720f), PixelSnapping = false };
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(1280f, 720f)));

        Assert.Equal(2, plan.RetainedInstanceCount);
        Assert.Equal(2, plan.RenderChunkCount);
        Assert.Equal(1, plan.SubmittedRenderChunkCount);
        Assert.Equal(1, plan.InstanceCount);
        Assert.Equal(1, plan.CulledCount);
    }


    [Fact]
    public void TransformMutationUpdatesChunkHierarchyWithoutStructuralRebuild()
    {
        using var store = new SpriteStore2D(2);
        store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(32f),
            OrderInLayer = 0
        });
        var moving = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = new Vector2(50_000f, 0f),
            Size = new Vector2(32f),
            OrderInLayer = 1
        });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 256, renderChunkMaximumExtent: 1024f);
        var camera = new Camera2D { VirtualResolution = new Vector2(640f, 360f), PixelSnapping = false };
        long structureVersion;
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            var first = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
            structureVersion = first.StructureVersion;
            Assert.Equal(1, first.SubmittedRenderChunkCount);
            Assert.Equal(1, first.InstanceCount);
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
        Assert.Equal(2, moved.SubmittedRenderChunkCount);
        Assert.Equal(2, moved.InstanceCount);
    }

    [Fact]
    public void CameraOnlyFramesAllocateNoManagedPlannerMemoryAfterChunkWarmup()
    {
        const int spriteCount = 8_192;
        using var store = new SpriteStore2D(spriteCount);
        for (var index = 0; index < spriteCount; index++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2((index % 128) * 8f, (index / 128) * 8f),
                Size = new Vector2(6f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D(renderChunkTargetSize: 512, renderChunkMaximumExtent: 2048f);
        var camera = new Camera2D { VirtualResolution = new Vector2(640f, 360f), PixelSnapping = false };
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        for (var warmup = 0; warmup < 32; warmup++)
        {
            camera.Position = new Vector2(warmup * 2f, warmup);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 256; frame++)
        {
            camera.Position = new Vector2(frame * 1.25f, frame * 0.5f);
            var plan = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
            Assert.Equal(0d, plan.OrderingMilliseconds);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.InRange(allocated, 0, 1024);
    }

    [Fact]
    public void MultipleCamerasShareOneFrameInFlightRetainedInstanceMirror()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D
        {
            InitialSpriteCapacity = 4,
            FramesInFlight = 3,
            MaximumViews = 2
        });
        for (var index = 0; index < 4; index++)
            store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(index * 8f, 0f), Size = new Vector2(6f), OrderInLayer = index });
        Assert.True(store.PublishSnapshot());
        scene.Step(1d / 60d);

        var cameraA = new Camera2D { VirtualResolution = new Vector2(640f, 360f) };
        var cameraB = new Camera2D { VirtualResolution = new Vector2(640f, 360f), Position = new Vector2(20f, 0f) };
        renderer.SetRenderViews([new SpriteRenderView2D(1, cameraA), new SpriteRenderView2D(2, cameraB)]);

        for (var frame = 0; frame < 4; frame++)
        {
            var encoder = new RhiCommandEncoder2D(resources);
            renderer.RecordFrame(encoder, new RhiFrameContext2D(640, 360, frame, 1, frame, ColorRgba2D.Black));
            _ = encoder.Finish();
        }

        Assert.Equal(16L * SpriteGpuInstance2D.SizeInBytes * 3L, renderer.LastStatistics.RetainedInstanceBytes);
        Assert.Equal(4, renderer.LastStatistics.RetainedLogicalSprites);
        Assert.Equal(2, renderer.LastStatistics.RenderViewCount);
    }

    [Fact]
    public void CameraPanAfterFrameMirrorWarmupUploadsNoSpriteInstanceBytes()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(512);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D
        {
            InitialSpriteCapacity = 512,
            FramesInFlight = 3,
            RenderChunkTargetSize = 256,
            RenderChunkMaximumExtent = 2048f
        });
        for (var index = 0; index < 512; index++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2((index % 64) * 12f, (index / 64) * 12f),
                Size = new Vector2(8f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());
        scene.Step(1d / 60d);

        for (var frame = 0; frame < 3; frame++)
        {
            var warmup = new RhiCommandEncoder2D(resources);
            renderer.RecordFrame(warmup, new RhiFrameContext2D(640, 360, frame, 1, frame, ColorRgba2D.Black));
            _ = warmup.Finish();
        }

        scene.Camera.Position = new Vector2(80f, 24f);
        scene.Step(1d / 60d);
        var moved = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(moved, new RhiFrameContext2D(640, 360, 3, 1, 3, ColorRgba2D.Black));
        _ = moved.Finish();

        Assert.Equal(0, renderer.LastStatistics.UploadedInstanceBytes);
        Assert.True(renderer.LastStatistics.RenderChunkCount > 0);
        Assert.True(renderer.LastStatistics.ChunkTests > 0);
        Assert.Equal(0d, renderer.LastStatistics.OrderingMilliseconds);
    }

    [Fact]
    public void FreshViewCannotSuppressPatchForSharedRetainedMasterMirror()
    {
        using var store = new SpriteStore2D(8);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with
        {
            Position = Vector2.Zero,
            Size = new Vector2(16f),
            OrderInLayer = 0
        });
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(640f, 360f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(640f, 360f)));
        }

        store.SetPosition(sprite, new Vector2(24f, 12f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);

        // View slot 1 is invalid/new, but the K-sized patch belongs to the global retained master
        // mirror and must still be delivered by the first BuildView after the mutation.
        var freshView = planner.BuildView(1, camera.CreateView(new Vector2(640f, 360f)));
        Assert.True(freshView.StructureChanged);
        Assert.Equal(1, freshView.PatchCount);
        Assert.Equal(1, freshView.PatchedInstanceCount);
    }

}
