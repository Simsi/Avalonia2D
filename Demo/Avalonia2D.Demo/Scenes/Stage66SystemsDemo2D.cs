using System.Numerics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Scene;

namespace Avalonia2D.Demo.Scenes;

public sealed class Stage66SystemsDemo2D : IDisposable
{
    private readonly Scene2D _scene;
    private readonly MemoryAssetProvider2D _memory = new();
    private readonly ResourceKey2D _proceduralKey = new("demo/procedural.rgba");
    private TextureAssetHandle2D _proceduralTexture;
    private bool _assetApplied;
    private int _patternRevision;
    private bool _disposed;

    public Stage66SystemsDemo2D(Scene2D scene, Stage6RetainedDemo2D spriteDemo, RhiResourceRegistry2D resources)
    {
        _scene = scene;
        Assets = new AssetManager2D(64L * 1024L * 1024L);
        Assets.AddProvider(_memory);
        TextureAssets = new TextureAssetManager2D(Assets, spriteDemo.Renderer.Textures, gpuBudgetBytes: 128L * 1024L * 1024L);
        spriteDemo.Renderer.TextureAssets = TextureAssets;

        TileSet = new TileSet2D();
        for (var id = 1; id <= 4; id++)
        {
            var region = spriteDemo.GetShowcaseRegion(id * 7);
            TileSet.Set(new TileDefinition2D
            {
                TileId = id,
                Texture = region.PageTexture,
                UvRect = region.UvRect,
                Sampling = id == 4 ? SpriteSampling2D.Linear : SpriteSampling2D.Nearest,
                Tint = ColorRgba2D.White,
                Collision = new TileCollisionMetadata2D(id == 3, 1, uint.MaxValue, id == 3 ? "solid" : string.Empty)
            });
        }

        Tilemap = new Tilemap2D(TileSet, new TilemapOptions2D { ChunkSize = 32, TileSize = new Vector2(64f, 32f), Projection = TilemapProjectionKind2D.IsometricDiamond });
        BuildMap();
        TileRenderer = new TilemapRenderer2D(Tilemap, scene, resources, spriteDemo.Renderer.Textures)
        {
            ClearColor = new ColorRgba2D(0.012f, 0.022f, 0.035f, 1f),
            MaximumResidentChunks = 384,
            MaximumRetainedChunkBytes = 96L * 1024L * 1024L,
            TextureAssets = TextureAssets
        };
        WriteProceduralAsset(0);
    }

