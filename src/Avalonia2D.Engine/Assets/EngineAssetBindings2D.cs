using System.Runtime.CompilerServices;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources.Assets;
using Avalonia2D.Serialization;

namespace Avalonia2D.Engine;

/// <summary>
/// Stable scene-asset identities separated from runtime GPU/object handles. Scene files persist aliases;
/// applications bind those aliases to runtime resources before loading. This avoids ever serializing device-local handles.
/// </summary>
public sealed class EngineAssetBindings2D
{
    private readonly SceneAssetReferenceTable2D _references;
    private readonly Dictionary<string, Binding> _byAlias = new(StringComparer.Ordinal);
    private readonly Dictionary<SpriteTextureHandle2D, string> _textureAliases = new();
    private readonly Dictionary<object, string> _objectAliases = new(ReferenceEqualityComparer.Instance);

    internal EngineAssetBindings2D(SceneAssetReferenceTable2D references) => _references = references;

    public IReadOnlyDictionary<string, StableAssetReference2D> References => _references.Entries;

    public void BindTexture(string alias, StableAssetReference2D reference, SpriteTextureHandle2D texture)
    {
        if (!texture.IsValid) throw new ArgumentException("A stable texture binding requires a valid runtime texture handle.", nameof(texture));
        if (_textureAliases.TryGetValue(texture, out var existing) && !string.Equals(existing, alias, StringComparison.Ordinal))
            throw new InvalidOperationException($"Runtime texture {texture} is already bound as '{existing}'.");
        Bind(alias, reference, AssetBindingKind2D.Texture, texture, null);
        _textureAliases[texture] = alias;
    }

    public void BindFont(string alias, StableAssetReference2D reference, FontAsset2D font)
    {
        ArgumentNullException.ThrowIfNull(font);
        EnsureObjectAliasAvailable(alias, font);
        Bind(alias, reference, AssetBindingKind2D.Font, default, font);
        _objectAliases[font] = alias;
    }

    public void BindTileSet(string alias, StableAssetReference2D reference, TileSet2D tileSet)
    {
        ArgumentNullException.ThrowIfNull(tileSet);
        EnsureObjectAliasAvailable(alias, tileSet);
        Bind(alias, reference, AssetBindingKind2D.TileSet, default, tileSet);
        _objectAliases[tileSet] = alias;
    }

    public bool Remove(string alias)
    {
        if (!_byAlias.Remove(alias, out var binding)) return false;
        _references.Remove(alias);
        if (binding.Kind == AssetBindingKind2D.Texture && _textureAliases.TryGetValue(binding.Texture, out var textureAlias) && string.Equals(textureAlias, alias, StringComparison.Ordinal))
            _textureAliases.Remove(binding.Texture);
        if (binding.Value is not null && _objectAliases.TryGetValue(binding.Value, out var objectAlias) && string.Equals(objectAlias, alias, StringComparison.Ordinal))
            _objectAliases.Remove(binding.Value);
        return true;
    }

    public bool TryGetReference(string alias, out StableAssetReference2D reference) => _references.TryGet(alias, out reference);

