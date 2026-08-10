using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Avalonia2D.Render2D.Picking;
using Avalonia2D.Render2D.Spatial;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Tests;

public sealed class Stage96MassiveWorldSpatialTests
{
    [Fact]
    public void TileProjectionKeepsLongOriginSplitBeyondFloatAndDoubleIntegerPrecision()
    {
        var origin = new TileCoordinate2D(9_100_000_000_000_000L, -9_100_000_000_000_000L);
        var tile = new TileCoordinate2D(origin.X + 123, origin.Y - 77);
        var size = new Vector2(64f, 32f);
        var local = TilemapProjection2D.TileToLocal(tile, origin, size, TilemapProjectionKind2D.IsometricDiamond);
        var roundTrip = TilemapProjection2D.WorldToTile(local + new Vector2(.01f, .01f), origin, size, TilemapProjectionKind2D.IsometricDiamond);
        Assert.Equal(tile, roundTrip);

        var orthogonal = TilemapProjection2D.WorldToTile(new Vector2(3.25f * 32f, -2.5f * 32f), origin, new Vector2(32f), TilemapProjectionKind2D.Orthogonal);
        Assert.Equal(origin.X + 3, orthogonal.X);
        Assert.Equal(origin.Y - 3, orthogonal.Y);
    }

    [Fact]
    public void LargeWorldControllerRebasesWithoutConvertingAbsoluteOriginToFloat()
    {
        var map = new Tilemap2D(new TileSet2D(), new TilemapOptions2D { TileSize = new Vector2(32f), Projection = TilemapProjectionKind2D.Orthogonal });
        var start = new TileCoordinate2D(9_100_000_000_000_000L, 7_700_000_000_000_000L);
        map.RebaseRenderOrigin(start);
        var controller = new TilemapLargeWorldController2D(map, rebaseThresholdTiles: 128, originAlignmentTiles: 64);

        Assert.True(controller.TryRebase(new Vector2(320f * 32f, -196f * 32f), out var shift));
        Assert.Equal(start, shift.PreviousOrigin);
        Assert.Equal(0L, shift.NewOrigin.X & 63L);
        Assert.Equal(0L, shift.NewOrigin.Y & 63L);
        Assert.True(shift.Changed);
    }

    [Fact]
    public void DynamicTreeRejectsStaleGenerationAndQueriesUpdatedBounds()
    {
        var tree = new DynamicAabbTree2D<string>(fatMargin: .5f);
        var old = tree.Insert(new RectF2D(0, 0, 10, 10), "old");
        Assert.True(tree.Remove(old));
        var current = tree.Insert(new RectF2D(100, 100, 10, 10), "current");
        Assert.False(tree.TryGet(old, out _, out _));
        Assert.True(tree.Update(current, new RectF2D(20, 20, 8, 8)));
        var hits = new SpatialProxyHit2D<string>[2];
        Assert.Equal(1, tree.QueryPoint(new Vector2(22, 22), hits));
        Assert.Equal("current", hits[0].Value);
    }

    [Fact]
    public void RenderPickingUsesLayerOrderAndStableSequence()
    {
        var picking = new RenderPickingIndex2D<string>();
        picking.Insert(new RectF2D(0, 0, 20, 20), "background", RenderPickKind2D.Shape, -10, 100);
        var top = picking.Insert(new RectF2D(0, 0, 20, 20), "sprite", RenderPickKind2D.Sprite, 5, 0);
        picking.Insert(new RectF2D(0, 0, 20, 20), "later", RenderPickKind2D.Text, 5, 0);
        Assert.True(picking.TryPickTop(new Vector2(5, 5), out var hit));
        Assert.Equal("later", hit.Item.Value);
        picking.UpdateOrder(top, 20, 0);
        Assert.True(picking.TryPickTop(new Vector2(5, 5), out hit));
        Assert.Equal("sprite", hit.Item.Value);
    }

    [Fact]
    public void TiledImporterReadsIsometricBase64ZlibPayload()
    {
        var raw = new byte[4 * sizeof(uint)];
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(0, 4), 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4, 4), 2u);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(8, 4), 0u);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(12, 4), 3u);
        byte[] compressed;
        using (var output = new MemoryStream())
        {
            using (var zlib = new ZLibStream(output, CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(raw);
            compressed = output.ToArray();
        }
        var json = $$"""
        {"orientation":"isometric","tilewidth":64,"tileheight":32,"layers":[{"type":"tilelayer","name":"Ground","width":2,"height":2,"encoding":"base64","compression":"zlib","data":"{{Convert.ToBase64String(compressed)}}"}]}
        """;
        var result = TiledJsonTilemapImporter2D.Import(Encoding.UTF8.GetBytes(json), new TileSet2D());
        Assert.Equal(TilemapProjectionKind2D.IsometricDiamond, result.Tilemap.Options.Projection);
        Assert.Equal(3, result.ImportedTiles);
        Assert.Equal(1, result.Tilemap.GetTile(1, 0, 0).TileId);
        Assert.Equal(3, result.Tilemap.GetTile(1, 1, 1).TileId);
    }
    [Fact]
    public void TileProjectionRejectsGpuCoordinatesOutsideFiniteFloatRange()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TilemapProjection2D.TileOffsetToLocal(
            long.MaxValue,
            0,
            new Vector2(1e30f, 1f),
            TilemapProjectionKind2D.Orthogonal));
    }

    [Fact]
    public void TileRaycastStopsAtLongCoordinateBoundaryWithoutWrapping()
    {
        var map = new Tilemap2D(new TileSet2D(), new TilemapOptions2D
        {
            TileSize = new Vector2(32f),
            Projection = TilemapProjectionKind2D.Orthogonal
        });
        map.RebaseRenderOrigin(new TileCoordinate2D(long.MaxValue, 0));

        Assert.False(map.Raycast(Vector2.Zero, Vector2.UnitX, 10_000f, collisionOnly: false, out _, maximumTileVisits: 32));
        Assert.Equal(long.MaxValue, map.RenderOrigin.X);
    }

    [Fact]
    public void TilemapRebaseRejectsLongDeltaOverflowWithoutChangingOrigin()
    {
        var map = new Tilemap2D(new TileSet2D(), new TilemapOptions2D { TileSize = Vector2.One });
        map.RebaseRenderOrigin(new TileCoordinate2D(long.MaxValue, 0));
        Assert.Throws<OverflowException>(() => map.RebaseRenderOrigin(new TileCoordinate2D(long.MinValue, 0)));
        Assert.Equal(long.MaxValue, map.RenderOrigin.X);
    }

}
