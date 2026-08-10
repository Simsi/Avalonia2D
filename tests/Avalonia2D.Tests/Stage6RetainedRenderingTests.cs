using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;

namespace Avalonia2D.Tests;

public sealed class Stage6RetainedRenderingTests
{
    [Fact]
    public void ChangeJournalSeparatesTransformColorAndOrderingChanges()
    {
        using var store = new SpriteStore2D(4);
        var sprite = store.CreateHandle();
        var start = store.ChangeVersion;
        store.SetPosition(sprite, new Vector2(2f, 3f));
        store.SetTint(sprite, new ColorRgba2D(0.5f, 0.7f, 1f, 1f));
        store.SetLayerOrder(sprite, 2, 7);
        Span<SpriteChangeRecord2D> changes = stackalloc SpriteChangeRecord2D[8];
        var read = store.ReadChangesSince(start, changes);
        Assert.Equal(3, read.Count);
        Assert.Equal(SpriteChangeKind2D.Transform, changes[0].Kind);
        Assert.Equal(SpriteChangeKind2D.Color, changes[1].Kind);
        Assert.Equal(SpriteChangeKind2D.Ordering, changes[2].Kind);
        Assert.False(read.HasGap);
    }

    [Fact]
    public void ExplicitReorderableGroupReducesStateTransitions()
    {
        using var store = new SpriteStore2D(8);
        var a = new SpriteTextureHandle2D(9, 1, 1);
        var b = new SpriteTextureHandle2D(9, 2, 1);
        for (var i = 0; i < 8; i++)
        {
            store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Texture = (i & 1) == 0 ? a : b,
                OrderInLayer = i,
                BatchGroup = 11,
                BatchMode = SpriteBatchMode2D.Reorderable
            });
        }
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        var plan = BuildRetainedPlan(planner, snapshot);
        Assert.Equal(8, plan.InstanceCount);
        Assert.Equal(2, plan.BatchCount);
        Assert.Equal(8, plan.ReorderedCount);
    }

    [Fact]
    public void StrictOrderNeverGloballySortsByTexture()
    {
        using var store = new SpriteStore2D(6);
        var a = new SpriteTextureHandle2D(7, 1, 1);
        var b = new SpriteTextureHandle2D(7, 2, 1);
        for (var i = 0; i < 6; i++)
            store.CreateHandle(SpriteDescriptor2D.Default with { Texture = (i & 1) == 0 ? a : b, OrderInLayer = i });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        var plan = BuildRetainedPlan(planner, snapshot);
        Assert.Equal(6, plan.BatchCount);
        Assert.Equal(0, plan.ReorderedCount);
    }

    [Fact]
    public void PlannerCullsSpritesOutsideCameraContentBounds()
    {
        using var store = new SpriteStore2D(2);
        store.CreateHandle(SpriteDescriptor2D.Default with { Position = Vector2.Zero, Size = new Vector2(32f) });
        store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(50_000f, 50_000f), Size = new Vector2(32f) });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var camera = new Camera2D { VirtualResolution = new Vector2(1280f, 720f), Position = Vector2.Zero };
        var planner = new SpriteRenderPlanner2D();
        planner.BeginFrame(ReadOnlySpan<Avalonia2D.Scene.World.NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var plan = planner.BuildView(0, camera.CreateView(new Vector2(1280f, 720f)), default);
        Assert.Equal(1, plan.InstanceCount);
        Assert.Equal(1, plan.CulledCount);
    }

    [Fact]
    public void RetainedBufferUploadsOnlyChangedInstanceRangeAfterWarmup()
    {
        using var resources = new RhiResourceRegistry2D();
        using var retained = new RetainedSpriteInstanceBuffer2D(resources, 8, 3, 1, 0, 32);
        var values = new SpriteGpuInstance2D[4];
        for (var i = 0; i < values.Length; i++) values[i] = CreateInstance(i);
        var first = retained.Prepare(0, 0, values, ReadOnlySpan<int>.Empty, 0, planVersion: 1, structureVersion: 1);
        Assert.True(first.FullUpload);
        Assert.Equal(4 * SpriteGpuInstance2D.SizeInBytes, first.UploadedBytes);
        var unchanged = retained.Prepare(0, 0, values, ReadOnlySpan<int>.Empty, 0, planVersion: 1, structureVersion: 1);
        Assert.Equal(0, unchanged.UploadedBytes);
        values[2] = CreateInstance(99);
        int[] patches = [2];
        var patch = retained.Prepare(0, 0, values, patches, patches.Length, planVersion: 2, structureVersion: 1);
        Assert.False(patch.FullUpload);
        Assert.Equal(1, patch.UploadRangeCount);
        Assert.Equal(SpriteGpuInstance2D.SizeInBytes, patch.UploadedBytes);
    }

    [Fact]
    public void BufferGrowthDefersRetirementUntilNextFrameBoundary()
    {
        using var resources = new RhiResourceRegistry2D();
        using var retained = new RetainedSpriteInstanceBuffer2D(resources, 1, 3, 2, 0, 32);
        retained.BeginFrame();
        retained.ConfigureViewCount(2);
        var first = retained.Prepare(0, 0, [CreateInstance(1)], ReadOnlySpan<int>.Empty, 0, planVersion: 1, structureVersion: 1);
        var many = new SpriteGpuInstance2D[64];
        for (var i = 0; i < many.Length; i++) many[i] = CreateInstance(i);
        var second = retained.Prepare(1, 0, many, ReadOnlySpan<int>.Empty, 0, planVersion: 1, structureVersion: 1);
        Assert.NotEqual(first.Buffer, second.Buffer);
        Assert.True(resources.IsAlive(first.Buffer));
        retained.BeginFrame();
        Assert.False(resources.IsAlive(first.Buffer));
        Assert.True(resources.IsAlive(second.Buffer));
    }

    [Fact]
    public void ViewCapacityDoesNotThrashAndCanBeExplicitlyCompacted()
    {
        using var resources = new RhiResourceRegistry2D();
        using var retained = new RetainedSpriteInstanceBuffer2D(resources, 8, 3, 4, 0, 32);
        retained.ConfigureViewCount(3);
        var grown = retained.Buffer;
        retained.ConfigureViewCount(1);
        Assert.Equal(grown, retained.Buffer);
        Assert.True(retained.TrimExcess());
        Assert.NotEqual(grown, retained.Buffer);
        Assert.True(resources.IsAlive(grown));
        retained.BeginFrame();
        Assert.False(resources.IsAlive(grown));
    }

    [Fact]
    public void RendererRecordsMultipleCameraPassesAndHardwareScissor()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D { InitialSpriteCapacity = 4, MaximumViews = 2 });
        store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(20f) });
        store.PublishSnapshot();
        scene.Step(1d / 60d);
        var cameraA = new Camera2D();
        var cameraB = new Camera2D { Position = new Vector2(10f, 0f) };
        renderer.SetRenderViews([
            new SpriteRenderView2D(1, cameraA, colorLoadOperation: RhiLoadOperation2D.Clear),
            new SpriteRenderView2D(2, cameraB, scissor: new RhiScissorRect2D(10, 10, 100, 100), colorLoadOperation: RhiLoadOperation2D.Load)
        ]);
        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();
        Assert.Equal(2, commands.RenderPassCount);
        Assert.Equal(2, commands.DrawCallCount);
        Assert.True(ContainsCommand(commands, RhiCommandKind2D.SetScissorRect));
        Assert.Equal(2, renderer.LastStatistics.RenderViewCount);
    }

    private static SpriteGpuInstance2D CreateInstance(float x)
        => new(Matrix3x2.CreateTranslation(x, 0f), SpriteUvRect2D.Full, 0xFFFFFFFFu, SpriteFlags2D.Visible, 0f);

    private static bool ContainsCommand(RhiCommandBuffer2D buffer, RhiCommandKind2D kind)
    {
        foreach (var command in buffer.Commands) if (command.Kind == kind) return true;
        return false;
    }

    private static SpriteRenderPlan2D BuildRetainedPlan(SpriteRenderPlanner2D planner, in SpriteSnapshotLease2D snapshot, SpriteTextureHandle2D defaultTexture = default)
    {
        planner.BeginFrame(ReadOnlySpan<Avalonia2D.Scene.World.NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var camera = new Camera2D { VirtualResolution = new Vector2(1_000_000f), PixelSnapping = false };
        return planner.BuildView(0, camera.CreateView(new Vector2(1024f)), defaultTexture);
    }
}
