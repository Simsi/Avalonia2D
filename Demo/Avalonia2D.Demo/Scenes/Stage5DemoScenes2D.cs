namespace Avalonia2D.Demo.Scenes;

public sealed class StaticAtlasBatchingDemo2D
{
    public string Name => "20k sprites, one static atlas page";
    public string Description => "256 distinct RGBA assets are deterministically packed into one sRGB atlas page with generated mip levels. 20,000 sprites retain strict order while sharing one texture and one instanced draw.";
    public Stage5DemoMode2D Mode => Stage5DemoMode2D.StaticAtlasBatching;
}

public sealed class DynamicAtlasUploadsDemo2D
{
    public string Name => "Dynamic atlas subregion uploads";
    public string Description => "A mutable atlas updates several regions every fixed step. Only allocation rectangles are uploaded; sprite geometry and UVs remain retained and the page stays batch-compatible.";
    public Stage5DemoMode2D Mode => Stage5DemoMode2D.DynamicAtlasUploads;
}

public sealed class MultiPageAndBleedDemo2D
{
    public string Name => "Multi-page atlas + edge extrusion";
    public string Description => "Large nearest-filtered assets force several atlas pages. Transparent padding, copied edge texels and UV inset prevent neighboring colors from bleeding while draw calls track page transitions rather than source-image count.";
    public Stage5DemoMode2D Mode => Stage5DemoMode2D.MultiPageAndBleed;
}
