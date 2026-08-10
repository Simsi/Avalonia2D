using System.Collections.Immutable;
using System.Numerics;
using System.Text;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Assets;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;
using Avalonia2D.Render2D.Text;
using Avalonia2D.Render2D.Tilemaps;
using Avalonia2D.Resources;
using Avalonia2D.Resources.Assets;

namespace Avalonia2D.Tests;

public sealed class Stage103104TextureTextTests
{
    [Fact]
    public void SpriteTextureRegistryUsesOneTexture2DArrayContractForStandaloneAndArrayAssets()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);

        var standalone = textures.CreateRgba8(2, 2, Solid(2, 2, 32, 64, 96, 255), SpriteAlphaMode2D.Premultiplied);
        var standaloneInfo = textures.GetInfo(standalone);
        var standaloneDescriptor = resources.GetDescriptor<RhiTextureDescriptor2D>(standaloneInfo.Texture);
        Assert.Equal(RhiTextureDimension2D.Texture2DArray, standaloneDescriptor.Dimension);
        Assert.Equal(1, standaloneInfo.ArrayLayers);

        var array = textures.CreateEmptyRgba8Array(4, 4, 6, mipLevels: 1, label: "array-test");
        var arrayInfo = textures.GetInfo(array);
        var arrayDescriptor = resources.GetDescriptor<RhiTextureDescriptor2D>(arrayInfo.Texture);
        Assert.Equal(RhiTextureDimension2D.Texture2DArray, arrayDescriptor.Dimension);
        Assert.Equal(6, arrayInfo.ArrayLayers);
    }

    [Fact]
    public void AtlasAutomaticallySplitsPoolsAtPublishedHardwareArrayLayerLimit()
    {
        using var resources = new RhiResourceRegistry2D();
        resources.UpdateDeviceCapabilities(new RhiDeviceCapabilities2D(
            BackendKind2D.WebGl2Browser, "test", "WebGL 2", RhiFeature2D.TextureArrays,
            new RhiDeviceLimits2D(4096, 3, 16, 8, 16, 12, 256, 4)));
        using var textures = new SpriteTextureRegistry2D(resources);
        Assert.Equal(3, textures.MaximumTextureArrayLayers);
        Assert.Throws<ArgumentOutOfRangeException>(() => textures.CreateEmptyRgba8Array(4, 4, 4));

        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 64, PageHeight = 64, MaximumPages = 6, ArrayLayersPerPool = 0,
            PaddingPixels = 1, ExtrusionPixels = 1, Mutability = TextureAtlasMutability2D.Dynamic, Srgb = false
        });
        for (var index = 0; index < 4; index++)
            atlas.AddRegion(60, 60, Solid(60, 60, (byte)(20 + index), 40, 80, 255), SpriteAlphaMode2D.Premultiplied);

        var stats = atlas.GetStatistics();
        Assert.Equal(4, stats.PageCount);
        Assert.Equal(2, stats.ArrayPoolCount);
        var pages = atlas.CapturePages().OrderBy(static page => page.PageIndex).ToArray();
        Assert.Equal(pages[0].Texture, pages[1].Texture);
        Assert.Equal(pages[1].Texture, pages[2].Texture);
        Assert.NotEqual(pages[2].Texture, pages[3].Texture);
    }

    [Fact]
    public void AtlasLogicalPagesShareStableTextureArrayPoolAndExposeLayerBindings()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 64,
            PageHeight = 64,
            MaximumPages = 8,
            ArrayLayersPerPool = 8,
            PaddingPixels = 1,
            ExtrusionPixels = 1,
            Mutability = TextureAtlasMutability2D.Dynamic,
            Srgb = false
        });

        // 60 + 2*(padding+extrusion) == 64, so every region consumes one logical page.
        var first = atlas.GetRegionInfo(atlas.AddRegion(60, 60, Solid(60, 60, 255, 0, 0, 255), SpriteAlphaMode2D.Premultiplied));
        var second = atlas.GetRegionInfo(atlas.AddRegion(60, 60, Solid(60, 60, 0, 255, 0, 255), SpriteAlphaMode2D.Premultiplied));

        Assert.NotEqual(first.PageIndex, second.PageIndex);
        Assert.Equal(first.ArrayPoolIndex, second.ArrayPoolIndex);
        Assert.Equal(first.PageTexture, second.PageTexture);
        Assert.NotEqual(first.TextureLayer, second.TextureLayer);
        Assert.Equal(1, atlas.GetStatistics().ArrayPoolCount);
        Assert.Equal(2, atlas.GetStatistics().PageCount);

        var sprite = SpriteDescriptor2D.Default.WithAtlasRegion(first);
        Assert.Equal(first.PageTexture, sprite.Texture);
        Assert.Equal(first.TextureLayer, sprite.TextureLayer);
        Assert.Equal(first.UvRect, sprite.UvRect);

        var tile = (new TileDefinition2D { TileId = 1, Texture = first.PageTexture }).WithAtlasRegion(second);
        Assert.Equal(second.PageTexture, tile.Texture);
        Assert.Equal(second.TextureLayer, tile.TextureLayer);
        Assert.Equal(second.UvRect, tile.UvRect);
    }

    [Fact]
    public void CompiledTextureA2dtex3RoundTripsEveryLayerAndMip()
    {
        var asset = new CompiledTextureAsset2D(
            4, 4, 2, 2, srgb: false, extrusionPixels: 2,
            [
                new CompiledTextureSubresource2D(0, 0, 4, 4, Solid(4, 4, 10, 20, 30, 255)),
                new CompiledTextureSubresource2D(0, 1, 2, 2, Solid(2, 2, 40, 50, 60, 255)),
                new CompiledTextureSubresource2D(1, 0, 4, 4, Solid(4, 4, 70, 80, 90, 255)),
                new CompiledTextureSubresource2D(1, 1, 2, 2, Solid(2, 2, 100, 110, 120, 255))
            ],
            label: "compiled-roundtrip");

        var encoded = CompiledTextureAssetImporter2D.Encode(asset);
        var decoded = CompiledTextureAssetImporter2D.Decode(encoded, label: "decoded");
        Assert.Equal(2, decoded.ArrayLayers);
        Assert.Equal(2, decoded.MipLevels);
        Assert.Equal(4, decoded.Subresources.Count);
        Assert.Equal(asset.EstimatedBytes, decoded.EstimatedBytes);

        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var handle = decoded.Upload(textures);
        var info = textures.GetInfo(handle);
        Assert.Equal(2, info.ArrayLayers);
        Assert.Equal(2, info.MipLevels);
        Assert.Equal(RhiTextureDimension2D.Texture2DArray, resources.GetDescriptor<RhiTextureDescriptor2D>(info.Texture).Dimension);
    }

    [Fact]
    public void CompiledAtlasA2datl3RoundTripsTexturePoolsAndLayerBindings()
    {
        var pool = new CompiledTextureAsset2D(
            4, 4, 2, 1, srgb: false, extrusionPixels: 1,
            [
                new CompiledTextureSubresource2D(0, 0, 4, 4, Solid(4, 4, 15, 25, 35, 255)),
                new CompiledTextureSubresource2D(1, 0, 4, 4, Solid(4, 4, 45, 55, 65, 255))
            ],
            label: "atlas-pool");
        var asset = new CompiledTextureAtlasAsset2D(
            [pool],
            [new CompiledAtlasRegion2D("hero", 0, 1, new SpriteUvRect2D(0f, 0f, .5f, .5f), 0, 0, 2, 2)],
            paddingPixels: 1, extrusionPixels: 1, label: "atlas-roundtrip");

        var encoded = CompiledTextureAtlasAssetImporter2D.Encode(asset);
        Assert.True(encoded.AsSpan(0, 8).SequenceEqual("A2DATL3\0"u8));
        var decoded = CompiledTextureAtlasAssetImporter2D.Decode(encoded);
        Assert.Single(decoded.TexturePools);
        Assert.Equal(2, decoded.TexturePools[0].ArrayLayers);
        var region = decoded.GetRegion("hero");
        Assert.Equal(1, region.TextureLayer);
        Assert.Equal(new SpriteUvRect2D(0f, 0f, .5f, .5f), region.UvRect);

        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var gpu = new CompiledTextureAtlasGpu2D(textures, decoded);
        var binding = gpu.GetRegion("hero");
        Assert.Equal(1, binding.TextureLayer);
        Assert.Equal(2, textures.GetInfo(binding.Texture).ArrayLayers);
    }

    [Fact]
    public void CompiledAtlasRejectsRegionOutsideReferencedPoolBounds()
    {
        var pool = new CompiledTextureAsset2D(
            4, 4, 1, 1, srgb: false, extrusionPixels: 0,
            [new CompiledTextureSubresource2D(0, 0, 4, 4, Solid(4, 4, 1, 2, 3, 255))]);

        Assert.Throws<ArgumentException>(() => new CompiledTextureAtlasAsset2D(
            [pool],
            [new CompiledAtlasRegion2D("outside", 0, 0, new SpriteUvRect2D(0f, 0f, 1f, 1f), 3, 0, 2, 2)]));
    }

    [Fact]
    public void TextScenePublishesIndependentContentStyleTransformAndOrderingRevisions()
    {
        var font = CreateFont();
        var scene = new TextScene2D();
        var handle = scene.Create(Block(font));
        scene.PublishChanges();
        var baseline = SinglePublished(scene);

        scene.Update(handle, baseline.Descriptor with { Position = new Vector2(8, 12) });
        scene.PublishChanges();
        var moved = SinglePublished(scene);
        Assert.Equal(baseline.ContentRevision, moved.ContentRevision);
        Assert.Equal(baseline.StyleRevision, moved.StyleRevision);
        Assert.NotEqual(baseline.TransformRevision, moved.TransformRevision);
        Assert.Equal(baseline.OrderingRevision, moved.OrderingRevision);

        scene.Update(handle, moved.Descriptor with
        {
            Effect = moved.Descriptor.Effect with { OutlineWidthPixels = 2f },
            Spans = [moved.Descriptor.Spans[0] with { Color = new ColorRgba2D(.5f, 1f, .5f, 1f) }]
        });
        scene.PublishChanges();
        var styled = SinglePublished(scene);
        Assert.Equal(moved.ContentRevision, styled.ContentRevision);
        Assert.NotEqual(moved.StyleRevision, styled.StyleRevision);
        Assert.Equal(moved.TransformRevision, styled.TransformRevision);
        Assert.Equal(moved.OrderingRevision, styled.OrderingRevision);

        scene.Update(handle, styled.Descriptor with { Layer = 9 });
        scene.PublishChanges();
        var reordered = SinglePublished(scene);
        Assert.Equal(styled.ContentRevision, reordered.ContentRevision);
        Assert.Equal(styled.StyleRevision, reordered.StyleRevision);
        Assert.Equal(styled.TransformRevision, reordered.TransformRevision);
        Assert.NotEqual(styled.OrderingRevision, reordered.OrderingRevision);

        scene.Update(handle, reordered.Descriptor with
        {
            Spans = [reordered.Descriptor.Spans[0] with { Text = "AB" }]
        });
        scene.PublishChanges();
        var content = SinglePublished(scene);
        Assert.NotEqual(reordered.ContentRevision, content.ContentRevision);
        Assert.Equal(reordered.StyleRevision, content.StyleRevision);
        Assert.Equal(reordered.TransformRevision, content.TransformRevision);
        Assert.Equal(reordered.OrderingRevision, content.OrderingRevision);
    }

    [Fact]
    public void TextLayoutCacheIgnoresStyleTransformAndOrderingButInvalidatesContent()
    {
        var font = CreateFont();
        var calls = 0;
        var portable = OpenTypeTextShaper2D.Default;
        var shaper = new ExternalTextShaper2D(
            "counting-portable",
            ((ITextShaperCapabilities2D)portable).Capabilities,
            (descriptor, fallback, options) =>
            {
                calls++;
                return portable.Shape(descriptor, fallback, options);
            });
        var shaping = new TextShapingCache2D(32);
        var layout = new TextLayoutCache2D(shaping, 32);
        var descriptor = Block(font);

        var first = layout.GetOrCreate(descriptor, null, shaper);
        var styleAndTransformOnly = descriptor with
        {
            Position = new Vector2(100, 200),
            Layer = 4,
            OrderInLayer = 7,
            Effect = new TextEffect2D(ColorRgba2D.White, 2f, ColorRgba2D.Black, new Vector2(2, 3), 1f),
            Spans = [descriptor.Spans[0] with { Color = new ColorRgba2D(1f, 0f, 0f, 1f) }]
        };
        var cached = layout.GetOrCreate(styleAndTransformOnly, null, shaper);

        Assert.Equal(first, cached);
        Assert.Equal(1, calls);
        Assert.Equal(1, layout.Hits);
        Assert.Equal(1, layout.Misses);
        Assert.Equal(1, shaping.Misses);

        var contentChanged = styleAndTransformOnly with { Spans = [styleAndTransformOnly.Spans[0] with { Text = "AB" }] };
        _ = layout.GetOrCreate(contentChanged, null, shaper);
        Assert.Equal(2, calls);
        Assert.Equal(2, layout.Misses);
        Assert.Equal(2, shaping.Misses);
    }

    [Fact]
    public void ComplexTextAutomaticallyRequiresProductionShaperCapabilities()
    {
        var font = CreateFont();
        var indic = Block(font) with
        {
            Spans = [new TextSpan2D("क", font, ColorRgba2D.White)],
            RequiredShapingCapabilities = TextShapingCapability2D.None
        };
        Assert.True(TextShapingContract2D.GetRequiredCapabilities(indic).HasFlag(TextShapingCapability2D.IndicComplexShaping));
        Assert.Throws<NotSupportedException>(() => OpenTypeTextShaper2D.Default.Shape(indic));

        var thai = Block(font) with { Spans = [new TextSpan2D("ไทย", font, ColorRgba2D.White)] };
        Assert.True(TextShapingContract2D.GetRequiredCapabilities(thai).HasFlag(TextShapingCapability2D.IndicComplexShaping));
        Assert.Throws<NotSupportedException>(() => OpenTypeTextShaper2D.Default.Shape(thai));

        var mixedBidi = Block(font) with { Spans = [new TextSpan2D("Aאב", font, ColorRgba2D.White)] };
        Assert.True(TextShapingContract2D.GetRequiredCapabilities(mixedBidi).HasFlag(TextShapingCapability2D.UnicodeBidi));
        Assert.Throws<NotSupportedException>(() => OpenTypeTextShaper2D.Default.Shape(mixedBidi));

        var production = new ExternalTextShaper2D(
            "production-test",
            TextShapingCapability2D.IndicComplexShaping | TextShapingCapability2D.UnicodeBidi,
            static (_, _, _) => new TextShapingResult2D(ImmutableArray<ShapedGlyph2D>.Empty, 0));
        Assert.Empty(production.Shape(indic).Glyphs);
        Assert.Empty(production.Shape(thai).Glyphs);
        Assert.Empty(production.Shape(mixedBidi).Glyphs);
    }

    [Fact]
    public async Task A2dFont3PreservesUnicodeMappingsAndShapingMetadata()
    {
        var glyph = new FontGlyph2D(7, 'A', .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, [128]);
        var replacement = new FontGlyph2D(8, 0xfffd, .6f, Vector2.Zero, Vector2.One, 1, 1, GlyphDistanceFieldKind2D.Sdf, [128]);
        var shaping = new OpenTypeShapingData2D(
            ligatures: [new FontLigatureSubstitution2D([7, 7], 7)],
            pairs: [new FontPairPositioning2D(7, 7, -.1f)]);
        var font = new FontAsset2D(
            "A2DFONT3", .8f, -.2f, .1f, [glyph, replacement],
            shapingData: shaping,
            unicodeMappings: [new FontUnicodeMapping2D('B', 7)]);

        var bytes = FontAssetPackage2D.Encode(font);
        Assert.True(bytes.AsSpan(0, 8).SequenceEqual("A2DFONT3"u8));
        var key = new ResourceKey2D("font.a2dfont3");
        var source = new AssetSource2D(key, bytes, FontAssetPackage2D.ContentType, "v1", "test");
        var imported = await new FontAssetImporter2D().ImportAsync(source, new AssetImportContext2D(key, source.ContentId, source.ContentType));
        var decoded = Assert.IsType<FontAsset2D>(imported.Value);

        Assert.True(decoded.TryGetGlyph(new Rune('B'), out var mapped));
        Assert.Equal(7, mapped.GlyphId);
        Assert.Equal(1, decoded.ShapingData.LigatureRuleCount);
        Assert.Equal(1, decoded.ShapingData.PairRuleCount);
    }

    [Fact]
    public void CffAndCff2DoNotRouteIntoPortableTrueTypeCompiler()
    {
        var cff = MinimalSfnt("CFF ");
        var cff2 = MinimalSfnt("CFF2");
        Assert.Equal(FontOutlineKind2D.Cff, FontOutlineInspector2D.Detect(cff));
        Assert.Equal(FontOutlineKind2D.Cff2, FontOutlineInspector2D.Detect(cff2));
        Assert.Throws<NotSupportedException>(() => FontCompilerRouter2D.Compile(cff));
        Assert.Throws<NotSupportedException>(() => FontCompilerRouter2D.Compile(cff2));
    }

    private static TextBlockSnapshot2D SinglePublished(TextScene2D scene)
    {
        var snapshot = scene.CaptureSnapshot();
        Assert.Equal(1, snapshot.Span.Length);
        return snapshot.Span[0];
    }

    private static TextBlockDescriptor2D Block(FontAsset2D font) => new()
    {
        Spans = [new TextSpan2D("AA", font, ColorRgba2D.White)],
        FontSize = 16f,
        MaximumWidth = 256f,
        Layer = 1
    };

    private static FontAsset2D CreateFont()
    {
        var sdf = new byte[] { 128 };
        return new FontAsset2D(
            "Stage10.4", .8f, -.2f, .1f,
            [
                new FontGlyph2D('A', .6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D('B', .6f, Vector2.Zero, Vector2.One, 1, 1, sdf),
                new FontGlyph2D(0xfffd, .6f, Vector2.Zero, Vector2.One, 1, 1, sdf)
            ]);
    }

    private static byte[] Solid(int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[checked(width * height * 4)];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = r;
            pixels[offset + 1] = g;
            pixels[offset + 2] = b;
            pixels[offset + 3] = a;
        }
        return pixels;
    }

    private static byte[] MinimalSfnt(string tag)
    {
        var bytes = new byte[28];
        bytes[0] = 0; bytes[1] = 1; bytes[2] = 0; bytes[3] = 0; // sfnt version
        bytes[4] = 0; bytes[5] = 1; // one table
        var ascii = System.Text.Encoding.ASCII.GetBytes(tag);
        ascii.CopyTo(bytes, 12);
        // offset=28, length=0; inspector only needs table tags.
        bytes[23] = 28;
        return bytes;
    }
}