    public AssetManager2D Assets { get; }
    public TextureAssetManager2D TextureAssets { get; }
    public TileSet2D TileSet { get; }
    public Tilemap2D Tilemap { get; }
    public TilemapRenderer2D TileRenderer { get; }
    public string LastAssetState { get; private set; } = "not requested";

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _proceduralTexture = await TextureAssets.LoadAsync(_proceduralKey, new TextureAssetLoadOptions2D(true, SpriteSampling2D.Nearest, false), cancellationToken);
            LastAssetState = "decoded; waiting for GPU residency";
            EngineLog2D.Information("Demo.Assets", $"Queued async texture asset '{_proceduralKey}' for GPU residency.");
        }
        catch (Exception exception)
        {
            LastAssetState = "load failed: " + exception.Message;
            EngineLog2D.Error("Demo.Assets", $"Failed to load '{_proceduralKey}'.", exception);
        }
    }

    public void OnFrameRendered()
    {
        if (!_proceduralTexture.IsValid) return;
        var info = TextureAssets.GetInfo(_proceduralTexture);
        LastAssetState = $"{info.State}, revision {info.Revision}";
        if (info.State != TextureAssetResidencyState2D.Resident || _assetApplied) return;
        var region = TextureAssets.GetRegion(_proceduralTexture);
        TileSet.Set(new TileDefinition2D
        {
            TileId = 1,
            Texture = region.PageTexture,
            UvRect = region.UvRect,
            Sampling = region.Sampling,
            Tint = ColorRgba2D.White,
            Collision = default
        });
        _assetApplied = true;
        EngineLog2D.Information("Demo.Assets", $"Texture '{_proceduralKey}' is GPU-resident on atlas page {region.PageIndex}; tile definition swapped atomically.");
    }

    public void TriggerHotReload()
    {
        _assetApplied = false;
        WriteProceduralAsset(Interlocked.Increment(ref _patternRevision));
        LastAssetState = "source invalidated; reloading";
        EngineLog2D.Information("Demo.Assets", $"Triggered in-memory hot reload revision {_patternRevision}.");
    }

    public bool TryPick(Vector2 localWorldPoint, out TilemapHit2D hit) => Tilemap.TryPick(localWorldPoint, alphaTest: true, out hit);

    public void ResetTileCamera()
    {
        _scene.Camera.VirtualResolution = new Vector2(1280f, 720f);
        _scene.Camera.ResetView(new Vector2(0f, 4096f), 1f, 0f);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        TileRenderer.Dispose();
        TextureAssets.Dispose();
        Assets.Dispose();
    }

    private void BuildMap()
    {
        var ground = Tilemap.AddLayer("Ground", 0, TileChunkMode2D.StaticRetained);
        var detail = Tilemap.AddLayer("Detail", 10, TileChunkMode2D.DynamicInstanced);
        var writes = new TileWrite2D[32 * 32];
        // 256x256 = 65,536 populated logical tiles, split into 64 independently retained chunks.
        for (var chunkY = 0; chunkY < 8; chunkY++)
        for (var chunkX = 0; chunkX < 8; chunkX++)
        {
            var count = 0;
            for (var y = 0; y < 32; y++)
            for (var x = 0; x < 32; x++)
            {
                var gx = chunkX * 32L + x;
                var gy = chunkY * 32L + y;
                var id = ((gx / 8 + gy / 8) & 1) == 0 ? 1 : 2;
                var flags = ((gx + gy) & 31) == 0 ? TileTransformFlags2D.FlipX : TileTransformFlags2D.None;
                writes[count++] = new TileWrite2D(gx, gy, new TileCell2D(id, flags));
            }
            Tilemap.SetTiles(ground, writes.AsSpan(0, count));
        }
        var detailWrites = new TileWrite2D[2048];
        var detailCount = 0;
        for (var y = 0; y < 256; y += 5)
        for (var x = 0; x < 256; x += 7)
        {
            if (detailCount == detailWrites.Length)
            {
                Tilemap.SetTiles(detail, detailWrites);
                detailCount = 0;
            }
            detailWrites[detailCount++] = new TileWrite2D(x, y, new TileCell2D((x + y) % 3 == 0 ? 3 : 4, (x & 1) == 0 ? TileTransformFlags2D.FlipDiagonal : TileTransformFlags2D.None));
        }
        if (detailCount > 0) Tilemap.SetTiles(detail, detailWrites.AsSpan(0, detailCount));
        // Sparse chunks at very large coordinates prove that world extent is not tied to float-sized global positions.
        Tilemap.SetTile(detail, 1_000_000_000L, 1_000_000_000L, new TileCell2D(3));
        Tilemap.SetTile(detail, -1_000_000_000L, -1_000_000_000L, new TileCell2D(4));
        Tilemap.PublishChanges();
    }

    private void WriteProceduralAsset(int revision)
    {
        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var i = (y * size + x) * 4;
            var checker = (((x >> 2) ^ (y >> 2) ^ revision) & 1) == 0;
            pixels[i] = checker ? (byte)40 : (byte)220;
            pixels[i + 1] = checker ? (byte)(120 + revision * 17 % 110) : (byte)55;
            pixels[i + 2] = checker ? (byte)240 : (byte)(90 + revision * 29 % 150);
            pixels[i + 3] = 255;
        }
        _memory.Set(_proceduralKey, TextureAssetImporter2D.EncodeRawRgba8(size, size, pixels, SpriteAlphaMode2D.Straight), "image/x-avalonia2d-rgba8");
    }
}