    /// <summary>Returns true when the alias owns a live runtime resource binding.</summary>
    public bool IsRuntimeBound(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias)) return false;
        return _byAlias.ContainsKey(alias);
    }

    internal void ValidateSerializedReferences(IReadOnlyDictionary<string, StableAssetReference2D> serializedReferences)
    {
        ArgumentNullException.ThrowIfNull(serializedReferences);
        foreach (var pair in _byAlias)
        {
            if (!serializedReferences.TryGetValue(pair.Key, out var serializedReference)) continue;
            if (!Compatible(pair.Value.Reference, serializedReference))
                throw new InvalidDataException($"Runtime binding for '{pair.Key}' conflicts with the serialized stable asset reference.");
        }
    }

    internal void RestoreReferences()
    {
        foreach (var pair in _byAlias) _references.Set(pair.Key, pair.Value.Reference);
    }

    internal string RequireAlias(SpriteTextureHandle2D texture)
        => !texture.IsValid ? string.Empty : _textureAliases.TryGetValue(texture, out var alias)
            ? alias : throw new InvalidOperationException($"Texture {texture} has no stable EngineAssetBindings2D alias.");

    internal string RequireAlias(FontAsset2D font)
        => _objectAliases.TryGetValue(font, out var alias) ? alias : throw new InvalidOperationException($"Font '{font.FamilyName}' has no stable EngineAssetBindings2D alias.");

    internal string RequireAlias(TileSet2D tileSet)
        => _objectAliases.TryGetValue(tileSet, out var alias) ? alias : throw new InvalidOperationException("TileSet2D has no stable EngineAssetBindings2D alias.");

    internal SpriteTextureHandle2D RequireTexture(string alias, StableAssetReference2D serializedReference)
    {
        var binding = RequireBinding(alias, serializedReference, AssetBindingKind2D.Texture);
        return binding.Texture;
    }

    internal FontAsset2D RequireFont(string alias, StableAssetReference2D serializedReference)
        => (FontAsset2D)RequireBinding(alias, serializedReference, AssetBindingKind2D.Font).Value!;

    internal TileSet2D RequireTileSet(string alias, StableAssetReference2D serializedReference)
        => (TileSet2D)RequireBinding(alias, serializedReference, AssetBindingKind2D.TileSet).Value!;

    private void Bind(string alias, StableAssetReference2D reference, AssetBindingKind2D kind, SpriteTextureHandle2D texture, object? value)
    {
        if (string.IsNullOrWhiteSpace(alias)) throw new ArgumentException("Asset alias cannot be empty.", nameof(alias));
        if (_byAlias.TryGetValue(alias, out var previous))
        {
            if (previous.Kind == AssetBindingKind2D.Texture && _textureAliases.TryGetValue(previous.Texture, out var textureAlias) && string.Equals(textureAlias, alias, StringComparison.Ordinal))
                _textureAliases.Remove(previous.Texture);
            if (previous.Value is not null && _objectAliases.TryGetValue(previous.Value, out var objectAlias) && string.Equals(objectAlias, alias, StringComparison.Ordinal))
                _objectAliases.Remove(previous.Value);
        }
        _references.Set(alias, reference);
        _byAlias[alias] = new Binding(reference, kind, texture, value);
    }

    private Binding RequireBinding(string alias, StableAssetReference2D serializedReference, AssetBindingKind2D kind)
    {
        if (!_byAlias.TryGetValue(alias, out var binding) || binding.Kind != kind)
            throw new InvalidDataException($"Required {kind} asset alias '{alias}' is not bound to a runtime resource.");
        if (!Compatible(binding.Reference, serializedReference))
            throw new InvalidDataException($"Runtime binding for '{alias}' does not match the stable scene asset reference.");
        return binding;
    }

    private void EnsureObjectAliasAvailable(string alias, object value)
    {
        if (_objectAliases.TryGetValue(value, out var existing) && !string.Equals(existing, alias, StringComparison.Ordinal))
            throw new InvalidOperationException($"Runtime asset object is already bound as '{existing}'.");
    }

    private static bool Compatible(in StableAssetReference2D runtime, in StableAssetReference2D serialized)
        => string.Equals(runtime.AssetType, serialized.AssetType, StringComparison.Ordinal) && runtime.Key == serialized.Key &&
           (serialized.ContentId is null || runtime.ContentId == serialized.ContentId);

    private enum AssetBindingKind2D : byte { Texture = 1, Font = 2, TileSet = 3 }
    private readonly record struct Binding(StableAssetReference2D Reference, AssetBindingKind2D Kind, SpriteTextureHandle2D Texture, object? Value);

    private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceEqualityComparer Instance = new();
        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);
        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}
