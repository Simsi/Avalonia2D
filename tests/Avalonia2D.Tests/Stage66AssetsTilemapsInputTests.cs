using System.Numerics;
using System.Text;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;
using Avalonia2D.Scene.Input;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Tests;

public sealed class Stage66AssetsTilemapsInputTests
{
    [Fact]
    public async Task TextureAssetsDeduplicateGpuContentAndRequireExplicitGpuCommit()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var assets = new AssetManager2D();
        var memory = new MemoryAssetProvider2D();
        assets.AddProvider(memory);
        using var gpuAssets = new TextureAssetManager2D(assets, textures);
        var pixels = Enumerable.Repeat(new byte[] { 220, 80, 40, 255 }, 4).SelectMany(static p => p).ToArray();
        var encoded = TextureAssetImporter2D.EncodeRawRgba8(2, 2, pixels);
        var a = new ResourceKey2D("a.rgba"); var b = new ResourceKey2D("b.rgba");
        memory.Set(a, encoded, "image/x-avalonia2d-rgba8");
        memory.Set(b, encoded, "image/x-avalonia2d-rgba8");

        var first = await gpuAssets.LoadAsync(a);
        var second = await gpuAssets.LoadAsync(b);
        Assert.Equal(TextureAssetResidencyState2D.PendingGpuUpload, gpuAssets.GetInfo(first).State);
        Assert.False(gpuAssets.TryGetRegion(first, out _));
        Assert.Equal(2, gpuAssets.ProcessGpuUploads());
        Assert.True(gpuAssets.GetRegion(first).Handle.IsValid);
        Assert.True(gpuAssets.GetRegion(second).Handle.IsValid);
        var stats = gpuAssets.GetStatistics();
        Assert.Equal(1, stats.UniqueGpuContentCount);
        Assert.Equal(1, stats.GpuDeduplicationHits);
    }

    [Fact]
    public async Task PortablePngDecoderValidatesCrcAndProducesExactRgba8()
    {
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGPgEpHTAAAAzQBlapmEQgAAAABJRU5ErkJggg==");
        var key = new ResourceKey2D("pixel.png");
        var source = new AssetSource2D(key, bytes, "image/png", "v1", "test");
        var importer = new TextureAssetImporter2D();
        var imported = await importer.ImportAsync(source, new AssetImportContext2D(key, source.ContentId, source.ContentType));
        var decoded = Assert.IsType<DecodedTextureAsset2D>(imported.Value);
        Assert.Equal(1, decoded.Width);
        Assert.Equal(1, decoded.Height);
        Assert.Equal(new byte[] { 10, 20, 30, 40 }, decoded.Pixels);

        bytes[29] ^= 0x01; // corrupt IDAT payload without updating its CRC
        var corrupt = new AssetSource2D(key, bytes, "image/png", "v2", "test");
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await importer.ImportAsync(corrupt, new AssetImportContext2D(key, corrupt.ContentId, corrupt.ContentType)));
    }


    [Fact]
    public async Task OversizedSharedAssetIsNotEvictedBeforeFirstCallerAcquiresReference()
    {
        using var assets = new AssetManager2D(1L * 1024L * 1024L);
        var memory = new MemoryAssetProvider2D();
        var key = new ResourceKey2D("oversized.asset");
        memory.Set(key, new byte[] { 1 }, "application/x-test");
        assets.AddProvider(memory);
        assets.RegisterImporter(new OversizedTestAssetImporter2D());

        var handle = await assets.LoadAsync<OversizedTestAsset2D>(key);
        Assert.True(handle.IsValid);
        Assert.NotNull(assets.Get(handle));
        Assert.Equal(1, assets.GetInfo(handle).ReferenceCount);
        Assert.Equal(1, assets.GetStatistics().ResidentAssetCount);

        assets.Release(handle);
        Assert.Equal(0, assets.GetStatistics().ResidentAssetCount);
    }

    [Fact]
    public async Task ThrowingAssetDisposalDoesNotAbortBudgetEviction()
    {
        using var assets = new AssetManager2D(1L * 1024L * 1024L);
        var memory = new MemoryAssetProvider2D();
        var key = new ResourceKey2D("throwing-dispose.asset");
        memory.Set(key, new byte[] { 9 }, "application/x-test");
        assets.AddProvider(memory);
        assets.RegisterImporter(new ThrowingDisposableAssetImporter2D());

        var handle = await assets.LoadAsync<ThrowingDisposableAsset2D>(key);
        assets.Release(handle);
        Assert.Equal(0, assets.GetStatistics().ResidentAssetCount);
    }

    [Fact]
    public async Task CancelledOnlySharedLoadIsTrimmedAfterProducerCompletes()
    {
        using var assets = new AssetManager2D(1L * 1024L * 1024L);
        var memory = new MemoryAssetProvider2D();
        var key = new ResourceKey2D("cancelled-oversized.asset");
        memory.Set(key, new byte[] { 3 }, "application/x-test");
        assets.AddProvider(memory);
        var importer = new DelayedOversizedAssetImporter2D();
        assets.RegisterImporter(importer);
        using var cancellation = new CancellationTokenSource();

        var load = assets.LoadAsync<OversizedTestAsset2D>(key, cancellation.Token).AsTask();
        await importer.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await load);

        importer.Release.TrySetResult(true);
        await importer.Completed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(SpinWait.SpinUntil(() => assets.GetStatistics().InFlightLoadCount == 0, TimeSpan.FromSeconds(5)));
        Assert.Equal(0, assets.GetStatistics().ResidentAssetCount);
        Assert.Equal(0, assets.GetStatistics().ResidentBytes);
    }

    [Fact]
    public async Task ImportedDisposableIsReleasedWhenManagerDiesBeforeCacheCommit()
    {
        var assets = new AssetManager2D();
        var memory = new MemoryAssetProvider2D();
        var key = new ResourceKey2D("delayed.asset");
        memory.Set(key, new byte[] { 2 }, "application/x-test");
        assets.AddProvider(memory);
        var importer = new DelayedDisposableAssetImporter2D();
        assets.RegisterImporter(importer);

        var load = assets.LoadAsync<DisposableTestAsset2D>(key).AsTask();
        await importer.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        assets.Dispose();
        importer.Release.TrySetResult(true);

        await Assert.ThrowsAsync<ObjectDisposedException>(async () => { await load; });
        await importer.Disposed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void TileMutationsBecomeQueryableOnlyAfterPublication()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var set = CreateTileSet(textures);
        var map = new Tilemap2D(set, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(32f) });
        var layer = map.AddLayer("ground");
        map.SetTile(layer, 2, 3, new TileCell2D(1));
        Assert.False(map.TryPick(new Vector2(2.5f * 32f, 3.5f * 32f), false, out _));
        Assert.Equal(1, map.PublishChanges());
        Assert.True(map.TryPick(new Vector2(2.5f * 32f, 3.5f * 32f), false, out var hit));
        Assert.Equal(new TileCoordinate2D(2, 3), hit.Tile);

        map.SetTile(layer, 2, 3, TileCell2D.Empty);
        Assert.True(map.TryPick(new Vector2(2.5f * 32f, 3.5f * 32f), false, out _));
        map.PublishChanges();
        Assert.False(map.TryPick(new Vector2(2.5f * 32f, 3.5f * 32f), false, out _));
    }

    [Fact]
    public void TileSpatialQueriesUsePublishedCollisionMetadataAndBoundedVisits()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var set = CreateTileSet(textures);
        var map = new Tilemap2D(set, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(16f) });
        var layer = map.AddLayer("collision");
        map.SetTiles(layer, [new TileWrite2D(2, 0, new TileCell2D(2)), new TileWrite2D(3, 0, new TileCell2D(1))]);
        map.PublishChanges();
        var hits = new TilemapHit2D[4];
        var query = map.QueryArea(new RectF2D(0, 0, 80, 16), hits, collisionOnly: true, maximumTileVisits: 16);
        Assert.Equal(1, query.MatchCount);
        Assert.False(query.BudgetExceeded);
        Assert.Equal(new TileCoordinate2D(2, 0), hits[0].Tile);
        Assert.True(map.Raycast(new Vector2(0, 8), Vector2.UnitX, 100f, collisionOnly: true, out var rayHit));
        Assert.Equal(new TileCoordinate2D(2, 0), rayHit.Tile);
        var limited = map.QueryArea(new RectF2D(0, 0, 1024, 1024), Span<TilemapHit2D>.Empty, maximumTileVisits: 2);
        Assert.True(limited.BudgetExceeded);
    }

    [Fact]
    public void TiledJsonImporterHandlesInfiniteChunksAndFlipFlags()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var set = CreateTileSet(textures);
        const string json = """
        {"orientation":"orthogonal","tilewidth":16,"tileheight":16,"infinite":true,
         "layers":[{"type":"tilelayer","name":"Ground","visible":true,"chunks":[{"x":-1,"y":2,"width":2,"height":1,"data":[1,2147483650]}]}]}
        """;
        var result = TiledJsonTilemapImporter2D.Import(Encoding.UTF8.GetBytes(json), set, new TiledTilemapImportOptions2D { ChunkSize = 16 });
        Assert.Equal(1, result.ImportedLayers);
        Assert.Equal(2, result.ImportedTiles);
        Assert.True(result.Tilemap.TryPick(new Vector2(-8, 40), false, out var first));
        Assert.Equal(1, first.Cell.TileId);
        Assert.True(result.Tilemap.TryPick(new Vector2(8, 40), false, out var second));
        Assert.Equal(2, second.Cell.TileId);
        Assert.True((second.Cell.Transform & TileTransformFlags2D.FlipX) != 0);
    }

    [Fact]
    public void InputStatePublishesMultiplePointerKindsWithoutReplacingPrimaryMouse()
    {
        var input = new InputState2D();
        input.SetPointer(10, new Vector2(10), new Vector2(10), PointerButtons2D.None, 0, true, PointerDeviceKind2D.Mouse);
        input.SetPointer(20, new Vector2(20), new Vector2(20), PointerButtons2D.Left, 0, true, PointerDeviceKind2D.Touch);
        var snapshot = input.Publish(1);
        Assert.Equal(2, snapshot.Pointers.Count);
        Assert.Equal(10, snapshot.Pointer.PointerId);
        Assert.Equal(PointerDeviceKind2D.Touch, snapshot.Pointers[1].DeviceKind);
        Assert.Equal(PointerButtons2D.Left, snapshot.Pointers[1].Pressed);
    }

    [Fact]
    public void ReleasedTouchPointerIsPublishedOnceThenRetired()
    {
        var input = new InputState2D();
        input.SetPointer(20, new Vector2(20), new Vector2(20), PointerButtons2D.Left, 0, true, PointerDeviceKind2D.Touch);
        input.Publish(1);
        input.SetPointer(20, new Vector2(24), new Vector2(24), PointerButtons2D.None, 0, true, PointerDeviceKind2D.Touch);
        var released = input.Publish(2);
        Assert.Equal(1, released.Pointers.Count);
        Assert.Equal(PointerButtons2D.Left, released.Pointers[0].Released);
        Assert.Equal(0, input.PointerCount);
        Assert.Equal(0, input.Publish(3).Pointers.Count);
    }

    [Fact]
    public async Task SparseChunkStreamerPublishesAndEvictsProviderOwnedChunks()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var set = CreateTileSet(textures);
        var map = new Tilemap2D(set, new TilemapOptions2D { ChunkSize = 16, TileSize = new Vector2(16f) });
        var layer = map.AddLayer("streamed");
        var provider = new MemoryTileChunkProvider2D();
        var cells = new TileCell2D[16 * 16];
        cells[0] = new TileCell2D(1);
        provider.Set(layer, new TileChunkCoordinate2D(0, 0), cells, "v1");
        var streamer = new TilemapChunkStreamer2D(map, layer, provider) { KeepAliveUpdates = 0, MaximumLoadsPerUpdate = 8 };

        var loaded = await streamer.UpdateAsync(new RectF2D(0, 0, 128, 128), preloadMarginChunks: 0);
        Assert.Equal(1, loaded.LoadedChunks);
        Assert.Equal(1, loaded.PublishedChunks);
        Assert.True(map.TryPick(new Vector2(8, 8), false, out _));

        provider.Remove(layer, new TileChunkCoordinate2D(0, 0));
        var evicted = await streamer.UpdateAsync(new RectF2D(0, 0, 128, 128), preloadMarginChunks: 0);
        Assert.Equal(1, evicted.EvictedChunks);
        Assert.False(map.TryPick(new Vector2(8, 8), false, out _));
    }

    [Fact]
    public void SpritePickingReturnsActualTopDrawOrder()
    {
        using var scene = new Scene2D();
        using var store = new SpriteStore2D(4);
        using var resources = new RhiResourceRegistry2D();
        using var renderer = new SpriteRenderer2D(scene, store, resources, options: new SpriteRendererOptions2D { InitialSpriteCapacity = 4 });
        var lower = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(100), OrderInLayer = 1 });
        var upper = store.CreateHandle(SpriteDescriptor2D.Default with { Size = new Vector2(100), OrderInLayer = 10 });
        store.PublishSnapshot();
        scene.Step(1d / 60d);
        var encoder = new RhiCommandEncoder2D(resources);
        renderer.RecordFrame(encoder, new RhiFrameContext2D(640, 360, 1, 1, 1, ColorRgba2D.Black));
        encoder.Finish();
        Assert.True(renderer.TryPickWorldPoint(Vector2.Zero, out var hit));
        Assert.Equal(upper, hit.Sprite);
        Assert.NotEqual(lower, hit.Sprite);
    }


    private sealed class OversizedTestAsset2D
    {
    }

    private sealed class OversizedTestAssetImporter2D : AssetImporter2D<OversizedTestAsset2D>
    {
        public override bool CanImport(in AssetSource2D source) => true;
        public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(AssetImportResult2D.From(new OversizedTestAsset2D(), 2L * 1024L * 1024L));
    }

    private sealed class ThrowingDisposableAsset2D : IDisposable
    {
        public void Dispose() => throw new InvalidOperationException("dispose failure");
    }

    private sealed class ThrowingDisposableAssetImporter2D : AssetImporter2D<ThrowingDisposableAsset2D>
    {
        public override bool CanImport(in AssetSource2D source) => true;
        public override ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(AssetImportResult2D.From(new ThrowingDisposableAsset2D(), 2L * 1024L * 1024L));
    }

    private sealed class DelayedOversizedAssetImporter2D : AssetImporter2D<OversizedTestAsset2D>
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanImport(in AssetSource2D source) => true;

        public override async ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(true);
            await Release.Task.ConfigureAwait(false);
            Completed.TrySetResult(true);
            return AssetImportResult2D.From(new OversizedTestAsset2D(), 2L * 1024L * 1024L);
        }
    }

    private sealed class DisposableTestAsset2D : IDisposable
    {
        private readonly TaskCompletionSource<bool> _disposed;
        public DisposableTestAsset2D(TaskCompletionSource<bool> disposed) => _disposed = disposed;
        public void Dispose() => _disposed.TrySetResult(true);
    }

    private sealed class DelayedDisposableAssetImporter2D : AssetImporter2D<DisposableTestAsset2D>
    {
        public TaskCompletionSource<bool> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Disposed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool CanImport(in AssetSource2D source) => true;

        public override async ValueTask<AssetImportResult2D> ImportAsync(AssetSource2D source, AssetImportContext2D context, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult(true);
            // Deliberately ignore manager cancellation: the manager must still dispose a value returned after its lifetime ended.
            await Release.Task.ConfigureAwait(false);
            return AssetImportResult2D.From(new DisposableTestAsset2D(Disposed), 16);
        }
    }

    private static TileSet2D CreateTileSet(SpriteTextureRegistry2D textures)
    {
        var set = new TileSet2D();
        set.Set(new TileDefinition2D { TileId = 1, Texture = textures.White, Sampling = SpriteSampling2D.Nearest });
        set.Set(new TileDefinition2D { TileId = 2, Texture = textures.White, Sampling = SpriteSampling2D.Nearest, Collision = new TileCollisionMetadata2D(true, Tag: "solid") });
        return set;
    }
}
