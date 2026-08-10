using System.Text;
using System.Numerics;
using Avalonia2D.Engine;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Materials;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Tests;

public sealed class Stage105106RenderGraphWorldTests
{
    [Fact]
    public void RenderGraphAliasesNonOverlappingTransientBuffers()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var a = builder.CreateBuffer(new RenderGraphBufferDescriptor2D(4096, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination, "a"));
        var b = builder.CreateBuffer(new RenderGraphBufferDescriptor2D(4096, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination, "b"));
        RhiResourceHandle2D aHandle = default;
        RhiResourceHandle2D bHandle = default;

        builder.AddPass("a-write", pass => { pass.Write(a); pass.SetPresentationTarget(); }, context =>
        {
            aHandle = context.GetBuffer(a);
            using var pass = context.BeginRenderPass();
        });
        builder.AddPass("a-read", pass => { pass.Read(a); pass.SetPresentationTarget(RhiLoadOperation2D.Load); }, context =>
        {
            Assert.Equal(aHandle, context.GetBuffer(a));
            using var pass = context.BeginRenderPass();
        });
        builder.AddPass("b-write", pass => { pass.Write(b); pass.SetPresentationTarget(RhiLoadOperation2D.Load); }, context =>
        {
            bHandle = context.GetBuffer(b);
            using var pass = context.BeginRenderPass();
        });
        builder.AddPass("b-read", pass => { pass.Read(b); pass.SetPresentationTarget(RhiLoadOperation2D.Load); }, context =>
        {
            Assert.Equal(bHandle, context.GetBuffer(b));
            using var pass = context.BeginRenderPass();
        });

