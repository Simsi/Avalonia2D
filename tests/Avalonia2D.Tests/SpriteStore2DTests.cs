using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Tests;

public sealed class SpriteStore2DTests
{
    [Fact]
    public void DestroyedHandleCannotAliasReusedSlot()
    {
        using var store = new SpriteStore2D(1);
        var first = store.CreateHandle();
        store.Destroy(first);
        var second = store.CreateHandle();
        Assert.Equal(first.Index, second.Index);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.False(store.IsAlive(first));
        Assert.True(store.IsAlive(second));
        Assert.Throws<InvalidOperationException>(() => store.SetOpacity(first, 0.5f));
    }

    [Fact]
    public void CreateRangeValidatesBeforeMutatingStore()
    {
        using var store = new SpriteStore2D(2);
        var descriptors = new[]
        {
            SpriteDescriptor2D.Default,
            SpriteDescriptor2D.Default with { Size = Vector2.Zero }
        };
        var handles = new SpriteHandle2D[2];
        Assert.Throws<ArgumentOutOfRangeException>(() => store.CreateRange(descriptors, handles));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void UnsupportedFlagsAreRejected()
    {
        using var store = new SpriteStore2D(1);
        var handle = store.CreateHandle();
        Assert.Throws<ArgumentOutOfRangeException>(() => store.SetFlags(handle, (SpriteFlags2D)(1u << 31)));
    }

    [Fact]
    public void SnapshotLeasePreventsOverwriteAndPreservesPublishedData()
    {
        using var store = new SpriteStore2D(4);
        var handle = store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(4f, 7f) });
        Assert.True(store.PublishSnapshot());
        using var first = store.AcquireSnapshot();
        store.SetPosition(handle, new Vector2(20f, 30f));
        Assert.True(store.PublishSnapshot());
        Assert.Equal(new Vector2(4f, 7f), first.Span[0].Position);
        using var second = store.AcquireSnapshot();
        Assert.Equal(new Vector2(20f, 30f), second.Span[0].Position);
    }

    [Fact]
    public void PlannerPreservesStableLayerOrderAndOnlyBatchesAdjacentState()
    {
        using var store = new SpriteStore2D(8);
        var textureA = new SpriteTextureHandle2D(9, 0, 1);
        var textureB = new SpriteTextureHandle2D(9, 1, 1);
        store.CreateHandle(SpriteDescriptor2D.Default with { Layer = 1, OrderInLayer = 5, Texture = textureA, Tint = new ColorRgba2D(1f, 0f, 0f, 1f) });
        store.CreateHandle(SpriteDescriptor2D.Default with { Layer = 0, OrderInLayer = 5, Texture = textureB, Tint = new ColorRgba2D(0f, 1f, 0f, 1f) });
        store.CreateHandle(SpriteDescriptor2D.Default with { Layer = 1, OrderInLayer = 5, Texture = textureA, Tint = new ColorRgba2D(0f, 0f, 1f, 1f) });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        var plan = BuildRetainedPlan(planner, snapshot);
        Assert.Equal(3, plan.InstanceCount);
        Assert.Equal(3, plan.BatchCount);
        Assert.Equal(0xFF00FF00u, plan.Instances[0].PackedColor);
        Assert.Equal(0xFF0000FFu, plan.Instances[1].PackedColor);
        Assert.Equal(0xFFFF0000u, plan.Instances[2].PackedColor);
    }

    [Fact]
    public void MissingAndExplicitWhiteTexturesShareOneBatch()
    {
        using var store = new SpriteStore2D(2);
        var white = new SpriteTextureHandle2D(7, 3, 1);
        store.CreateHandle(SpriteDescriptor2D.Default with { Texture = SpriteTextureHandle2D.Invalid, OrderInLayer = 0 });
        store.CreateHandle(SpriteDescriptor2D.Default with { Texture = white, OrderInLayer = 1 });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        var plan = BuildRetainedPlan(planner, snapshot, white);
        Assert.Equal(1, plan.BatchCount);
        Assert.Equal(white, plan.Batches[0].Texture);
    }

    [Fact]
    public void SpriteGpuInstanceHasPortableFortyEightByteAbi()
        => Assert.Equal(SpriteGpuInstance2D.SizeInBytes, Marshal.SizeOf<SpriteGpuInstance2D>());

    [Fact]
    public void TextureRegistryPremultipliesStraightAlphaAtUpload()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var handle = textures.CreateRgba8(1, 1, new byte[] { 200, 100, 50, 128 }, SpriteAlphaMode2D.Straight);
        var info = textures.GetInfo(handle);
        var create = resources.CaptureResource(info.Texture);
        Assert.Equal(new byte[] { 100, 50, 25, 128 }, create.Data.ToArray());
    }

    [Fact]
    public void TextureRegistryPremultipliesSrgbInLinearSpace()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var handle = textures.CreateRgba8(1, 1, new byte[] { 200, 100, 50, 128 }, SpriteAlphaMode2D.Straight, srgb: true);
        var create = resources.CaptureResource(textures.GetInfo(handle).Texture);
        Assert.Equal(new byte[] { 147, 72, 34, 128 }, create.Data.ToArray());
    }

    [Fact]
    public void RendererRejectsTextureRegistryFromDifferentRhiRegistry()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(1);
        using var rendererResources = new RhiResourceRegistry2D();
        using var textureResources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(textureResources);
        Assert.Throws<ArgumentException>(() => new SpriteRenderer2D(scene, store, rendererResources, textures));
    }

    [Fact]
    public void RendererRecordsOneDrawForCompatibleSprites()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(16);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D { InitialSpriteCapacity = 16 });
        for (var index = 0; index < 10; index++)
            store.CreateHandle(SpriteDescriptor2D.Default with { Position = new Vector2(index * 2f, 0f), OrderInLayer = index });
        store.PublishSnapshot();
        scene.Step(1d / 60d);
        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(1280, 720, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();
        Assert.Equal(1, commands.RenderPassCount);
        Assert.Equal(1, commands.DrawCallCount);
        Assert.Equal(10, renderer.LastStatistics.SubmittedSprites);
        Assert.Equal(1, renderer.LastStatistics.BatchCount);
    }

    private static SpriteRenderPlan2D BuildRetainedPlan(SpriteRenderPlanner2D planner, in SpriteSnapshotLease2D snapshot, SpriteTextureHandle2D defaultTexture = default)
    {
        planner.BeginFrame(ReadOnlySpan<NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var camera = new Camera2D { VirtualResolution = new Vector2(1_000_000f), PixelSnapping = false };
        return planner.BuildView(0, camera.CreateView(new Vector2(1024f)), defaultTexture);
    }
}
