using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Materials;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Animation;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Render2D.Lighting;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Tests;

public sealed class Stage117118ResourcesSubsystemTests
{
    [Fact]
    public void AtlasArrayPoolIsBoundedByPhysicalByteBudgetAndReleasedWhenEmpty()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 512,
            PageHeight = 512,
            MaximumPages = 64,
            MaximumArrayPoolBytes = 2L * 1024L * 1024L,
            PageResidency = RhiResourceResidency2D.GpuMutable,
            Mutability = TextureAtlasMutability2D.Dynamic
        });

        var region = atlas.AddRegion(8, 8, Solid(8, 8, 255));
        var stats = atlas.GetStatistics();
        Assert.Equal(1, stats.PageCount);
        Assert.Equal(1, stats.ArrayPoolCount);
        Assert.Equal(2, stats.ResidentArrayLayers);
        Assert.Equal(2L * 1024L * 1024L, stats.ResidentGpuBytes);
        var texture = atlas.GetRegionInfo(region).Texture;
        Assert.Equal(RhiResourceResidency2D.GpuMutable, resources.GetDescriptor<RhiTextureDescriptor2D>(textures.ResolveTexture(texture)).Residency);

        atlas.RemoveRegion(region);
        stats = atlas.GetStatistics();
        Assert.Equal(0, stats.PageCount);
        Assert.Equal(0, stats.ArrayPoolCount);
        Assert.Equal(0, stats.ResidentGpuBytes);
    }

    [Fact]
    public void AtlasAdmissionEstimatesOnlyRemainingPhysicalLayersNearMaximumPages()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 512,
            PageHeight = 512,
            MaximumPages = 3,
            ArrayLayersPerPool = 2,
            MaximumArrayPoolBytes = 64L * 1024L * 1024L,
            PaddingPixels = 0,
            ExtrusionPixels = 0,
            Mutability = TextureAtlasMutability2D.Dynamic
        });

        var page = Solid(512, 512, 64);
        atlas.AddRegion(512, 512, page);
        atlas.AddRegion(512, 512, page);

        const long onePageBytes = 512L * 512L * 4L;
        Assert.Equal(onePageBytes, atlas.EstimateAdditionalResidentBytesForRegion(512, 512));

        atlas.AddRegion(512, 512, page);
        var stats = atlas.GetStatistics();
        Assert.Equal(3, stats.PageCount);
        Assert.Equal(3, stats.ResidentArrayLayers);
        Assert.Equal(onePageBytes * 3, stats.ResidentGpuBytes);
    }


    [Fact]
    public async Task TextureBudgetReductionCannotSilentlyUndercutLivePhysicalResidency()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var assets = new AssetManager2D();
        var memory = new MemoryAssetProvider2D();
        assets.AddProvider(memory);
        using var gpuAssets = new TextureAssetManager2D(assets, textures, gpuBudgetBytes: 256L * 1024L * 1024L);
        var key = new ResourceKey2D("budget-live.rgba");
        memory.Set(key, TextureAssetImporter2D.EncodeRawRgba8(1, 1, [20, 40, 60, 255]), "image/x-avalonia2d-rgba8");

        var handle = await gpuAssets.LoadAsync(key);
        Assert.Equal(1, gpuAssets.ProcessGpuUploads());
        var resident = gpuAssets.GetStatistics().EstimatedGpuBytes;
        Assert.Equal(64L * 1024L * 1024L, resident);

        Assert.Throws<TextureResidencyBudgetException2D>(() => gpuAssets.GpuBudgetBytes = 32L * 1024L * 1024L);
        Assert.Equal(256L * 1024L * 1024L, gpuAssets.GpuBudgetBytes);
        Assert.Equal(resident, gpuAssets.GetStatistics().EstimatedGpuBytes);

        gpuAssets.Release(handle);
        gpuAssets.GpuBudgetBytes = 32L * 1024L * 1024L;
        Assert.Equal(32L * 1024L * 1024L, gpuAssets.GpuBudgetBytes);
        Assert.Equal(0, gpuAssets.GetStatistics().EstimatedGpuBytes);

        var nextKey = new ResourceKey2D("budget-reduced.rgba");
        memory.Set(nextKey, TextureAssetImporter2D.EncodeRawRgba8(1, 1, [80, 100, 120, 255]), "image/x-avalonia2d-rgba8");
        _ = await gpuAssets.LoadAsync(nextKey);
        Assert.Equal(1, gpuAssets.ProcessGpuUploads());
        Assert.Equal(16L * 1024L * 1024L, gpuAssets.GetStatistics().EstimatedGpuBytes);
    }

    [Fact]
    public void MaterialBindingsShareOneAlignedPackedParameterTable()
    {
        using var resources = new RhiResourceRegistry2D();
        var shaders = new ShaderAsset2D(
            "#version 300 es\nvoid main(){gl_Position=vec4(0.0);}",
            "#version 300 es\nprecision highp float;layout(std140)uniform A{vec4 a;};layout(std140)uniform B{vec4 b;};out vec4 c;void main(){c=a+b;}",
            "stage117-material");
        using var material = new Material2D(resources, new MaterialPipelineAsset2D(
            shaders,
            Array.Empty<RhiVertexBufferLayout2D>(),
            [
                new RhiBindingLayoutEntry2D(0, "A", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Fragment),
                new RhiBindingLayoutEntry2D(1, "B", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Fragment)
            ]));
        var firstData = new byte[16];
        var secondData = new byte[16];
        BitConverter.GetBytes(1f).CopyTo(firstData, 0);
        BitConverter.GetBytes(2f).CopyTo(secondData, 0);
        var parameters = new MaterialParameterBlock2D(uniforms:
        [
            new MaterialUniformParameter2D(0, firstData),
            new MaterialUniformParameter2D(1, secondData)
        ]);

        using var first = material.CreateBinding(parameters);
        using var second = material.CreateBinding(new MaterialParameterBlock2D(uniforms:
        [
            new MaterialUniformParameter2D(0, firstData),
            new MaterialUniformParameter2D(1, secondData)
        ]));

        Assert.Equal(first.BindGroup, second.BindGroup);
        var bind = resources.GetDescriptor<RhiBindGroupDescriptor2D>(first.BindGroup);
        Assert.Equal(2, bind.UniformBuffers.Length);
        Assert.Equal(bind.UniformBuffers[0].Buffer, bind.UniformBuffers[1].Buffer);
        Assert.Equal(0, bind.UniformBuffers[0].Offset);
        Assert.Equal(0, bind.UniformBuffers[1].Offset % 256);
        var stats = material.GetStatistics();
        Assert.Equal(1, stats.CachedParameterTables);
        Assert.Equal(2, stats.ActiveBindingLeases);
        Assert.Equal(1, stats.BindingCacheHits);
    }

    [Fact]
    public void VisualAnimationGpuStateCollapsesReleasedTailAndShrinksTexture()
    {
        using var store = new SpriteStore2D(512);
        using var resources = new RhiResourceRegistry2D();
        using var gpu = new SpriteVisualAnimationGpuResources2D(store.VisualAnimations, resources);
        var clip = new AnimationClip2D("tail-collapse", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.5f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true);
        var sprites = new SpriteHandle2D[500];
        var stateIndices = new int[sprites.Length];
        for (var index = 0; index < sprites.Length; index++)
        {
            var sprite = sprites[index] = store.CreateHandle(SpriteDescriptor2D.Default);
            store.VisualAnimations.Attach(sprite, clip);
            Assert.True(store.TryCaptureSlot(sprite.Index, out var snapshot));
            stateIndices[index] = snapshot.VisualAnimation.StateIndex;
            gpu.UpdateState(snapshot);
        }

        Assert.True(gpu.Flush());
        Assert.Equal(500, gpu.ActiveStateHighWater);
        Assert.Equal(2, resources.GetDescriptor<RhiTextureDescriptor2D>(gpu.StateTexture).Height);

        for (var index = 400; index < sprites.Length; index++)
            gpu.ClearState(stateIndices[index], sprites[index]);

        Assert.True(gpu.Flush());
        Assert.Equal(400, gpu.ActiveStateHighWater);
        Assert.Equal(1, resources.GetDescriptor<RhiTextureDescriptor2D>(gpu.StateTexture).Height);
    }

    [Fact]
    public void VisualAnimationStateSlotsReuseLowestHolesAfterPopulationReset()
    {
        using var store = new SpriteStore2D(512);
        using var resources = new RhiResourceRegistry2D();
        using var gpu = new SpriteVisualAnimationGpuResources2D(store.VisualAnimations, resources);
        var clip = new AnimationClip2D("slot-reuse", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.5f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true);

        var sprites = new SpriteHandle2D[500];
        var stateIndices = new int[sprites.Length];
        for (var index = 0; index < sprites.Length; index++)
        {
            var sprite = sprites[index] = store.CreateHandle(SpriteDescriptor2D.Default);
            store.VisualAnimations.Attach(sprite, clip);
            Assert.True(store.TryCaptureSlot(sprite.Index, out var snapshot));
            stateIndices[index] = snapshot.VisualAnimation.StateIndex;
            gpu.UpdateState(snapshot);
        }
        gpu.Flush();

        for (var index = 0; index < sprites.Length; index++)
        {
            store.VisualAnimations.Detach(sprites[index]);
            gpu.ClearState(stateIndices[index], sprites[index]);
        }
        gpu.Flush();
        Assert.Equal(0, gpu.ActiveStateHighWater);

        for (var index = 0; index < 10; index++)
        {
            var sprite = store.CreateHandle(SpriteDescriptor2D.Default);
            store.VisualAnimations.Attach(sprite, clip);
            Assert.True(store.TryCaptureSlot(sprite.Index, out var snapshot));
            Assert.InRange(snapshot.VisualAnimation.StateIndex, 1, 10);
            gpu.UpdateState(snapshot);
        }
        gpu.Flush();

        Assert.Equal(10, gpu.ActiveStateHighWater);
        Assert.Equal(1, resources.GetDescriptor<RhiTextureDescriptor2D>(gpu.StateTexture).Height);
    }

    [Fact]
    public void VisualAnimationGpuResourcesDisposeEverySupersededTextureAcrossRepeatedResizes()
    {
        using var store = new SpriteStore2D(512);
        using var resources = new RhiResourceRegistry2D();
        var gpu = new SpriteVisualAnimationGpuResources2D(store.VisualAnimations, resources);
        var clip = new AnimationClip2D("superseded-textures", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(.25f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ], loop: true);
        var sprites = new SpriteHandle2D[500];
        var stateIndices = new int[sprites.Length];
        for (var index = 0; index < sprites.Length; index++)
        {
            var sprite = sprites[index] = store.CreateHandle(SpriteDescriptor2D.Default);
            store.VisualAnimations.Attach(sprite, clip);
            Assert.True(store.TryCaptureSlot(sprite.Index, out var snapshot));
            stateIndices[index] = snapshot.VisualAnimation.StateIndex;
            gpu.UpdateState(snapshot);
        }

        Assert.True(gpu.Flush());
        for (var index = 400; index < sprites.Length; index++)
            gpu.ClearState(stateIndices[index], sprites[index]);
        Assert.True(gpu.Flush());

        // No explicit ReleaseSupersededResources call: Dispose must own every displaced texture,
        // including resources superseded by more than one resize before the renderer release point.
        gpu.Dispose();
        Assert.Equal(0, resources.CaptureStatistics().Textures);
    }

    [Fact]
    public void MaterialLeaseMayOutliveMaterialDisposalWithoutCorruptingCounters()
    {
        using var resources = new RhiResourceRegistry2D();
        var shaders = new ShaderAsset2D(
            "#version 300 es\nvoid main(){gl_Position=vec4(0.0);}",
            "#version 300 es\nprecision highp float;out vec4 c;void main(){c=vec4(1.0);}",
            "stage117-material-lifetime");
        var material = new Material2D(resources, new MaterialPipelineAsset2D(shaders, Array.Empty<RhiVertexBufferLayout2D>()));
        var lease = material.CreateBinding(new MaterialParameterBlock2D());
        Assert.Equal(1, material.GetStatistics().ActiveBindingLeases);

        material.Dispose();
        lease.Dispose();

        Assert.Equal(0, material.GetStatistics().ActiveBindingLeases);
    }

    [Fact]
    public void AnimationAutoPrecisionPromotesTransformsButKeepsColorDataCompact()
    {
        var transform = new AnimationClip2D("move", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(Vector2.Zero)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Vector2(new Vector2(100000f, .01f)))
            ])
        ]);
        var opacity = new AnimationClip2D("fade", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Opacity,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Float(0f)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Float(1f))
            ])
        ]);

        var precise = GpuAnimationTextureCompiler2D.Compile([transform], 60);
        var compact = GpuAnimationTextureCompiler2D.Compile([opacity], 60);
        Assert.Equal(GpuAnimationPrecision2D.Float32, precise.Precision);
        Assert.Equal(RhiTextureFormat2D.Rgba32Float, precise.Format);
        Assert.Equal(GpuAnimationPrecision2D.Normalized8, compact.Precision);
        Assert.Equal(RhiTextureFormat2D.Rgba8Unorm, compact.Format);
        Assert.Equal(precise.Width * precise.Height * precise.Layers * 16, precise.Pixels.Length);
        Assert.Equal(compact.Width * compact.Height * compact.Layers * 4, compact.Pixels.Length);
    }


    [Fact]
    public void AnimationLayersOfDifferentDurationsStillSpanTheFullTextureRow()
    {
        var shortClip = new AnimationClip2D("short", 1f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(Vector2.Zero)),
                new AnimationKeyframe2D(1f, AnimationValue2D.Vector2(new Vector2(10f, 0f)))
            ])
        ]);
        var longClip = new AnimationClip2D("long", 4f,
        [
            new AnimationTrack2D(AnimationProperty2D.Position,
            [
                new AnimationKeyframe2D(0f, AnimationValue2D.Vector2(Vector2.Zero)),
                new AnimationKeyframe2D(4f, AnimationValue2D.Vector2(new Vector2(40f, 0f)))
            ])
        ]);

        var asset = GpuAnimationTextureCompiler2D.Compile([shortClip, longClip], 60, GpuAnimationPrecision2D.Float32);
        var midpoint = asset.Width / 2;
        var floats = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(asset.Pixels.Span);
        var shortMidpointX = floats[midpoint * 4];
        Assert.InRange(shortMidpointX, 0.49f, 0.51f);
    }

    [Fact]
    public void VectorPathReusesFlattenedContoursUntilMutation()
    {
        var path = new VectorPath2D()
            .MoveTo(Vector2.Zero)
            .QuadraticTo(new Vector2(20, -20), new Vector2(40, 0), .2f)
            .LineTo(new Vector2(40, 40));

        _ = path.ToArray();
        _ = path.ToArray();
        Assert.Equal(1, path.FlattenCacheMisses);
        Assert.Equal(1, path.FlattenCacheHits);
        var revision = path.Revision;

        path.LineTo(new Vector2(0, 40));
        Assert.True(path.Revision > revision);
        _ = path.ToArray();
        Assert.Equal(2, path.FlattenCacheMisses);
    }

    [Fact]
    public void LightingCompactsHolesInsteadOfSubmittingSlotHighWater()
    {
        using var resources = new RhiResourceRegistry2D();
        var lights = new LightStore2D();
        lights.Create(new PointLight2D { Position = new Vector2(-20, 0), Radius = 20 });
        var middle = lights.Create(new PointLight2D { Position = Vector2.Zero, Radius = 20 });
        lights.Create(new PointLight2D { Position = new Vector2(20, 0), Radius = 20 });
        lights.PublishChanges();
        using var compositor = new LightingCompositor2D(resources, lights);
        var inputs = CreateLightingInputs(resources);
        var camera = new Camera2D { VirtualResolution = new Vector2(64f) };
        var view = camera.CreateView(new Vector2(64f));

        RecordLighting(compositor, resources, view, inputs, 1);
        Assert.Equal(3, compositor.Statistics.SubmittedLightSlots);
        lights.Destroy(middle);
        lights.PublishChanges();
        RecordLighting(compositor, resources, view, inputs, 2);

        Assert.Equal(2, compositor.Statistics.SubmittedLightSlots);
        Assert.Equal(1, compositor.Statistics.CompactedSlots);
        Assert.Equal(1, compositor.Statistics.PatchedLights);
    }

    [Fact]
    public void RenderGraphPoolReportsReuseAndTrimsOnlyToRequestedBudget()
    {
        using var resources = new RhiResourceRegistry2D();
        using var pool = new RenderGraphResourcePool2D(resources);
        var descriptor = new RhiBufferDescriptor2D(1024, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination, "pool-test");
        var first = pool.AcquireBuffer(descriptor);
        pool.ReleaseBuffer(first, descriptor);
        var second = pool.AcquireBuffer(new RhiBufferDescriptor2D(1024, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination, "same-physical-layout"));
        Assert.Equal(first, second);
        pool.ReleaseBuffer(second, descriptor);

        var stats = pool.GetStatistics();
        Assert.Equal(1, stats.BufferReuseHits);
        Assert.Equal(1, stats.BufferMisses);
        Assert.Equal(1024, stats.RetainedBytes);
        pool.MaximumRetainedBytes = 512;
        stats = pool.GetStatistics();
        Assert.Equal(0, stats.RetainedBytes);
        Assert.True(stats.EvictedResources >= 1);
    }

    private static LightingSurfaceInputs2D CreateLightingInputs(RhiResourceRegistry2D resources)
    {
        const RhiTextureUsage2D usage = RhiTextureUsage2D.Sampled | RhiTextureUsage2D.RenderTarget;
        return new LightingSurfaceInputs2D(
            resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage)),
            resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage)),
            resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.R8Unorm, usage)),
            resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.Rgba8Unorm, usage)),
            resources.CreateTexture(new RhiTextureDescriptor2D(64, 64, RhiTextureFormat2D.R8Unorm, usage)));
    }

    private static void RecordLighting(
        LightingCompositor2D compositor,
        RhiResourceRegistry2D resources,
        CameraView2D view,
        LightingSurfaceInputs2D inputs,
        long frameNumber)
    {
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black)))
        {
            pass.SetViewport(new RhiViewport2D(0, 0, 64, 64));
            compositor.Record(pass, new RhiFrameContext2D(64, 64, frameNumber, 0, 0, ColorRgba2D.Black), view, 64, 64, inputs, RhiTextureFormat2D.Rgba8Unorm);
        }
        _ = encoder.Finish();
    }

    private static byte[] Solid(int width, int height, byte value)
    {
        var data = new byte[checked(width * height * 4)];
        for (var i = 0; i < data.Length; i += 4)
        {
            data[i] = value; data[i + 1] = value; data[i + 2] = value; data[i + 3] = 255;
        }
        return data;
    }
}