        using var graph = builder.Compile(resources);
        Assert.Equal(2, graph.ResourceStatistics.LogicalBuffers);
        Assert.Equal(1, graph.ResourceStatistics.PhysicalBuffers);
        Assert.Equal(1, graph.ResourceStatistics.AliasedBuffers);
        var encoder = new RhiCommandEncoder2D(resources);
        graph.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1, 1, ColorRgba2D.Black));
        _ = encoder.Finish();
        Assert.True(aHandle.IsValid);
        Assert.Equal(aHandle, bHandle);
    }

    [Fact]
    public void RenderGraphRejectsTransientBufferReadBeforeWriter()
    {
        using var resources = new RhiResourceRegistry2D();
        var builder = new RenderGraphBuilder2D();
        var buffer = builder.CreateBuffer(new RenderGraphBufferDescriptor2D(256, RhiBufferUsage2D.Vertex));
        builder.AddPass("read-first", pass => { pass.Read(buffer); pass.SetPresentationTarget(); }, _ => { });
        Assert.Throws<InvalidOperationException>(() => builder.Compile(resources));
    }

    [Fact]
    public void SharedRenderGraphPoolReusesBuffersAcrossGraphsIgnoringLabels()
    {
        using var resources = new RhiResourceRegistry2D();
        using var pool = new RenderGraphResourcePool2D(resources);
        var firstHandle = RecordSingleBufferGraph(resources, pool, "first");
        Assert.True(firstHandle.IsValid);
        Assert.True(pool.RetainedBytes >= 1024);
        var secondHandle = RecordSingleBufferGraph(resources, pool, "second");
        Assert.Equal(firstHandle, secondHandle);
        Assert.True(pool.RetainedBytes >= 1024);
    }

    [Fact]
    public void MaterialBindingIsRetainedAndAppliesOwnPipeline()
    {
        using var resources = new RhiResourceRegistry2D();
        var shaders = new ShaderAsset2D(
            "#version 300 es\nvoid main(){ vec2 p=vec2((gl_VertexID<<1)&2,gl_VertexID&2); gl_Position=vec4(p*2.0-1.0,0,1); }",
            "#version 300 es\nprecision highp float; layout(std140) uniform Params { vec4 color; }; out vec4 c; void main(){ c=color; }",
            "stage105-material");
        var asset = new MaterialPipelineAsset2D(
            shaders,
            Array.Empty<RhiVertexBufferLayout2D>(),
            [new RhiBindingLayoutEntry2D(0, "Params", RhiBindingKind2D.UniformBuffer, RhiShaderStageMask2D.Fragment)]);
        using var material = new Material2D(resources, asset);
        var bytes = new byte[16];
        BitConverter.GetBytes(1f).CopyTo(bytes, 0);
        BitConverter.GetBytes(.5f).CopyTo(bytes, 4);
        BitConverter.GetBytes(.25f).CopyTo(bytes, 8);
        BitConverter.GetBytes(1f).CopyTo(bytes, 12);
        using var binding = material.CreateBinding(new MaterialParameterBlock2D(
            uniforms: [new MaterialUniformParameter2D(0, bytes)], label: "stage105-binding"));
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(ColorRgba2D.Black)))
        {
            binding.Apply(pass);
            pass.Draw(3);
        }
        var commands = encoder.Finish();
        Assert.Equal(1, commands.RenderPassCount);
        Assert.Equal(1, commands.DrawCallCount);
    }

    [Fact]
    public void RenderFeatureRecordsInsideUnifiedEnginePass()
    {
        using var engine = Engine2D.CreateBuilder().AddRenderFeature(static () => new ProbeFeature()).Build();
        using var resources = new RhiResourceRegistry2D();
        using var renderer = engine.CreateRenderer(resources);
        var feature = Assert.IsType<ProbeFeature>(renderer.RenderFeatures[0]);
        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(320, 180, 1, 1, 1, ColorRgba2D.Black));
        var commands = encoder.Finish();
        Assert.Equal(1, feature.PrepareCount);
        Assert.Equal(1, feature.RecordCount);
        Assert.Equal(1, renderer.Statistics.CustomFeaturePackets);
        Assert.Equal(0, renderer.Statistics.CustomFeatureDrawCalls);
        Assert.Equal(1, commands.RenderPassCount);
    }

    [Fact]
    public void TilemapPublishesOnlyDirtyChunksAndRebaseIsChunkAligned()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var tiles = new TileSet2D();
        tiles.Set(new TileDefinition2D { TileId = 1, Texture = textures.White });
        var map = new Tilemap2D(tiles, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(32f) });
        var layer = map.AddLayer("ground");
        map.SetTile(layer, 0, 0, new TileCell2D(1));
        map.SetTile(layer, 1, 1, new TileCell2D(1));
        Assert.Equal(1, map.PendingDirtyChunkCount);
        Assert.Equal(1, map.PublishChanges());
        Assert.Equal(0, map.PendingDirtyChunkCount);

        Assert.True(map.TryRebaseRenderOriginNear(new Vector2(32f * 16f * 10f, 0f), 2, out var delta));
        Assert.NotEqual(Vector2.Zero, delta);
        Assert.Equal(0, map.RenderOrigin.X % map.Options.ChunkSize);
        Assert.Equal(0, map.RenderOrigin.Y % map.Options.ChunkSize);
    }


    [Fact]
    public void TileSetMutationRebuildsOnlyChunksUsingChangedTileId()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var tileSet = new TileSet2D();
        tileSet.Set(new TileDefinition2D { TileId = 1, Texture = textures.White, Tint = ColorRgba2D.White });
        tileSet.Set(new TileDefinition2D { TileId = 2, Texture = textures.White, Tint = new ColorRgba2D(.5f, .5f, 1f, 1f) });
        var map = new Tilemap2D(tileSet, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(8f) });
        var layer = map.AddLayer("ground");
        map.SetTile(layer, 0, 0, new TileCell2D(1));
        map.SetTile(layer, 16, 0, new TileCell2D(2));
        map.PublishChanges();
        var camera = new Avalonia2D.Scene.Cameras.Camera2D { VirtualResolution = new Vector2(1024f, 512f), PixelSnapping = false };
        using var renderer = new TilemapRenderer2D(map, camera, resources, textures) { MaximumResidentChunks = 16 };

        var firstEncoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(firstEncoder, new RhiFrameContext2D(1024, 512, 1, 1, 1, ColorRgba2D.Black));
        _ = firstEncoder.Finish();
        Assert.Equal(2, renderer.LastStatistics.RebuiltChunks);

        tileSet.Set(tileSet.Get(1) with { Tint = new ColorRgba2D(1f, .2f, .2f, 1f) });
        var secondEncoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(secondEncoder, new RhiFrameContext2D(1024, 512, 2, 2, 1, ColorRgba2D.Black));
        _ = secondEncoder.Finish();
        Assert.Equal(1, renderer.LastStatistics.RebuiltChunks);
    }

    [Fact]
    public void CompiledTileChunkRoundTripsAndProviderQueriesSparseManifest()
    {
        const int chunkSize = 16;
        var cells = new TileCell2D[chunkSize * chunkSize];
        for (var i = 0; i < cells.Length; i++)
            if ((i % 17) == 0) cells[i] = new TileCell2D(7, TileTransformFlags2D.FlipX);
        var encoded = CompiledTileChunkAsset2D.Encode(cells, chunkSize);
        var decoded = CompiledTileChunkAsset2D.Decode(encoded, chunkSize);
        Assert.Equal(cells, decoded);

        var source = new MemoryCompiledTileChunkSource2D();
        source.Set("world/0/2,-3.a2dchk", encoded);
        var provider = new CompiledTileChunkProvider2D(
            chunkSize, [new CompiledTileChunkEntry2D(4, new TileChunkCoordinate2D(2, -3), "world/0/2,-3.a2dchk", "v1")], source);
        var result = provider.QueryChunksAsync(4, new TileChunkRange2D(0, -5, 8, 2), 8).AsTask().GetAwaiter().GetResult();
        var payload = Assert.Single(result.Chunks);
        Assert.Equal(new TileChunkCoordinate2D(2, -3), payload.Coordinate);
        Assert.Equal("v1", payload.VersionToken);
        Assert.Equal(cells, payload.Cells.ToArray());
    }

    [Fact]
    public void CompiledResidencyProviderLoadsOnlyBudgetedMissingChunks()
    {
        const int chunkSize = 16;
        var tileSet = new TileSet2D();
        var map = new Tilemap2D(tileSet, new TilemapOptions2D { ChunkSize = chunkSize, TileSize = new Vector2(32f) });
        var layer = map.AddLayer("streamed");
        var source = new CountingCompiledSource();
        var entries = new List<CompiledTileChunkEntry2D>();
        for (var x = 0; x < 3; x++)
        {
            var cells = new TileCell2D[chunkSize * chunkSize];
            var key = $"chunk-{x}";
            source.Set(key, CompiledTileChunkAsset2D.Encode(cells, chunkSize));
            entries.Add(new CompiledTileChunkEntry2D(layer, new TileChunkCoordinate2D(x, 0), key, $"v{x}"));
        }
        var provider = new CompiledTileChunkProvider2D(chunkSize, entries, source);
        var streamer = new TilemapChunkStreamer2D(map, layer, provider)
        {
            MaximumProviderResults = 8,
            MaximumLoadsPerUpdate = 1,
            MaximumResidentChunks = 8,
            KeepAliveUpdates = 0
        };
        var bounds = new RectF2D(0f, 0f, chunkSize * 32f * 3f, chunkSize * 32f);

        var first = streamer.UpdateAsync(bounds, 0).AsTask().GetAwaiter().GetResult();
        Assert.Equal(3, first.ProviderChunks);
        Assert.Equal(1, first.LoadedChunks);
        Assert.Equal(1, source.ReadCount);
        var second = streamer.UpdateAsync(bounds, 0).AsTask().GetAwaiter().GetResult();
        Assert.Equal(1, second.LoadedChunks);
        Assert.Equal(2, source.ReadCount);
        var third = streamer.UpdateAsync(bounds, 0).AsTask().GetAwaiter().GetResult();
        Assert.Equal(1, third.LoadedChunks);
        Assert.Equal(3, source.ReadCount);
        var warm = streamer.UpdateAsync(bounds, 0).AsTask().GetAwaiter().GetResult();
        Assert.Equal(0, warm.LoadedChunks);
        Assert.Equal(3, source.ReadCount);
        Assert.Equal(3, warm.ResidentChunks);
    }

    [Fact]
    public void TiledImporterClearsReservedBit29OutsideHexAndRejectsHexRotationFlags()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var tileSet = new TileSet2D();
        tileSet.Set(new TileDefinition2D { TileId = 1, Texture = textures.White });
        const string orthogonal = """
            {"orientation":"orthogonal","tilewidth":32,"tileheight":32,"layers":[{"type":"tilelayer","name":"ground","width":1,"height":1,"data":[268435457]}]}
            """;
        var imported = TiledJsonTilemapImporter2D.Import(Encoding.UTF8.GetBytes(orthogonal), tileSet, new TiledTilemapImportOptions2D { ChunkSize = 16 });
        Assert.Equal(new TileCell2D(1), imported.Tilemap.GetTile(1, 0, 0));

        const string hexagonal = """
            {"orientation":"hexagonal","staggeraxis":"y","staggerindex":"odd","hexsidelength":16,"tilewidth":32,"tileheight":32,"layers":[{"type":"tilelayer","name":"ground","width":1,"height":1,"data":[536870913]}]}
            """;
        Assert.Throws<NotSupportedException>(() => TiledJsonTilemapImporter2D.Import(Encoding.UTF8.GetBytes(hexagonal), tileSet, new TiledTilemapImportOptions2D { ChunkSize = 16 }));
    }


    [Fact]
    public void DefaultTilemapProjectionParametersAreSafeForCommonProjectionPaths()
    {
        var tileSize = new Vector2(32f, 24f);
        var origin = new TileCoordinate2D(0, 0);
        var tile = new TileCoordinate2D(3, -2);

        var orthogonal = TilemapProjection2D.TileToLocal(tile, origin, tileSize, TilemapProjectionKind2D.Orthogonal, default);
        Assert.Equal(new Vector2(96f, -48f), orthogonal);

        var diamond = TilemapProjection2D.TileToLocal(tile, origin, tileSize, TilemapProjectionKind2D.IsometricDiamond);
        Assert.True(float.IsFinite(diamond.X));
        Assert.True(float.IsFinite(diamond.Y));

        var staggered = TilemapProjection2D.TileToLocal(tile, origin, tileSize, TilemapProjectionKind2D.StaggeredIsometric);
        Assert.True(float.IsFinite(staggered.X));
        Assert.True(float.IsFinite(staggered.Y));

        var map = new Tilemap2D(new TileSet2D(), new TilemapOptions2D { TileSize = tileSize });
        Assert.Equal(TilemapStaggerAxis2D.Y, map.Options.ProjectionParameters.StaggerAxis);
        Assert.Equal(TilemapStaggerIndex2D.Odd, map.Options.ProjectionParameters.StaggerIndex);
    }

    [Theory]
    [InlineData(TilemapProjectionKind2D.StaggeredIsometric)]
    [InlineData(TilemapProjectionKind2D.Hexagonal)]
    public void ExpandedTilemapProjectionRoundTripsTileCenters(TilemapProjectionKind2D projection)
    {
        var size = new Vector2(64f, 48f);
        var parameters = projection == TilemapProjectionKind2D.Hexagonal
            ? new TilemapProjectionParameters2D(TilemapStaggerAxis2D.Y, TilemapStaggerIndex2D.Odd, 18f)
            : new TilemapProjectionParameters2D(TilemapStaggerAxis2D.Y, TilemapStaggerIndex2D.Odd, 0f);
        var origin = new TileCoordinate2D(1_000_000_000L, -1_000_000_000L);
        var tile = new TileCoordinate2D(origin.X + 13, origin.Y - 9);
        var topLeft = TilemapProjection2D.TileToLocal(tile, origin, size, projection, parameters);
        var center = topLeft + size * .5f;
        Assert.Equal(tile, TilemapProjection2D.WorldToTile(center, origin, size, projection, parameters));
    }

    private static RhiResourceHandle2D RecordSingleBufferGraph(RhiResourceRegistry2D resources, RenderGraphResourcePool2D pool, string label)
    {
        var builder = new RenderGraphBuilder2D();
        var buffer = builder.CreateBuffer(new RenderGraphBufferDescriptor2D(1024, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.CopyDestination, label));
        RhiResourceHandle2D handle = default;
        builder.AddPass("write", pass => { pass.Write(buffer); pass.SetPresentationTarget(); }, context =>
        {
            handle = context.GetBuffer(buffer);
            using var pass = context.BeginRenderPass();
        });
        using (var graph = builder.Compile(resources, pool))
        {
            var encoder = new RhiCommandEncoder2D(resources);
            graph.RecordFrame(encoder, new RhiFrameContext2D(64, 64, 1, 1, 1, ColorRgba2D.Black));
            _ = encoder.Finish();
        }
        return handle;
    }

    private sealed class CountingCompiledSource : ICompiledTileChunkSource2D
    {
        private readonly Dictionary<string, byte[]> _payloads = new(StringComparer.Ordinal);
        public int ReadCount { get; private set; }
        public void Set(string key, byte[] payload) => _payloads.Add(key, payload);
        public ValueTask<ReadOnlyMemory<byte>> ReadAsync(string assetKey, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadCount++;
            return ValueTask.FromResult<ReadOnlyMemory<byte>>(_payloads[assetKey]);
        }
    }

    private sealed class ProbeFeature() : RenderFeature2D(layer: 17, insertionPoint: RenderFeatureInsertionPoint2D.AfterShapes, label: "probe")
    {
        public int PrepareCount { get; private set; }
        public int RecordCount { get; private set; }
        protected override void OnPrepare(in RenderFeatureViewContext2D context) => PrepareCount++;
        protected override void OnRecord(RhiRenderPassEncoder2D pass, in RenderFeatureViewContext2D context) => RecordCount++;
    }
}
