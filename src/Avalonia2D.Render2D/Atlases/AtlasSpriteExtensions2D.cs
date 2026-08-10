using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Atlases;

public static class AtlasSpriteExtensions2D
{
    public static SpriteDescriptor2D WithAtlasRegion(this SpriteDescriptor2D descriptor, in AtlasRegionInfo2D region)
        => descriptor with
        {
            Texture = region.PageTexture,
            TextureLayer = region.TextureLayer,
            UvRect = region.UvRect,
            Sampling = region.Sampling
        };

    public static SpriteDescriptor2D WithAtlasRegion(this SpriteDescriptor2D descriptor, TextureAtlas2D atlas, AtlasRegionHandle2D region)
    {
        ArgumentNullException.ThrowIfNull(atlas);
        return descriptor.WithAtlasRegion(atlas.GetRegionInfo(region));
    }

    public static void SetAtlasRegion(this SpriteStore2D sprites, SpriteHandle2D sprite, TextureAtlas2D atlas, AtlasRegionHandle2D region)
    {
        ArgumentNullException.ThrowIfNull(sprites);
        ArgumentNullException.ThrowIfNull(atlas);
        var descriptor = sprites.GetDescriptor(sprite);
        sprites.SetDescriptor(sprite, descriptor.WithAtlasRegion(atlas.GetRegionInfo(region)));
    }
}
