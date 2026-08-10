using Avalonia2D.Graphics.Rhi;
using Avalonia2D.Render2D.Atlases;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Tests;

public sealed class TextureAtlas2DTests
{
    [Fact]
    public void DefaultOptionsAreValidAndStatic()
    {
        var options = new TextureAtlasOptions2D();
        options.Validate();
        Assert.Equal(TextureAtlasMutability2D.Static, options.Mutability);
        Assert.Equal(TextureAtlasMipPolicy2D.Disabled, options.MipPolicy);
        Assert.Equal(0.5f, options.UvInsetPixels);
    }

    [Fact]
    public void StaticBuilderPacksDeterministicallyWithoutOverlap()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var builder = new TextureAtlasBuilder2D();
        for (var index = 0; index < 24; index++)
            builder.Add($"asset-{index:D2}", 12 + index % 5, 10 + index % 7, Solid(20, 20, (byte)(index + 1)), sourceRowPitch: 20 * 4);
        var result = builder.Build(textures, new TextureAtlasOptions2D
        {
            PageWidth = 128,
            PageHeight = 128,
            MaximumPages = 4,
            PaddingPixels = 1,
            ExtrusionPixels = 1,
            PackingPolicy = TextureAtlasPackingPolicy2D.BestAreaFitDescending
        });
        using var atlas = result.Atlas;
        Assert.True(atlas.IsSealed);
        Assert.Equal(24, result.Regions.Count);
        var regions = atlas.CaptureRegions();
        foreach (var group in regions.GroupBy(static region => region.PageIndex))
        {
            var items = group.ToArray();
            for (var first = 0; first < items.Length; first++)
            for (var second = first + 1; second < items.Length; second++)
                Assert.False(items[first].AllocationRect.Intersects(items[second].AllocationRect));
        }
        foreach (var region in regions)
        {
            Assert.True(region.UvRect.U0 >= 0f && region.UvRect.V0 >= 0f);
            Assert.True(region.UvRect.U1 <= 1f && region.UvRect.V1 <= 1f);
        }
    }

    [Fact]
    public void UploadContainsTransparentPaddingAndExtrudedEdges()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 32,
            PageHeight = 32,
            PaddingPixels = 1,
            ExtrusionPixels = 1,
            UvInsetPixels = 0f,
            Srgb = false
        });
        byte[] source =
        [
            10, 20, 30, 255, 40, 50, 60, 255,
            70, 80, 90, 255, 100, 110, 120, 255
        ];
        var upload = atlas.BuildAllocationUploadForTests(2, 2, source);
        Assert.Equal(6 * 6 * 4, upload.Length);
        AssertPixel(upload, 6, 0, 0, 0, 0, 0, 0);
        AssertPixel(upload, 6, 1, 1, 10, 20, 30, 255);
        AssertPixel(upload, 6, 4, 1, 40, 50, 60, 255);
        AssertPixel(upload, 6, 1, 4, 70, 80, 90, 255);
        AssertPixel(upload, 6, 4, 4, 100, 110, 120, 255);
        AssertPixel(upload, 6, 5, 5, 0, 0, 0, 0);
    }

    [Fact]
    public void DynamicAtlasReusesFreedSlotWithNewGeneration()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D
        {
            PageWidth = 64,
            PageHeight = 64,
            MaximumPages = 1,
            Mutability = TextureAtlasMutability2D.Dynamic
        });
        var first = atlas.AddRegion(8, 8, Solid(8, 8, 10));
        var firstInfo = atlas.GetRegionInfo(first);
        atlas.RemoveRegion(first);
        Assert.False(atlas.IsAlive(first));
        var second = atlas.AddRegion(8, 8, Solid(8, 8, 20));
        var secondInfo = atlas.GetRegionInfo(second);
        Assert.Equal(first.Index, second.Index);
        Assert.NotEqual(first.Generation, second.Generation);
        Assert.Equal(firstInfo.PageIndex, secondInfo.PageIndex);
    }

    [Fact]
    public void SealedStaticAtlasRejectsMutation()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        using var atlas = new TextureAtlas2D(textures, new TextureAtlasOptions2D { PageWidth = 64, PageHeight = 64 });
        var region = atlas.AddRegion(8, 8, Solid(8, 8, 10));
        atlas.Seal();
        Assert.Throws<InvalidOperationException>(() => atlas.UpdateRegion(region, Solid(8, 8, 20)));
        Assert.Throws<InvalidOperationException>(() => atlas.RemoveRegion(region));
        Assert.Throws<InvalidOperationException>(() => atlas.AddRegion(8, 8, Solid(8, 8, 30)));
    }

    [Fact]
    public void MipGenerationTracksDirtyStateAndContextGeneration()
    {
        using var resources = new RhiResourceRegistry2D();
        using var textures = new SpriteTextureRegistry2D(resources);
        var texture = textures.CreateMipmappedRgba8(16, 16, Solid(16, 16, 255), 3, SpriteAlphaMode2D.Premultiplied, false, "mipped");

        var first = new RhiCommandEncoder2D(resources);
        Assert.Equal(1, textures.RecordPendingMipmaps(first, 1));
        Assert.Equal(1, CountCommands(first.Finish(), RhiCommandKind2D.GenerateMipmaps));

        var stable = new RhiCommandEncoder2D(resources);
        Assert.Equal(0, textures.RecordPendingMipmaps(stable, 1));
        Assert.Equal(0, stable.Finish().CommandCount);

        textures.UpdateRgba8Region(texture, 0, 0, 4, 4, Solid(4, 4, 128), SpriteAlphaMode2D.Premultiplied);
        var dirty = new RhiCommandEncoder2D(resources);
        Assert.Equal(1, textures.RecordPendingMipmaps(dirty, 1));

        var restored = new RhiCommandEncoder2D(resources);
        Assert.Equal(1, textures.RecordPendingMipmaps(restored, 2));
    }

    [Fact]
    public void MipPolicyRequiresSufficientExtrusion()
    {
        var options = new TextureAtlasOptions2D
        {
            PageWidth = 256,
            PageHeight = 256,
            MipPolicy = TextureAtlasMipPolicy2D.Generate,
            MipLevels = 4,
            PaddingPixels = 1,
            ExtrusionPixels = 2
        };
        Assert.Throws<ArgumentException>(options.Validate);
    }

    private static byte[] Solid(int width, int height, byte value)
    {
        var data = new byte[width * height * 4];
        for (var offset = 0; offset < data.Length; offset += 4)
        {
            data[offset] = value;
            data[offset + 1] = value;
            data[offset + 2] = value;
            data[offset + 3] = 255;
        }
        return data;
    }

    private static void AssertPixel(byte[] pixels, int width, int x, int y, byte r, byte g, byte b, byte a)
    {
        var offset = (y * width + x) * 4;
        Assert.Equal(r, pixels[offset]);
        Assert.Equal(g, pixels[offset + 1]);
        Assert.Equal(b, pixels[offset + 2]);
        Assert.Equal(a, pixels[offset + 3]);
    }

    private static int CountCommands(RhiCommandBuffer2D buffer, RhiCommandKind2D kind)
    {
        var count = 0;
        foreach (var command in buffer.Commands) if (command.Kind == kind) count++;
        return count;
    }
}
