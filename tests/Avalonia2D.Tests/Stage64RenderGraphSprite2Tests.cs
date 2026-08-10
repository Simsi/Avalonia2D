using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Tests;

public sealed class Stage64RenderGraphSprite2Tests
{
    [Fact]
    public void RenderGraphRetainsTransientTargetsAndOrdersReadAfterWrite()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var intermediate = builder.CreateTexture(RenderGraphTextureDescriptor2D.SurfaceRelative(0.5f, 0.5f, RhiTextureFormat2D.Rgba8UnormSrgb, label: "half-res"));
        RhiResourceHandle2D retainedTexture = default;
        RhiResourceHandle2D resizedTexture = default;
        var recordCount = 0;
        var first = builder.AddPass("offscreen", pass => pass.SetColorTarget(intermediate), context =>
        {
            var currentTexture = context.GetTexture(intermediate);
            if (recordCount == 0) retainedTexture = currentTexture;
            else if (recordCount == 1) Assert.Equal(retainedTexture, currentTexture);
            else resizedTexture = currentTexture;
            using var pass = context.BeginRenderPass();
            pass.SetViewport(new RhiViewport2D(0, 0, context.GetTextureSize(intermediate).Width, context.GetTextureSize(intermediate).Height));
        });
        builder.AddPass("present", pass =>
        {
            pass.Read(intermediate);
            pass.DependsOn(first);
            pass.SetPresentationTarget();
        }, context =>
        {
            Assert.True(context.GetTexture(intermediate).IsValid);
            using var pass = context.BeginRenderPass();
        });

        using var graph = builder.Compile(resources);
        var encoder = new RhiCommandEncoder2D(resources);
        graph.RecordFrame(encoder, new RhiFrameContext2D(800, 600, 1, 1, 1, ColorRgba2D.Black));
        recordCount++;
        var firstBuffer = encoder.Finish();
        Assert.Equal(2, firstBuffer.RenderPassCount);
        Assert.Equal(1, graph.TextureCount);
        Assert.True(retainedTexture.IsValid);

        encoder.Reset();
        graph.RecordFrame(encoder, new RhiFrameContext2D(800, 600, 2, 2, 2, ColorRgba2D.Black));
        recordCount++;
        Assert.Equal(2, encoder.Finish().RenderPassCount);

