using System.Buffers;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Text;

/// <summary>Dynamic RGBA atlas for SDF/MSDF glyphs. Grayscale SDF is replicated to RGB so one median-distance shader handles both formats.</summary>
public sealed class GlyphAtlas2D : IDisposable
{
    private readonly TextureAtlas2D _atlas;
    private readonly Dictionary<GlyphKey, AtlasRegionHandle2D> _regions = new();
    private bool _disposed;

    public GlyphAtlas2D(SpriteTextureRegistry2D textures, int pageSize = 2048, int maximumPages = 8)
    {
        _atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = pageSize,
            PageHeight = pageSize,
            MaximumPages = maximumPages,
            PaddingPixels = 1,
            ExtrusionPixels = 2,
            UvInsetPixels = 0.25f,
            Srgb = false,
            Sampling = SpriteSampling2D.Linear,
            Mutability = TextureAtlasMutability2D.Dynamic,
            MipPolicy = TextureAtlasMipPolicy2D.Disabled,
            Label = "glyph-msdf-atlas"
        });
    }

    public TextureAtlasStatistics2D Statistics => _atlas.GetStatistics();

    public bool TryResolve(FontAsset2D font, int glyphId, out AtlasRegionInfo2D region)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(font);
        var key = new GlyphKey(font.FontId, glyphId);
        if (_regions.TryGetValue(key, out var handle) && _atlas.IsAlive(handle))
        {
            region = _atlas.GetRegionInfo(handle);
            return true;
        }
        region = default;
        return false;
    }

    public AtlasRegionInfo2D GetOrAdd(FontAsset2D font, FontGlyph2D glyph)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var key = new GlyphKey(font.FontId, glyph.GlyphId);
        if (_regions.TryGetValue(key, out var existing) && _atlas.IsAlive(existing)) return _atlas.GetRegionInfo(existing);

        var pixelCount = checked(glyph.BitmapWidth * glyph.BitmapHeight);
        var byteCount = checked(pixelCount * 4);
        var rented = ArrayPool<byte>.Shared.Rent(byteCount);
        AtlasRegionHandle2D region;
        try
        {
            var rgba = rented.AsSpan(0, byteCount);
            var field = glyph.DistanceField.Span;
            if (glyph.DistanceFieldKind == GlyphDistanceFieldKind2D.Msdf)
            {
                for (var index = 0; index < pixelCount; index++)
                {
                    var source = index * 3; var target = index * 4;
                    rgba[target] = field[source]; rgba[target + 1] = field[source + 1]; rgba[target + 2] = field[source + 2]; rgba[target + 3] = 255;
                }
            }
            else
            {
                for (var index = 0; index < pixelCount; index++)
                {
                    var distance = field[index]; var target = index * 4;
                    rgba[target] = distance; rgba[target + 1] = distance; rgba[target + 2] = distance; rgba[target + 3] = 255;
                }
            }
            var labelCodePoint = glyph.CodePoint >= 0 ? $"U+{glyph.CodePoint:X4}" : $"gid-{glyph.GlyphId}";
            region = _atlas.AddRegion(glyph.BitmapWidth, glyph.BitmapHeight, rgba, SpriteAlphaMode2D.Premultiplied, label: $"{font.FamilyName}-{labelCodePoint}");
        }
        finally { ArrayPool<byte>.Shared.Return(rented); }
        _regions[key] = region;
        return _atlas.GetRegionInfo(region);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _atlas.Dispose();
        _regions.Clear();
    }

    private readonly record struct GlyphKey(uint FontId, int GlyphId);
}
