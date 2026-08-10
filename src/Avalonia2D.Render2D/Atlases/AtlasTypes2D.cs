using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Render2D.Atlases;

public enum TextureAtlasMutability2D : byte
{
    Static = 1,
    Dynamic = 2
}

public enum TextureAtlasMipPolicy2D : byte
{
    Disabled = 1,
    Generate = 2
}

public enum TextureAtlasPackingPolicy2D : byte
{
    BestAreaFit = 1,
    BestAreaFitDescending = 2
}

public readonly record struct AtlasRegionHandle2D(uint AtlasId, int Index, uint Generation)
{
    public static AtlasRegionHandle2D Invalid => default;
    public bool IsValid => AtlasId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"AtlasRegion:{AtlasId}/{Index}@{Generation}" : "Invalid";
}

public readonly record struct AtlasRect2D(int X, int Y, int Width, int Height)
{
    public int Right => checked(X + Width);
    public int Bottom => checked(Y + Height);
    public int Area => checked(Width * Height);
    public bool IsEmpty => Width <= 0 || Height <= 0;

    public bool Contains(in AtlasRect2D other)
        => other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;

    public bool Intersects(in AtlasRect2D other)
        => X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

public sealed record TextureAtlasOptions2D
{
    public int PageWidth { get; init; } = 2048;
    public int PageHeight { get; init; } = 2048;
    public int MaximumPages { get; init; } = 16;
    /// <summary>Maximum layers per GPU array pool. Zero selects a hardware/budget-derived value.</summary>
    public int ArrayLayersPerPool { get; init; }
    /// <summary>Hard physical allocation ceiling for one texture-array pool. Prevents one logical page from reserving the entire hardware layer limit.</summary>
    public long MaximumArrayPoolBytes { get; init; } = 64L * 1024L * 1024L;
    /// <summary>GPU residency for atlas page arrays. GpuMutable avoids a duplicate full CPU texture mirror when the owning asset system can restore content.</summary>
    public RhiResourceResidency2D PageResidency { get; init; } = RhiResourceResidency2D.Retained;
    public int PaddingPixels { get; init; } = 1;
    public int ExtrusionPixels { get; init; } = 1;
    public float UvInsetPixels { get; init; } = 0.5f;
    public bool Srgb { get; init; } = true;
    public SpriteSampling2D Sampling { get; init; } = SpriteSampling2D.Linear;
    public TextureAtlasMutability2D Mutability { get; init; } = TextureAtlasMutability2D.Static;
    public TextureAtlasMipPolicy2D MipPolicy { get; init; } = TextureAtlasMipPolicy2D.Disabled;
    public int MipLevels { get; init; } = 1;
    public TextureAtlasPackingPolicy2D PackingPolicy { get; init; } = TextureAtlasPackingPolicy2D.BestAreaFit;
    public string Label { get; init; } = "texture-atlas";

    internal void Validate()
    {
        if (PageWidth < 16 || PageWidth > 16_384) throw new ArgumentOutOfRangeException(nameof(PageWidth));
        if (PageHeight < 16 || PageHeight > 16_384) throw new ArgumentOutOfRangeException(nameof(PageHeight));
        if (MaximumPages < 1 || MaximumPages > 4096) throw new ArgumentOutOfRangeException(nameof(MaximumPages));
        if (ArrayLayersPerPool < 0 || ArrayLayersPerPool > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(ArrayLayersPerPool));
        if (MaximumArrayPoolBytes < 1L * 1024L * 1024L) throw new ArgumentOutOfRangeException(nameof(MaximumArrayPoolBytes), "Atlas array-pool budget must be at least 1 MiB.");
        if (PageResidency is not (RhiResourceResidency2D.Retained or RhiResourceResidency2D.GpuMutable))
            throw new ArgumentOutOfRangeException(nameof(PageResidency), "Atlas pages must be Retained or GpuMutable; streaming restoration is owned at the atlas/asset layer.");
        if (PaddingPixels < 0 || PaddingPixels > 256) throw new ArgumentOutOfRangeException(nameof(PaddingPixels));
        if (ExtrusionPixels < 0 || ExtrusionPixels > 256) throw new ArgumentOutOfRangeException(nameof(ExtrusionPixels));
        if (!float.IsFinite(UvInsetPixels) || UvInsetPixels < 0f || UvInsetPixels > 0.5f)
            throw new ArgumentOutOfRangeException(nameof(UvInsetPixels), "UV inset must be finite and in [0, 0.5].");
        if (!Enum.IsDefined(Sampling)) throw new ArgumentOutOfRangeException(nameof(Sampling));
        if (!Enum.IsDefined(Mutability)) throw new ArgumentOutOfRangeException(nameof(Mutability));
        if (!Enum.IsDefined(MipPolicy)) throw new ArgumentOutOfRangeException(nameof(MipPolicy));
        if (!Enum.IsDefined(PackingPolicy)) throw new ArgumentOutOfRangeException(nameof(PackingPolicy));
        if (string.IsNullOrWhiteSpace(Label)) throw new ArgumentException("Atlas label is required.", nameof(Label));

        var maximumMipLevels = 1 + (int)MathF.Floor(MathF.Log2(Math.Max(PageWidth, PageHeight)));
        if (MipPolicy == TextureAtlasMipPolicy2D.Disabled)
        {
            if (MipLevels != 1) throw new ArgumentException("Disabled mip policy requires MipLevels=1.", nameof(MipLevels));
        }
        else
        {
            if (MipLevels < 2 || MipLevels > maximumMipLevels)
                throw new ArgumentOutOfRangeException(nameof(MipLevels), $"MipLevels must be in [2, {maximumMipLevels}] for this page size.");
            var requiredExtrusion = 1 << Math.Min(20, MipLevels - 1);
            if (ExtrusionPixels < requiredExtrusion)
                throw new ArgumentException($"MipLevels={MipLevels} requires at least {requiredExtrusion} extrusion pixels to keep downsample footprints inside each region.");
            if (PaddingPixels < 1)
                throw new ArgumentException("Mipmapped atlas pages require at least one transparent padding pixel between allocations.");
        }

        long oneLayerBytes = 0;
        var levels = MipPolicy == TextureAtlasMipPolicy2D.Generate ? MipLevels : 1;
        for (var mip = 0; mip < levels; mip++)
            oneLayerBytes = checked(oneLayerBytes + (long)Math.Max(1, PageWidth >> mip) * Math.Max(1, PageHeight >> mip) * 4L);
        if (MaximumArrayPoolBytes < oneLayerBytes)
            throw new ArgumentOutOfRangeException(nameof(MaximumArrayPoolBytes),
                $"Atlas array-pool budget {MaximumArrayPoolBytes:N0} bytes cannot hold one {PageWidth}x{PageHeight} page ({oneLayerBytes:N0} bytes including configured mips).");

        var border = checked(PaddingPixels + ExtrusionPixels);
        if (checked(border * 2 + 1) > PageWidth || checked(border * 2 + 1) > PageHeight)
            throw new ArgumentException("Atlas border consumes the entire page.");
    }
}

public readonly record struct AtlasRegionInfo2D(
    AtlasRegionHandle2D Handle,
    int PageIndex,
    int ArrayPoolIndex,
    SpriteTextureHandle2D PageTexture,
    int TextureLayer,
    AtlasRect2D AllocationRect,
    AtlasRect2D ContentRect,
    SpriteUvRect2D UvRect,
    SpriteSampling2D Sampling,
    int Width,
    int Height,
    string Label,
    long Version);

public readonly record struct TextureAtlasPageInfo2D(
    int PageIndex,
    int ArrayPoolIndex,
    SpriteTextureHandle2D Texture,
    int TextureLayer,
    int ActiveRegionCount,
    int UsedAllocationPixels,
    int FreePixels,
    int LargestFreeRectPixels,
    float Fragmentation);

public readonly record struct TextureAtlasStatistics2D(
    int PageCount,
    int ArrayPoolCount,
    int RegionCount,
    int PageWidth,
    int PageHeight,
    long ContentPixels,
    long AllocatedPixels,
    long CapacityPixels,
    int ResidentArrayLayers,
    long ResidentGpuBytes,
    long UploadedBytes,
    long UploadOperations,
    long ChangeVersion,
    bool IsSealed)
{
    public float AllocationUtilization => CapacityPixels == 0 ? 0f : (float)AllocatedPixels / CapacityPixels;
    public float ContentUtilization => CapacityPixels == 0 ? 0f : (float)ContentPixels / CapacityPixels;
}

public readonly record struct TextureAtlasBuildEntry2D(
    string Key,
    int Width,
    int Height,
    ReadOnlyMemory<byte> Pixels,
    SpriteAlphaMode2D AlphaMode,
    string Label);

public sealed class TextureAtlasCapacityException2D : InvalidOperationException
{
    public TextureAtlasCapacityException2D(string message) : base(message) { }
}
