using Avalonia2D.Engine;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Serialization;

namespace Avalonia2D.Editor.Tooling;

public readonly record struct EditorAssetEntry2D(string Alias, StableAssetReference2D Reference, bool RuntimeBound = false);

/// <summary>
/// Desktop authoring view over stable scene asset aliases. Runtime GPU handles are intentionally excluded.
/// When attached to Engine2D, edits of aliases that back built-in runtime resources are routed through
/// EngineAssetBindings2D so persisted identity and reverse runtime lookup cannot diverge.
/// </summary>
public sealed class EditorAssetBrowser2D
{
    private readonly SceneAssetReferenceTable2D _assets;
    private readonly EngineAssetBindings2D? _runtimeBindings;

    public EditorAssetBrowser2D(SceneAssetReferenceTable2D assets, EngineAssetBindings2D? runtimeBindings = null)
    {
        _assets = assets ?? throw new ArgumentNullException(nameof(assets));
        _runtimeBindings = runtimeBindings;
    }

    public int Count => _assets.Entries.Count;

    public EditorAssetEntry2D[] Capture()
    {
        var result = new EditorAssetEntry2D[_assets.Entries.Count];
        var index = 0;
        foreach (var pair in _assets.Entries)
            result[index++] = new EditorAssetEntry2D(pair.Key, pair.Value, _runtimeBindings?.IsRuntimeBound(pair.Key) == true);
        return result;
    }

    public void Set(string alias, StableAssetReference2D reference)
    {
        if (_runtimeBindings?.IsRuntimeBound(alias) == true)
        {
            if (_runtimeBindings.TryGetReference(alias, out var current) && current == reference) return;
            throw new InvalidOperationException(
                $"Asset alias '{alias}' is runtime-bound. Rebind the corresponding runtime resource through EngineAssetBindings2D instead of changing only its persisted identity.");
        }
        _assets.Set(alias, reference);
    }

    public bool Remove(string alias)
    {
        if (_runtimeBindings?.IsRuntimeBound(alias) == true) return _runtimeBindings.Remove(alias);
        return _assets.Remove(alias);
    }

    public bool TryGet(string alias, out StableAssetReference2D reference) => _assets.TryGet(alias, out reference);
}
