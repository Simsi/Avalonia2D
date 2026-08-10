using System.Numerics;
using Avalonia2D.Graphics;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Scene.Math;

namespace Avalonia2D.Render2D.Tilemaps;

[Flags]
public enum TileTransformFlags2D : byte
{
    None = 0,
    FlipX = 1 << 0,
    FlipY = 1 << 1,
    FlipDiagonal = 1 << 2
}

public enum TileChunkMode2D : byte
{
    StaticRetained = 1,
    DynamicInstanced = 2
}

public readonly record struct TileCoordinate2D(long X, long Y);
public readonly record struct TileChunkCoordinate2D(long X, long Y);

public readonly record struct TileCell2D(int TileId, TileTransformFlags2D Transform = TileTransformFlags2D.None)
{
    public static TileCell2D Empty => default;
    public bool IsEmpty => TileId == 0;
}

public readonly record struct TileWrite2D(long X, long Y, TileCell2D Cell);

public readonly record struct TileCollisionMetadata2D(bool Solid, uint Category = 1, uint Mask = uint.MaxValue, string Tag = "");

public readonly record struct TileAnimation2D(
    int FrameCount,
    float FramesPerSecond,
    Vector2 UvOffsetPerFrame,
    int TextureLayerStep = 0,
    int StartFrame = 0)
{
    internal void Validate(SpriteUvRect2D baseUv, int baseTextureLayer)
    {
        if (FrameCount < 2 || FrameCount > byte.MaxValue) throw new ArgumentOutOfRangeException(nameof(FrameCount));
        if (!float.IsFinite(FramesPerSecond) || FramesPerSecond <= 0f || FramesPerSecond > 1000f) throw new ArgumentOutOfRangeException(nameof(FramesPerSecond));
        if (!float.IsFinite(UvOffsetPerFrame.X) || !float.IsFinite(UvOffsetPerFrame.Y)) throw new ArgumentOutOfRangeException(nameof(UvOffsetPerFrame));
        if (TextureLayerStep < short.MinValue || TextureLayerStep > short.MaxValue) throw new ArgumentOutOfRangeException(nameof(TextureLayerStep));
        if ((uint)StartFrame >= (uint)FrameCount) throw new ArgumentOutOfRangeException(nameof(StartFrame));
        var last = FrameCount - 1;
        var u0 = baseUv.U0 + UvOffsetPerFrame.X * last; var v0 = baseUv.V0 + UvOffsetPerFrame.Y * last;
        var u1 = baseUv.U1 + UvOffsetPerFrame.X * last; var v1 = baseUv.V1 + UvOffsetPerFrame.Y * last;
        if (u0 < 0f || v0 < 0f || u1 > 1f || v1 > 1f)
            throw new ArgumentOutOfRangeException(nameof(UvOffsetPerFrame), "Animated UV frames must remain inside the texture-array layer.");
        var finalLayer = (long)baseTextureLayer + (long)TextureLayerStep * last;
        if (finalLayer < 0 || finalLayer > ushort.MaxValue)
            throw new ArgumentOutOfRangeException(nameof(TextureLayerStep), "Animated texture layers exceed the portable texture-array layer range.");
    }
}

public sealed record TileDefinition2D
{
    public required int TileId { get; init; }
    public required SpriteTextureHandle2D Texture { get; init; }
    public int TextureLayer { get; init; }
    public SpriteUvRect2D UvRect { get; init; } = SpriteUvRect2D.Full;
    public SpriteSampling2D Sampling { get; init; } = SpriteSampling2D.Nearest;
    public ColorRgba2D Tint { get; init; } = ColorRgba2D.White;
    public TileCollisionMetadata2D Collision { get; init; }
    public TileAlphaMask2D? AlphaMask { get; init; }
    /// <summary>Optional regular GPU animation; frame selection happens in the vertex shader and never rebuilds tile chunks per frame.</summary>
    public TileAnimation2D? Animation { get; init; }

    internal void Validate()
    {
        if (TileId <= 0) throw new ArgumentOutOfRangeException(nameof(TileId));
        if (!Texture.IsValid) throw new ArgumentException("Tile definition requires a valid GPU texture handle.", nameof(Texture));
        if ((uint)TextureLayer > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(TextureLayer));
        UvRect.Validate();
        if (!Enum.IsDefined(Sampling)) throw new ArgumentOutOfRangeException(nameof(Sampling));
        Animation?.Validate(UvRect, TextureLayer);
    }
}

public sealed class TileAlphaMask2D
{
    private readonly ulong[] _bits;
    public TileAlphaMask2D(int width, int height, ReadOnlySpan<byte> alpha, byte threshold = 1)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (alpha.Length != checked(width * height)) throw new ArgumentException("Alpha mask byte count must equal width*height.", nameof(alpha));
        Width = width;
        Height = height;
        _bits = new ulong[(alpha.Length + 63) >> 6];
        for (var i = 0; i < alpha.Length; i++) if (alpha[i] >= threshold) _bits[i >> 6] |= 1UL << (i & 63);
    }
    public int Width { get; }
    public int Height { get; }
    public bool Hit(float u, float v)
    {
        if (!float.IsFinite(u) || !float.IsFinite(v) || u < 0f || u > 1f || v < 0f || v > 1f) return false;
        var x = Math.Min(Width - 1, (int)(u * Width));
        var y = Math.Min(Height - 1, (int)(v * Height));
        var i = checked(y * Width + x);
        return (_bits[i >> 6] & (1UL << (i & 63))) != 0;
    }
}


public readonly record struct TilemapLayerInfo2D(int Id, string Name, int Order, TileChunkMode2D Mode, bool Visible, long Version);

public sealed record TilemapChunkData2D
{
    public required int LayerId { get; init; }
    public required TileChunkCoordinate2D Coordinate { get; init; }
    public required TileCell2D[] Cells { get; init; }
    public required long Version { get; init; }
}

public readonly record struct TilemapHit2D(
    int LayerId,
    TileCoordinate2D Tile,
    TileCell2D Cell,
    TileDefinition2D Definition,
    Vector2 LocalUv,
    RectF2D WorldBounds);

public readonly record struct TilemapRendererStatistics2D(
    int VisibleChunks,
    int RebuiltChunks,
    int VisibleTiles,
    int DrawCalls,
    long UploadedBytes,
    long RetainedGpuBytes,
    long TilemapVersion,
    long TileSetVersion);