        encoder.Reset();
        graph.RecordFrame(encoder, new RhiFrameContext2D(1024, 768, 3, 3, 3, ColorRgba2D.Black));
        recordCount++;
        Assert.Equal(2, encoder.Finish().RenderPassCount);
        Assert.True(resizedTexture.IsValid);
        Assert.NotEqual(retainedTexture, resizedTexture);
    }

    [Fact]
    public void RenderGraphRejectsTransientReadBeforeWriter()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var texture = builder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(64, 64));
        builder.AddPass("invalid-read", pass => { pass.Read(texture); pass.SetPresentationTarget(); }, context => { });
        Assert.Throws<InvalidOperationException>(() => builder.Compile(resources));
    }


    [Fact]
    public void RenderGraphRejectsReadOrLoadAfterDiscardedContents()
    {
        using var resources = new RhiResourceRegistry2D();

        var readBuilder = new RenderGraphBuilder2D();
        var readTexture = readBuilder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(32, 32));
        readBuilder.AddPass("discard", pass => pass.SetColorTarget(readTexture, storeOperation: RhiStoreOperation2D.Discard), _ => { });
        readBuilder.AddPass("read", pass => { pass.Read(readTexture); pass.SetPresentationTarget(); }, _ => { });
        Assert.Throws<InvalidOperationException>(() => readBuilder.Compile(resources));

        var loadBuilder = new RenderGraphBuilder2D();
        var loadTexture = loadBuilder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(32, 32));
        loadBuilder.AddPass("discard", pass => pass.SetColorTarget(loadTexture, storeOperation: RhiStoreOperation2D.Discard), _ => { });
        loadBuilder.AddPass("load", pass => pass.SetColorTarget(loadTexture, RhiLoadOperation2D.Load), _ => { });
        Assert.Throws<InvalidOperationException>(() => loadBuilder.Compile(resources));
    }

    [Fact]
    public void RenderGraphRejectsLoadBeforeTransientContentsExist()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var texture = builder.CreateTexture(RenderGraphTextureDescriptor2D.Fixed(32, 32));
        builder.AddPass("invalid-load", pass => pass.SetColorTarget(texture, RhiLoadOperation2D.Load), _ => { });
        Assert.Throws<InvalidOperationException>(() => builder.Compile(resources));
    }

    [Fact]
    public void SpriteBlendModeIsPartOfTheBatchState()
    {
        using var store = new SpriteStore2D(8);
        var modes = Enum.GetValues<SpriteBlendMode2D>();
        for (var i = 0; i < modes.Length; i++)
            store.CreateHandle(SpriteDescriptor2D.Default with { OrderInLayer = i, BlendMode = modes[i], AlphaCutoff = modes[i] == SpriteBlendMode2D.Cutout ? 0.4f : 0f });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        planner.BeginFrame(ReadOnlySpan<Avalonia2D.Scene.World.NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var camera = new Camera2D { VirtualResolution = new System.Numerics.Vector2(4096f), PixelSnapping = false };
        var plan = planner.BuildView(0, camera.CreateView(new System.Numerics.Vector2(1024f)), default);
        Assert.Equal(modes.Length, plan.BatchCount);
        Assert.Equal(modes.Length - 1, plan.BlendTransitions);
    }


    [Fact]
    public void SpriteShaderVariantIsPartOfTheBatchState()
    {
        using var store = new SpriteStore2D(4);
        store.CreateHandle(SpriteDescriptor2D.Default with { OrderInLayer = 0, ShaderVariant = SpriteShaderVariant2D.Textured });
        store.CreateHandle(SpriteDescriptor2D.Default with { OrderInLayer = 1, ShaderVariant = SpriteShaderVariant2D.Grayscale });
        store.PublishSnapshot();
        using var snapshot = store.AcquireSnapshot();
        var planner = new SpriteRenderPlanner2D();
        planner.BeginFrame(ReadOnlySpan<Avalonia2D.Scene.World.NodeSnapshot2D>.Empty, 1);
        planner.ApplySnapshot(snapshot);
        var camera = new Camera2D { VirtualResolution = new System.Numerics.Vector2(4096f), PixelSnapping = false };
        var plan = planner.BuildView(0, camera.CreateView(new System.Numerics.Vector2(1024f)), default);
        Assert.Equal(2, plan.BatchCount);
        Assert.Equal(1, plan.ShaderTransitions);
    }

    [Fact]
    public void CommandEncoderSuppressesRedundantPassStateCommands()
    {
        using var resources = new RhiResourceRegistry2D();
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(ColorRgba2D.Black)))
        {
            var viewport = new RhiViewport2D(0, 0, 320, 180, 0.1f, 0.9f);
            pass.SetViewport(viewport);
            pass.SetViewport(viewport);
            var scissor = new RhiScissorRect2D(4, 4, 64, 64);
            pass.SetScissorRect(scissor);
            pass.SetScissorRect(scissor);
            pass.DisableScissor();
            pass.DisableScissor();
            pass.SetBlendConstant(ColorRgba2D.White);
            pass.SetBlendConstant(ColorRgba2D.White);
            pass.SetStencilReference(7);
            pass.SetStencilReference(7);
        }
        var buffer = encoder.Finish();
        Assert.Equal(7, buffer.CommandCount); // begin + viewport + scissor + disable + blend + stencil + end
    }

    [Fact]
    public void SpatialIndexUsesCoarseAndLargeTiersAndRemovesWithoutCellSearch()
    {
        var index = new SpriteSpatialIndex2D(16f, 128f, maximumFineCellsPerSprite: 4, maximumCoarseCellsPerSprite: 4);
        index.Update(1, new RectF2D(0, 0, 8, 8), true);
        index.Update(2, new RectF2D(0, 0, 80, 80), true);
        index.Update(3, new RectF2D(-1000, -1000, 2000, 2000), true);
        Assert.True(index.FineCellCount > 0);
        Assert.True(index.CoarseCellCount > 0);
        Assert.Equal(1, index.LargeObjectCount);
        var results = Array.Empty<int>();
        Assert.True(index.Query(new RectF2D(-16, -16, 64, 64), ref results) >= 2);
        index.Remove(2);
        index.Remove(3);
        Assert.Equal(0, index.LargeObjectCount);
        Assert.Equal(1, index.IndexedCount);
    }

    [Fact]
    public void PassWithoutDepthRejectsDefinedDepthSemantics()
    {
        using var resources = new RhiResourceRegistry2D();
        var encoder = new RhiCommandEncoder2D(resources);
        Assert.Throws<InvalidOperationException>(() => BeginInvalidDepthlessPass(encoder));
    }

    private static void BeginInvalidDepthlessPass(RhiCommandEncoder2D encoder)
    {
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
            renderTarget: default,
            depthStencilLoadOperation: RhiLoadOperation2D.Load,
            depthStencilStoreOperation: RhiStoreOperation2D.Discard));
    }

    [Fact]
    public void ColorSpaceAndBlendPresetsAreExplicit()
    {
        var linear = new RhiTextureDescriptor2D(8, 8, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.RenderTarget);
        var srgb = new RhiTextureDescriptor2D(8, 8, RhiTextureFormat2D.Rgba8UnormSrgb, RhiTextureUsage2D.RenderTarget);
        Assert.Equal(RhiColorSpace2D.Linear, linear.ColorSpace);
        Assert.Equal(RhiColorSpace2D.Srgb, srgb.ColorSpace);
        Assert.False(RhiBlendState2D.Opaque.Enabled);
        Assert.True(RhiBlendState2D.Additive.Enabled);
        Assert.True(RhiBlendState2D.Multiply.Enabled);
        Assert.True(RhiBlendState2D.Screen.Enabled);
    }
}
