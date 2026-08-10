using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Avalonia2D.Resources.Assets;

public readonly record struct AssetHandle2D<T>(uint ManagerId, int Index, uint Generation)
{
    public static AssetHandle2D<T> Invalid => default;
    public bool IsValid => ManagerId != 0 && Index >= 0 && Generation != 0;
    public override string ToString() => IsValid ? $"Asset<{typeof(T).Name}>:{ManagerId}/{Index}@{Generation}" : "Invalid";
}

public readonly record struct AssetContentId2D(ulong High, ulong Low)
{
    public static AssetContentId2D Compute(ReadOnlySpan<byte> bytes)
    {
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(bytes, hash);
        return new AssetContentId2D(BinaryPrimitives.ReadUInt64LittleEndian(hash), BinaryPrimitives.ReadUInt64LittleEndian(hash[8..]));
    }

    public override string ToString() => $"{High:x16}{Low:x16}";
}

public readonly record struct AssetSource2D(
    ResourceKey2D Key,
    ReadOnlyMemory<byte> Bytes,
    string ContentType,
    string VersionToken,
    string ProviderName)
{
    public AssetContentId2D ContentId => AssetContentId2D.Compute(Bytes.Span);
}

public readonly record struct AssetImportContext2D(ResourceKey2D Key, AssetContentId2D ContentId, string ContentType);

public readonly record struct AssetImportResult2D(object Value, long EstimatedBytes, IReadOnlyList<ResourceKey2D>? Dependencies = null)
{
    public static AssetImportResult2D From<T>(T value, long estimatedBytes) where T : class
        => new(value ?? throw new ArgumentNullException(nameof(value)), estimatedBytes >= 0 ? estimatedBytes : throw new ArgumentOutOfRangeException(nameof(estimatedBytes)));

    public static AssetImportResult2D From<T>(T value, long estimatedBytes, IReadOnlyList<ResourceKey2D> dependencies) where T : class
        => new(
            value ?? throw new ArgumentNullException(nameof(value)),
            estimatedBytes >= 0 ? estimatedBytes : throw new ArgumentOutOfRangeException(nameof(estimatedBytes)),
            dependencies ?? throw new ArgumentNullException(nameof(dependencies)));
}

public readonly record struct AssetInfo2D(
    ResourceKey2D Key,
    Type AssetType,
    AssetContentId2D ContentId,
    int ReferenceCount,
    bool Pinned,
    long EstimatedBytes,
    long LastAccessStamp,
    string VersionToken);

public readonly record struct AssetManagerStatistics2D(
    int ResidentAssetCount,
    int KeyAliasCount,
    int InFlightLoadCount,
    long ResidentBytes,
    long CpuBudgetBytes,
    long CacheHits,
    long CacheMisses,
    long ContentDeduplicationHits,
    long Evictions,
    long Invalidations);

public sealed class AssetNotFoundException2D : FileNotFoundException
{
    public AssetNotFoundException2D(ResourceKey2D key) : base($"No registered asset provider could resolve '{key}'.") { }
}

public sealed class AssetImporterNotFoundException2D : InvalidOperationException
{
    public AssetImporterNotFoundException2D(Type type) : base($"No asset importer is registered for '{type.FullName}'.") { }
}
