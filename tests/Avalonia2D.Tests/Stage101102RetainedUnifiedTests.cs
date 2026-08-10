using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Rendering;
using Avalonia2D.Render2D.Shapes;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;

namespace Avalonia2D.Tests;

public sealed class Stage101102RetainedUnifiedTests
{
    [Fact]
    public void ShapeValuePublicationEmitsOneRetainedChangeWithoutOrderingRevision()
    {
        var scene = new ShapeScene2D();
        var handle = scene.Create(new ShapeDescriptor2D { Size = new Vector2(16f, 12f), Layer = 4 });
        Assert.True(scene.PublishChanges());
        var publication = scene.PublicationVersion;
        var ordering = scene.OrderingPublicationVersion;

        scene.Update(handle, scene.Get(handle) with { Position = new Vector2(3f, 5f) });
        scene.Update(handle, scene.Get(handle) with { Rotation = .25f });
        Assert.True(scene.PublishChanges());

        var changes = new RetainedSceneChange2D<ShapeHandle2D>[4];
        var read = scene.ReadChangesSince(publication, changes);
        Assert.False(read.HasGap);
        Assert.False(read.Truncated);
        Assert.Equal(1, read.Count);
        Assert.Equal(handle, changes[0].Handle);
        Assert.Equal(RetainedSceneChangeKind2D.Updated, changes[0].Kind);
        Assert.Equal(ordering, scene.OrderingPublicationVersion);

        scene.Update(handle, scene.Get(handle) with { Layer = 5 });
        Assert.True(scene.PublishChanges());
        Assert.True(scene.OrderingPublicationVersion > ordering);
    }

    [Fact]
    public void VectorValuePublicationEmitsOneRetainedChangeWithoutOrderingRevision()
    {
        var scene = new VectorScene2D();
        var mesh = new VectorPathMesh2D([new Vector2(0f, 0f), new Vector2(8f, 0f), new Vector2(0f, 8f)]);
        var handle = scene.Create(new VectorMeshDescriptor2D { Mesh = mesh, Layer = -3 });
        Assert.True(scene.PublishChanges());
        var publication = scene.PublicationVersion;
        var ordering = scene.OrderingPublicationVersion;

        scene.Update(handle, scene.Get(handle) with { Transform = Matrix3x2.CreateTranslation(7f, 11f) });
        scene.Update(handle, scene.Get(handle) with { Color = new ColorRgba2D(.2f, .8f, .4f, 1f) });
        Assert.True(scene.PublishChanges());

        var changes = new RetainedSceneChange2D<VectorMeshHandle2D>[4];
        var read = scene.ReadChangesSince(publication, changes);
        Assert.Equal(1, read.Count);
        Assert.False(read.HasGap);
        Assert.Equal(handle, changes[0].Handle);
        Assert.Equal(ordering, scene.OrderingPublicationVersion);
    }

    [Fact]
    public void RetainedJournalDetectsPartialPublicationOverwrite()
    {
        var journal = new RetainedSceneChangeJournal2D<int>(64);
        for (var publication = 1L; publication <= 34; publication++)
        {
            journal.Append(new RetainedSceneChange2D<int>(publication, (int)(publication * 2), RetainedSceneChangeKind2D.Updated));
            journal.Append(new RetainedSceneChange2D<int>(publication, (int)(publication * 2 + 1), RetainedSceneChangeKind2D.Updated));
        }

        var destination = new RetainedSceneChange2D<int>[64];
        var read = journal.ReadSince(1, destination);
        Assert.True(read.HasGap);
        Assert.True(journal.ReadSince(0, destination).HasGap);
    }

    [Fact]
    public void UnifiedEngineRendererUsesOneGraphicsPassForEveryBuiltInPrimitiveFamily()
    {
        using var engine = Engine2D.CreateBuilder().Build();
        engine.CreateEntity("shape").AddShape(new ShapeDescriptor2D
        {
            Size = new Vector2(40f, 30f),
            Layer = -20,
            Fill = new ColorRgba2D(.2f, .4f, .8f, 1f)
        });
        engine.CreateEntity("vector").AddVector(new VectorMeshDescriptor2D
        {
            Mesh = new VectorPathMesh2D([new Vector2(-10f, -10f), new Vector2(10f, -10f), new Vector2(0f, 10f)]),
            Paint = VectorPaint2D.Solid(new ColorRgba2D(.9f, .3f, .2f, 1f)),
            Layer = 20
        });

        using var resources = new RhiResourceRegistry2D();
        using var renderer = engine.CreateRenderer(resources);
        engine.CreateEntity("sprite").AddSprite(SpriteDescriptor2D.Default with
        {
            Texture = renderer.Textures.White,
            Size = new Vector2(16f),
            Layer = -10
        });

        var sdf = new byte[] { 128 };
        var font = new FontAsset2D(
            "Stage10-unified", .8f, -.2f, .1f,
            [
                new FontGlyph2D('A', .6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D(0xfffd, .6f, Vector2.Zero, Vector2.One, 1, 1, sdf)
            ]);
        engine.CreateEntity("text").AddText(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("A", font, ColorRgba2D.White)],
            FontSize = 16f,
            Layer = 30
        });

