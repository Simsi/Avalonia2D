using Avalonia2D.Render2D.Tilemaps;

namespace Avalonia2D.Render2D.Atlases;

public static class AtlasTileExtensions2D
{
    public static TileDefinition2D WithAtlasRegion(this TileDefinition2D tile, in AtlasRegionInfo2D region)
    {
        ArgumentNullException.ThrowIfNull(tile);
        return tile with { Texture = region.PageTexture, TextureLayer = region.TextureLayer, UvRect = region.UvRect, Sampling = region.Sampling };
    }
}
