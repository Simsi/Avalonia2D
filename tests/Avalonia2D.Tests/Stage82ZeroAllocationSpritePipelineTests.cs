using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Math;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage82ZeroAllocationSpritePipelineTests
{
    [Fact]
    public void RetainedMirrorsAccumulateDirectPatchIndicesAcrossFramesInFlight()
    {
        using var resources = new RhiResourceRegistry2D();
        using var retained = new RetainedSpriteInstanceBuffer2D(resources, 8, 3, 1, 0, 32);
        var instances = new SpriteGpuInstance2D[8];
        for (var index = 0; index < instances.Length; index++) instances[index] = CreateInstance(index);

        for (var frame = 0; frame < 3; frame++)
        {
            var warm = retained.Prepare(0, frame, instances, ReadOnlySpan<int>.Empty, 0, planVersion: 1, structureVersion: 1);
            Assert.True(warm.FullUpload);
        }

        instances[1] = CreateInstance(101);
        int[] patchOne = [1];
        var firstPatch = retained.Prepare(0, 3, instances, patchOne, patchOne.Length, planVersion: 2, structureVersion: 1);
        Assert.False(firstPatch.FullUpload);
        Assert.Equal(1, firstPatch.DirtyInstanceCount);
        Assert.Equal(SpriteGpuInstance2D.SizeInBytes, firstPatch.UploadedBytes);

        instances[6] = CreateInstance(106);
        int[] patchTwo = [6];
        var secondPatch = retained.Prepare(0, 4, instances, patchTwo, patchTwo.Length, planVersion: 3, structureVersion: 1);
        Assert.False(secondPatch.FullUpload);
        Assert.Equal(2, secondPatch.DirtyInstanceCount);
        Assert.Equal(2, secondPatch.UploadRangeCount);
        Assert.Equal(2 * SpriteGpuInstance2D.SizeInBytes, secondPatch.UploadedBytes);

        var thirdMirror = retained.Prepare(0, 5, instances, ReadOnlySpan<int>.Empty, 0, planVersion: 3, structureVersion: 1);
        Assert.False(thirdMirror.FullUpload);
        Assert.Equal(2, thirdMirror.DirtyInstanceCount);
        Assert.Equal(2 * SpriteGpuInstance2D.SizeInBytes, thirdMirror.UploadedBytes);

        var firstMirrorAgain = retained.Prepare(0, 6, instances, ReadOnlySpan<int>.Empty, 0, planVersion: 3, structureVersion: 1);
        Assert.False(firstMirrorAgain.FullUpload);
        Assert.Equal(1, firstMirrorAgain.DirtyInstanceCount);
        Assert.Equal(SpriteGpuInstance2D.SizeInBytes, firstMirrorAgain.UploadedBytes);
    }

    [Fact]
    public void StructureVersionInvalidatesEveryFrameMirrorEvenWhenInstanceCountIsUnchanged()
    {
        using var resources = new RhiResourceRegistry2D();
        using var retained = new RetainedSpriteInstanceBuffer2D(resources, 8, 3, 1, 0, 32);
        var instances = new SpriteGpuInstance2D[4];
        for (var index = 0; index < instances.Length; index++) instances[index] = CreateInstance(index);

        for (var frame = 0; frame < 3; frame++)
            Assert.True(retained.Prepare(0, frame, instances, ReadOnlySpan<int>.Empty, 0, 1, 1).FullUpload);

        (instances[0], instances[3]) = (instances[3], instances[0]);
        var current = retained.Prepare(0, 3, instances, ReadOnlySpan<int>.Empty, 0, planVersion: 2, structureVersion: 2);
        Assert.True(current.FullUpload);
        var nextMirror = retained.Prepare(0, 4, instances, ReadOnlySpan<int>.Empty, 0, planVersion: 2, structureVersion: 2);
        Assert.True(nextMirror.FullUpload);
        Assert.Equal(instances.Length * SpriteGpuInstance2D.SizeInBytes, nextMirror.UploadedBytes);
    }

    [Fact]
    public void PlannerEmitsOnlyDirectVisibleInstancePatchIndices()
    {
        using var store = new SpriteStore2D(32);
        var handles = new SpriteHandle2D[16];
        for (var index = 0; index < handles.Length; index++)
        {
            handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2(index * 8f, 0f),
                Size = new Vector2(6f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(512f, 256f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            _ = planner.BuildView(0, camera.CreateView(new Vector2(512f, 256f)));
        }

        store.SetPosition(handles[3], new Vector2(25f, 1f));
        store.SetTint(handles[11], new ColorRgba2D(0.25f, 0.5f, 0.75f, 1f));
        Assert.True(store.PublishSnapshot());

        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(512f, 256f)));

        Assert.False(plan.StructureChanged);
        Assert.Equal(2, plan.PatchedInstanceCount);
        Assert.Equal(2, plan.PatchCount);
        Assert.Contains(3, plan.PatchIndices.AsSpan(0, plan.PatchCount).ToArray());
        Assert.Contains(11, plan.PatchIndices.AsSpan(0, plan.PatchCount).ToArray());
    }

    [Fact]
    public void MutationWriterCoalescesPropertyChangesToOneJournalRecordPerSprite()
    {
        using var store = new SpriteStore2D(8);
        var a = store.CreateHandle();
        var b = store.CreateHandle();
        var baseline = store.ChangeVersion;

        using (var mutations = store.BeginMutationBatch())
        {
            mutations.SetPosition(a, new Vector2(10f, 20f));
            mutations.SetPosition(a, new Vector2(11f, 21f));
            mutations.SetTint(a, new ColorRgba2D(0.2f, 0.4f, 0.8f, 1f));
            mutations.SetOpacity(a, 0.75f);
            mutations.SetPosition(b, new Vector2(-3f, 4f));
        }

        Assert.Equal(baseline + 2, store.ChangeVersion);
        Span<SpriteChangeRecord2D> changes = stackalloc SpriteChangeRecord2D[4];
        var read = store.ReadChangesSince(baseline, changes);
        Assert.Equal(2, read.Count);
        Assert.Equal(a, changes[0].Handle);
        Assert.True((changes[0].Kind & SpriteChangeKind2D.Transform) != 0);
        Assert.True((changes[0].Kind & SpriteChangeKind2D.Color) != 0);
        Assert.True((changes[0].Kind & SpriteChangeKind2D.Visibility) != 0);
        Assert.Equal(b, changes[1].Handle);
        Assert.Equal(new Vector2(11f, 21f), store.GetDescriptor(a).Position);
        Assert.Equal(0.75f, store.GetDescriptor(a).Opacity);
    }

    [Fact]
    public void SetTransformsCoalescesDuplicateHandles()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle();
        var baseline = store.ChangeVersion;
        SpriteTransformUpdate2D[] updates =
        [
            new(sprite, new Vector2(1f, 0f), Vector2.One, 0f, new Vector2(0.5f)),
            new(sprite, new Vector2(2f, 0f), Vector2.One, 0f, new Vector2(0.5f)),
            new(sprite, new Vector2(3f, 0f), Vector2.One, 0f, new Vector2(0.5f))
        ];

        store.SetTransforms(updates);

        Assert.Equal(baseline + 1, store.ChangeVersion);
        Assert.Equal(new Vector2(3f, 0f), store.GetDescriptor(sprite).Position);
    }

    [Fact]
    public void MutationWriterSteadyStateAllocatesZeroAfterScratchWarmup()
    {
        const int count = 1024;
        using var store = new SpriteStore2D(2048);
        var handles = new SpriteHandle2D[count];
        for (var index = 0; index < count; index++) handles[index] = store.CreateHandle();

        using (var warmup = store.BeginMutationBatch())
            for (var index = 0; index < count; index++) warmup.SetPosition(handles[index], new Vector2(index, 1f));

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var iteration = 0; iteration < 8; iteration++)
        {
            using var mutations = store.BeginMutationBatch();
            for (var index = 0; index < count; index++)
            {
                mutations.SetPosition(handles[index], new Vector2(index, iteration));
                mutations.SetTint(handles[index], new ColorRgba2D(0.5f, 0.75f, 1f, 1f));
            }
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
    }

    [Fact]
    public void SpatialGridClearAndRepopulateReusesFlatCellStorage()
    {
        const int count = 2048;
        var spatial = new SpriteSpatialIndex2D(64f, 512f, 16, 64);
        for (var index = 0; index < count; index++)
            spatial.Update(index, Bounds(index, shifted: false), shouldIndex: true);

        spatial.Clear();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < count; index++)
            spatial.Update(index, Bounds(index, shifted: true), shouldIndex: true);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(count, spatial.FineCellCount);
        Assert.Equal(count, spatial.IndexedCount);
    }

    [Fact]
    public void SpatialGridSteadyStateMovementAllocatesNoManagedCellObjects()
    {
        const int count = 2048;
        var spatial = new SpriteSpatialIndex2D(64f, 512f, 16, 64);
        for (var index = 0; index < count; index++)
            spatial.Update(index, Bounds(index, shifted: false), shouldIndex: true);

        // Warm both key sets and membership free-list paths before measuring.
        MoveAll(spatial, count, shifted: true);
        MoveAll(spatial, count, shifted: false);
        var query = Array.Empty<int>();
        _ = spatial.Query(new RectF2D(-64f, -64f, count * 64f + 256f, 256f), ref query);

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var iteration = 0; iteration < 8; iteration++)
        {
            MoveAll(spatial, count, shifted: (iteration & 1) == 0);
            _ = spatial.Query(new RectF2D(-64f, -64f, count * 64f + 256f, 256f), ref query);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(count, spatial.IndexedCount);
        Assert.Equal(count, spatial.FineCellCount);
    }

    private static void MoveAll(SpriteSpatialIndex2D spatial, int count, bool shifted)
    {
        for (var index = 0; index < count; index++) spatial.Update(index, Bounds(index, shifted), shouldIndex: true);
    }

    private static RectF2D Bounds(int index, bool shifted)
    {
        var shift = shifted ? 32f * 64f : 0f;
        return new RectF2D(index * 64f + shift, 0f, 8f, 8f);
    }

    private static SpriteGpuInstance2D CreateInstance(float x)
        => new(Matrix3x2.CreateTranslation(x, 0f), SpriteUvRect2D.Full, 0xFFFFFFFFu, SpriteFlags2D.Visible, 0f);
}
