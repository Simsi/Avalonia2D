using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Render2D.Assets;

public sealed class DecodedTextureAsset2D
{
    public DecodedTextureAsset2D(int width, int height, byte[] rgba8Pixels, SpriteAlphaMode2D alphaMode, AssetContentId2D contentId, string label)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        ArgumentNullException.ThrowIfNull(rgba8Pixels);
        if (rgba8Pixels.Length != checked(width * height * 4)) throw new ArgumentException("Decoded RGBA8 buffer size does not match dimensions.", nameof(rgba8Pixels));
        Width = width;
        Height = height;
        Pixels = rgba8Pixels;
        AlphaMode = alphaMode;
        ContentId = contentId;
        Label = label ?? string.Empty;
    }

    public int Width { get; }
    public int Height { get; }
    public byte[] Pixels { get; }
    public SpriteAlphaMode2D AlphaMode { get; }
    public AssetContentId2D ContentId { get; }
    public string Label { get; }
}

public readonly record struct TextureAssetHandle2D(uint ManagerId, int Index, uint Generation)
{
    public static TextureAssetHandle2D Invalid => default;
    public bool IsValid => ManagerId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"TextureAsset:{ManagerId}/{Index}@{Generation}" : "Invalid";
}

public enum TextureAssetResidencyState2D : byte
{
    Loading = 1,
    PendingGpuUpload = 2,
    Resident = 3,
    Faulted = 4
}

public readonly record struct TextureAssetLoadOptions2D(
    bool Srgb = true,
    SpriteSampling2D Sampling = SpriteSampling2D.Linear,
    bool Mipmapped = false)
{
    public void Validate()
    {
        if (!Enum.IsDefined(Sampling)) throw new ArgumentOutOfRangeException(nameof(Sampling));
    }
}

public readonly record struct TextureAssetInfo2D(
    TextureAssetHandle2D Handle,
    ResourceKey2D Key,
    AssetContentId2D ContentId,
    TextureAssetResidencyState2D State,
    int Width,
    int Height,
    int ReferenceCount,
    AtlasRegionInfo2D Region,
    TextureAssetLoadOptions2D Options,
    long Revision,
    string? Error);

public readonly record struct TextureAssetManagerStatistics2D(
    int AssetCount,
    int ResidentCount,
    int PendingUploadCount,
    int UniqueGpuContentCount,
    long EstimatedGpuBytes,
    long GpuBudgetBytes,
    long UploadedBytes,
    long UploadCount,
    long GpuDeduplicationHits,
    long Evictions,
    long HotReloads,
    long BudgetAdmissionFailures,
    long GpuRestores);


public sealed class TextureResidencyBudgetException2D : InvalidOperationException
{
    public TextureResidencyBudgetException2D(string message) : base(message) { }
}
