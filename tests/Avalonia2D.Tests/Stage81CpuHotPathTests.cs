using System.Numerics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class Stage81CpuHotPathTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    [InlineData(12)]
    [InlineData(120)]
    public void SpritePlannerAggregatesSkippedPublicationsWithoutFullCacheRebuild(int skippedPublications)
    {
        using var store = new SpriteStore2D(128);
        var handles = new SpriteHandle2D[64];
        for (var index = 0; index < handles.Length; index++)
        {
            handles[index] = store.CreateHandle(SpriteDescriptor2D.Default with
            {
                Position = new Vector2((index % 8) * 12f, (index / 8) * 12f),
                Size = new Vector2(8f),
                OrderInLayer = index
            });
        }
        Assert.True(store.PublishSnapshot());

        var planner = new SpriteRenderPlanner2D();
        var camera = new Camera2D
        {
            VirtualResolution = new Vector2(512f, 512f),
            PixelSnapping = false
        };
        using (var baseline = store.AcquireSnapshot())
        {
            planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
            planner.ApplySnapshot(baseline);
            var initial = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));
            Assert.True(initial.StructureChanged);
            Assert.True(planner.LastSpriteFullRebuild);
        }

        const int dirtyCount = 8;
        var publications = skippedPublications + 1;
        for (var publication = 0; publication < publications; publication++)
        {
            for (var index = 0; index < dirtyCount; index++)
            {
                var descriptor = store.GetDescriptor(handles[index]);
                store.SetPosition(handles[index], descriptor.Position + new Vector2(0.05f, 0.025f));
            }
            Assert.True(store.PublishSnapshot());
        }

        using var latest = store.AcquireSnapshot();
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(latest);
        var patched = planner.BuildView(0, camera.CreateView(new Vector2(512f, 512f)));

        Assert.False(planner.LastSpriteHistoryGap);
        Assert.False(planner.LastSpriteFullRebuild);
        Assert.Equal(skippedPublications, planner.LastSpriteSkippedPublications);
        Assert.Equal(publications * dirtyCount, planner.LastSpriteChangeRecordCount);
        Assert.Equal(dirtyCount, planner.LastSpriteChangedSlotCount);
        Assert.False(patched.StructureChanged);
        Assert.Equal(dirtyCount, patched.PatchedInstanceCount);
    }

    [Fact]
    public void SpriteRenderJournalPreservesChangeMasksAcrossSkippedPublications()
    {
        using var store = new SpriteStore2D(16);
        var sprite = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(4f, 5f) });
        Assert.True(store.PublishSnapshot());
        using var baseline = store.AcquireSnapshot();
        var baselinePublication = baseline.PublicationVersion;

        store.SetPosition(sprite, new Vector2(10f, 5f));
        Assert.True(store.PublishSnapshot());
        store.SetTint(sprite, new Avalonia2D.Graphics.ColorRgba2D(0.2f, 0.4f, 0.8f, 1f));
        Assert.True(store.PublishSnapshot());
        store.SetLayerOrder(sprite, 3, 7);
        Assert.True(store.PublishSnapshot());

        using var latest = store.AcquireSnapshot();
        Span<SpriteSnapshotChange2D> changes = stackalloc SpriteSnapshotChange2D[8];
        var read = latest.ReadChangesSince(baselinePublication, changes);

        Assert.False(read.HasGap);
        Assert.False(read.Truncated);
        Assert.Equal(3, read.Count);
        Assert.Equal(latest.PublicationVersion, read.LatestPublicationVersion);
        var aggregate = SpriteChangeKind2D.None;
        for (var index = 0; index < read.Count; index++)
        {
            Assert.Equal(sprite.Index, changes[index].Slot);
            aggregate |= changes[index].Kind;
        }
        Assert.True((aggregate & SpriteChangeKind2D.Transform) != 0);
        Assert.True((aggregate & SpriteChangeKind2D.Color) != 0);
        Assert.True((aggregate & SpriteChangeKind2D.Ordering) != 0);
    }

    [Fact]
    public void ScenePublishesCameraWithoutSyntheticWorldInvalidation()
    {
        using var scene = new Scene2D();
        var worldPublications = 0;
        var cameraPublications = 0;
        scene.World.Published += (_, _) => worldPublications++;
        scene.CameraPublished += (_, _) => cameraPublications++;

        scene.Camera.Position = new Vector2(12f, -7f);
        var step = scene.Step(1d / 120d);
        using var snapshot = scene.AcquireSnapshot();

        Assert.True(step.SnapshotPublished);
        Assert.Equal(0, worldPublications);
        Assert.Equal(1, cameraPublications);
        Assert.Equal(new Vector2(12f, -7f), snapshot.Camera.Position);
        Assert.Equal(step.StepNumber, snapshot.StepNumber);
    }

    [Fact]
    public void WorldPublishedEventFiresOnlyWhenSnapshotVersionAdvances()
    {
        using var world = new World2D();
        var publications = 0;
        world.Published += (_, _) => publications++;
        var baseline = world.PublicationVersion;

        Assert.True(world.PublishSnapshot());
        Assert.Equal(baseline, world.PublicationVersion);
        Assert.Equal(0, publications);

        world.SetName(world.Root, "root-updated");
        Assert.True(world.PublishSnapshot());
        Assert.Equal(baseline + 1, world.PublicationVersion);
        Assert.Equal(1, publications);
    }

    [Fact]
    public void PublishedCameraDoesNotExposeUnpublishedSimulationMutation()
    {
        using var scene = new Scene2D();
        scene.Step(1d / 60d);
        var published = scene.CapturePublishedCamera();

        scene.Camera.Position = new Vector2(125f, -40f);

        Assert.Equal(published, scene.CapturePublishedCamera());
        scene.Step(1d / 60d);
        Assert.Equal(new Vector2(125f, -40f), scene.CapturePublishedCamera().Position);
    }

    [Fact]
    public void SpriteCustomViewTracksPublishedPrimaryCameraIdentityAcrossReplacement()
    {
        using var scene = new Scene2D();
        using var sprites = new SpriteStore2D();
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, sprites, resources);

        var originalPrimary = scene.Camera;
        renderer.SetRenderViews([new SpriteRenderView2D(1, originalPrimary)]);
        var invalidations = 0;
        renderer.Invalidated += (_, _) => invalidations++;

        using (var snapshot = scene.AcquireSnapshot())
            Assert.Same(originalPrimary, snapshot.CameraSource);

        var replacement = new Camera2D();
        scene.SetPrimaryCamera(replacement);
        Assert.Equal(1, invalidations);
        using (var snapshot = scene.AcquireSnapshot())
            Assert.Same(replacement, snapshot.CameraSource);

        // The old primary is now an independent custom-view camera and must acquire Changed
        // tracking. The new primary remains publication-driven, so direct mutation is invisible
        // until Scene2D.Step publishes it.
        originalPrimary.Position = new Vector2(4f, 7f);
        Assert.Equal(2, invalidations);
        replacement.Position = new Vector2(11f, -3f);
        Assert.Equal(2, invalidations);
        scene.Step(1d / 60d);
        Assert.Equal(3, invalidations);
    }

}
