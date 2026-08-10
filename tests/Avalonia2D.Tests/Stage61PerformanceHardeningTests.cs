using System.Numerics;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage61PerformanceHardeningTests
{
    [Fact]
    public void SpritePublicationPatchesDirtySlotsWithoutMutatingLeasedSnapshot()
    {
        using var store = new SpriteStore2D(16);
        var handles = new SpriteHandle2D[8];
        for (var i = 0; i < handles.Length; i++)
            handles[i] = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(i, 0f), OrderInLayer = i });

        Assert.True(store.PublishSnapshot());
        using var oldLease = store.AcquireSnapshot();
        Assert.Equal(Vector2.Zero, oldLease.Span[0].Position);

        store.SetPosition(handles[0], new Vector2(123f, 45f));
        Assert.True(store.PublishSnapshot());
        using var newLease = store.AcquireSnapshot();

        Assert.Equal(Vector2.Zero, oldLease.Span[0].Position);
        Assert.True(newLease.TryGet(handles[0], out var updated));
        Assert.Equal(new Vector2(123f, 45f), updated.Position);
        Assert.False(newLease.DeltaRequiresFullRebuild);
        Assert.Single(newLease.DeltaSpan.ToArray());
        Assert.Equal(SpriteChangeKind2D.Transform, newLease.DeltaSpan[0].Kind);
    }

    [Fact]
    public void RetainedPlannerPatchesOneVisibleSpriteAndReusesStaticPlan()
    {
        using var store = new SpriteStore2D(128);
        var handles = new SpriteHandle2D[128];
        for (var i = 0; i < handles.Length; i++)
        {
            handles[i] = store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2((i % 16) * 8f, (i / 16) * 8f),
                Size = new Vector2(6f),
                OrderInLayer = i
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D { VirtualResolution = new Vector2(512f, 512f), PixelSnapping = false };
        using (var initial = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(initial);
            var first = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));
            Assert.True(first.StructureChanged);
            var cached = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));
            Assert.False(cached.StructureChanged);
            Assert.Equal(first.PlanVersion, cached.PlanVersion);
            Assert.Equal(0, cached.PatchedInstanceCount);
        }

        store.SetPosition(handles[10], new Vector2(81f, 1f));
        Assert.True(store.PublishSnapshot());
        using var changed = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(changed);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));
        Assert.False(patched.StructureChanged);
        Assert.Equal(1, patched.PatchedInstanceCount);
    }

    [Fact]
    public void CursorAnchoredZoomPreservesWorldPointUnderPointer()
    {
        var camera = new Camera2D
        {
            Position = new Vector2(37f, -19f),
            VirtualResolution = new Vector2(1280f, 720f),
            PixelSnapping = false
        };
        var viewport = new Vector2(960f, 540f);
        var pointer = new Vector2(713f, 128f);
        var before = camera.CreateView(viewport).LogicalToWorldPoint(pointer);

        camera.ZoomAtLogicalPoint(pointer, viewport, 1.75f);

        var after = camera.CreateView(viewport).LogicalToWorldPoint(pointer);
        Assert.InRange(Vector2.Distance(before, after), 0f, 0.001f);
        Assert.Equal(1.75f, camera.Zoom, 4);
    }
}