        var tileSet = new TileSet2D();
        tileSet.Set(new TileDefinition2D { TileId = 1, Texture = renderer.Textures.White });
        var tilemap = engine.CreateEntity("tilemap").AddTilemap(tileSet, new TilemapOptions2D
        {
            ChunkSize = 16,
            TileSize = new Vector2(16f)
        });
        tilemap.RenderLayer = 0;
        var tileLayer = tilemap.AddLayer("ground");
        tilemap.SetTile(tileLayer, 0, 0, new TileCell2D(1));
        engine.Step(1d / 60d);

        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(1, commands.RenderPassCount);
        Assert.Equal(1, renderer.Statistics.RenderPassCount);
        Assert.Equal(5, renderer.Statistics.RenderPacketCount);
        Assert.Equal(5, renderer.Statistics.LayerCount);
        Assert.True(commands.DrawCallCount >= 5);
    }



    [Fact]
    public void TextValueMutationRebuildsOnlyChangedRetainedBlock()
    {
        var sdf = new byte[] { 128 };
        var font = new FontAsset2D(
            "Stage10-retained", .8f, -.2f, .1f,
            [
                new FontGlyph2D('A', .6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D('B', .6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D(0xfffd, .6f, Vector2.Zero, Vector2.One, 1, 1, sdf)
            ]);

        using var engine = Engine2D.CreateBuilder().Build();
        var first = engine.CreateEntity("text-a").AddText(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("AAA", font, ColorRgba2D.White)],
            FontSize = 16f,
            Layer = 1
        });
        engine.CreateEntity("text-b").AddText(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("AAA", font, ColorRgba2D.White)],
            FontSize = 16f,
            Layer = 2
        });
        engine.CreateEntity("text-c").AddText(new TextBlockDescriptor2D
        {
            Spans = [new TextSpan2D("AAA", font, ColorRgba2D.White)],
            FontSize = 16f,
            Layer = 3
        });
        engine.Step(1d / 60d);

        using var resources = new RhiResourceRegistry2D();
        using var renderer = engine.CreateRenderer(resources);
        var firstEncoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(firstEncoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        _ = firstEncoder.Finish();
        Assert.Equal(3, renderer.Text.Statistics.RebuiltLayouts);

        first.Descriptor = first.Descriptor with
        {
            Spans = [new TextSpan2D("AAB", font, ColorRgba2D.White)]
        };
        engine.Step(1d / 60d);

        var secondEncoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(secondEncoder, new RhiFrameContext2D(640, 360, 2, 2, 1, ColorRgba2D.Black));
        _ = secondEncoder.Finish();
        Assert.Equal(1, renderer.Text.Statistics.RebuiltLayouts);
    }

    [Fact]
    public void RenderGraphFusesOptedInCompatibleLogicalPasses()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var first = builder.AddPass(
            "fused-a",
            pass =>
            {
                pass.SetPresentationTarget(RhiLoadOperation2D.Clear, RhiStoreOperation2D.Store, ColorRgba2D.Black);
                pass.AllowPassFusion();
            },
            static context => { using var pass = context.BeginRenderPass(); });
        builder.AddPass(
            "fused-b",
            pass =>
            {
                pass.SetPresentationTarget(RhiLoadOperation2D.Load, RhiStoreOperation2D.Store);
                pass.DependsOn(first);
                pass.AllowPassFusion();
            },
            static context => { using var pass = context.BeginRenderPass(); });

        using var graph = builder.Compile(resources);
        var encoder = new RhiCommandEncoder2D(resources);
        graph.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(2, graph.ResourceStatistics.LogicalRenderPasses);
        Assert.Equal(1, graph.ResourceStatistics.PhysicalRenderPasses);
        Assert.Equal(1, graph.ResourceStatistics.FusedRenderPasses);
        Assert.Equal(1, commands.RenderPassCount);
    }

    [Fact]
    public void RenderGraphKeepsCompatiblePassesSeparateWithoutExplicitFusionOptIn()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var first = builder.AddPass(
            "separate-a",
            pass => pass.SetPresentationTarget(RhiLoadOperation2D.Clear, RhiStoreOperation2D.Store, ColorRgba2D.Black),
            static context => { using var pass = context.BeginRenderPass(); });
        builder.AddPass(
            "separate-b",
            pass =>
            {
                pass.SetPresentationTarget(RhiLoadOperation2D.Load, RhiStoreOperation2D.Store);
                pass.DependsOn(first);
            },
            static context => { using var pass = context.BeginRenderPass(); });

        using var graph = builder.Compile(resources);
        var encoder = new RhiCommandEncoder2D(resources);
        graph.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();

        Assert.Equal(2, graph.ResourceStatistics.LogicalRenderPasses);
        Assert.Equal(2, graph.ResourceStatistics.PhysicalRenderPasses);
        Assert.Equal(0, graph.ResourceStatistics.FusedRenderPasses);
        Assert.Equal(2, commands.RenderPassCount);
    }

    [Fact]
    public void DirtyRangeCanBeMarkedWithoutPerElementTemporaryStorage()
    {
        var dirty = new DirtyIndexSet2D();
        dirty.AddRange(1024, 4096);
        DirtyIndexRange2D[] ranges = Array.Empty<DirtyIndexRange2D>();
        var count = dirty.BuildRanges(ref ranges, mergeGap: 0, maximumRanges: 8);

        Assert.Equal(1, count);
        Assert.Equal(new DirtyIndexRange2D(1024, 4096), ranges[0]);
    }
}
