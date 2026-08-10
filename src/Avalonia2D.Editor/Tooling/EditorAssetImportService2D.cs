using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Editor.Tooling;

/// <summary>
/// Bridges the runtime asset provider/importer pipeline into stable editor aliases.
/// Import/decode remains asynchronous; this service never creates platform bitmap or CPU-render fallbacks.
/// The caller owns the returned asset handle and must release it through <see cref="AssetManager2D.Release{T}"/>.
/// </summary>
public sealed class EditorAssetImportService2D
{
    private readonly AssetManager2D _manager;
    private readonly EditorAssetBrowser2D _browser;

    public EditorAssetImportService2D(AssetManager2D manager, EditorAssetBrowser2D browser)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
        _browser = browser ?? throw new ArgumentNullException(nameof(browser));
    }

    public async ValueTask<AssetHandle2D<T>> ImportAsync<T>(
        string alias,
        ResourceKey2D key,
        string? stableAssetType = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        ValidateAlias(alias);
        var handle = await _manager.LoadAsync<T>(key, cancellationToken).ConfigureAwait(false);
        try
        {
            var info = _manager.GetInfo(handle);
            var assetType = string.IsNullOrWhiteSpace(stableAssetType)
                ? typeof(T).FullName ?? typeof(T).Name
                : stableAssetType;
            _browser.Set(alias, new StableAssetReference2D(assetType, key, info.ContentId));
            return handle;
        }
        catch
        {
            _manager.Release(handle);
            throw;
        }
    }

    public ValueTask<AssetHandle2D<T>> ReloadAsync<T>(
        string alias,
        ResourceKey2D key,
        string? stableAssetType = null,
        CancellationToken cancellationToken = default)
        where T : class
    {
        _manager.Invalidate(key);
        return ImportAsync<T>(alias, key, stableAssetType, cancellationToken);
    }

    public void Invalidate(ResourceKey2D key) => _manager.Invalidate(key);

    private static void ValidateAlias(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias)) throw new ArgumentException("Asset alias cannot be empty.", nameof(alias));
    }
}
