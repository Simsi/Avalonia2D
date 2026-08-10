using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Atlases;

public sealed class TextureAtlasBuilder2D
{
    private readonly Dictionary<string, TextureAtlasBuildEntry2D> _entries = new(StringComparer.Ordinal);

    public int Count => _entries.Count;

    public void Add(
        string key,
        int width,
        int height,
        ReadOnlySpan<byte> pixels,
        SpriteAlphaMode2D alphaMode = SpriteAlphaMode2D.Straight,
        int sourceRowPitch = 0,
        string? label = null)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("Atlas entry key is required.", nameof(key));
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width));
        if (!Enum.IsDefined(alphaMode)) throw new ArgumentOutOfRangeException(nameof(alphaMode));
        var tightPitch = checked(width * 4);
        if (sourceRowPitch == 0) sourceRowPitch = tightPitch;
        if (sourceRowPitch < tightPitch) throw new ArgumentOutOfRangeException(nameof(sourceRowPitch));
        var required = checked((height - 1) * sourceRowPitch + tightPitch);
        if (pixels.Length < required) throw new ArgumentException($"Atlas entry requires at least {required} bytes.", nameof(pixels));
        if (_entries.ContainsKey(key)) throw new InvalidOperationException($"Atlas entry key '{key}' already exists.");
        var tight = new byte[checked(tightPitch * height)];
        for (var row = 0; row < height; row++)
            pixels.Slice(row * sourceRowPitch, tightPitch).CopyTo(tight.AsSpan(row * tightPitch, tightPitch));
        _entries.Add(key, new TextureAtlasBuildEntry2D(key, width, height, tight, alphaMode, label ?? key));
    }

    public bool Remove(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return _entries.Remove(key);
    }

    public void Clear() => _entries.Clear();

    public TextureAtlasBuildResult2D Build(SpriteTextureRegistry2D textures, TextureAtlasOptions2D? options = null)
    {
        ArgumentNullException.ThrowIfNull(textures);
        options ??= new TextureAtlasOptions2D();
        options = options with { Mutability = TextureAtlasMutability2D.Static };
        options.Validate();
        var atlas = new TextureAtlas2D(textures, options);
        var handles = new Dictionary<string, AtlasRegionHandle2D>(_entries.Count, StringComparer.Ordinal);
        try
        {
            IEnumerable<TextureAtlasBuildEntry2D> ordered = _entries.Values;
            if (options.PackingPolicy == TextureAtlasPackingPolicy2D.BestAreaFitDescending)
            {
                ordered = ordered
                    .OrderByDescending(static entry => Math.Max(entry.Width, entry.Height))
                    .ThenByDescending(static entry => checked(entry.Width * entry.Height))
                    .ThenBy(static entry => entry.Key, StringComparer.Ordinal);
            }
            else
            {
                ordered = ordered.OrderBy(static entry => entry.Key, StringComparer.Ordinal);
            }
            foreach (var entry in ordered)
            {
                handles.Add(entry.Key, atlas.AddRegion(entry.Width, entry.Height, entry.Pixels.Span,
                    entry.AlphaMode, entry.Width * 4, entry.Label));
            }
            atlas.Seal();
            return new TextureAtlasBuildResult2D(atlas, handles);
        }
        catch
        {
            atlas.Dispose();
            throw;
        }
    }
}

public sealed class TextureAtlasBuildResult2D
{
    internal TextureAtlasBuildResult2D(TextureAtlas2D atlas, Dictionary<string, AtlasRegionHandle2D> regions)
    {
        Atlas = atlas;
        Regions = regions;
    }

    public TextureAtlas2D Atlas { get; }
    public IReadOnlyDictionary<string, AtlasRegionHandle2D> Regions { get; }

    public AtlasRegionHandle2D this[string key]
        => Regions.TryGetValue(key, out var handle)
            ? handle
            : throw new KeyNotFoundException($"Static atlas does not contain key '{key}'.");
}
