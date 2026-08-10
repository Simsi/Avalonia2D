namespace Avalonia2D.Resources.Assets;

/// <summary>Serializable asset identity. Runtime manager/atlas handles are deliberately excluded.</summary>
public readonly record struct StableAssetReference2D
{
    public StableAssetReference2D(string assetType, ResourceKey2D key, AssetContentId2D? contentId = null)
    {
        if (string.IsNullOrWhiteSpace(assetType)) throw new ArgumentException("Asset type cannot be empty.", nameof(assetType));
        AssetType = assetType;
        Key = key;
        ContentId = contentId;
    }

    public string AssetType { get; }
    public ResourceKey2D Key { get; }
    public AssetContentId2D? ContentId { get; }
    public bool IsValid => !string.IsNullOrWhiteSpace(AssetType) && !string.IsNullOrWhiteSpace(Key.Value);
    public void Validate()
    {
        if (!IsValid) throw new ArgumentException("Stable asset reference requires a non-empty asset type and resource key.");
    }
    public override string ToString() => ContentId is { } id ? $"{AssetType}:{Key}@{id}" : $"{AssetType}:{Key}";
}
