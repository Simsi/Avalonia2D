using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Render2D.Assets;

public static class TextureAssetSpriteExtensions2D
{
    public static SpriteDescriptor2D WithTextureAsset(this SpriteDescriptor2D descriptor, TextureAssetManager2D assets, TextureAssetHandle2D handle)
    {
        ArgumentNullException.ThrowIfNull(assets);
        var region = assets.GetRegion(handle);
        return descriptor with { Texture = region.PageTexture, UvRect = region.UvRect, Sampling = region.Sampling };
    }

    public static void SetTextureAsset(this SpriteStore2D sprites, SpriteHandle2D sprite, TextureAssetManager2D assets, TextureAssetHandle2D handle)
    {
        ArgumentNullException.ThrowIfNull(sprites);
        sprites.SetDescriptor(sprite, sprites.GetDescriptor(sprite).WithTextureAsset(assets, handle));
    }
}
