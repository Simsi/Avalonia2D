using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class RhiDescriptor2DTests
{
    [Fact]
    public void DepthStencilTextureIsRestrictedToPortableAttachmentShape()
    {
        Assert.Throws<NotSupportedException>(() => new RhiTextureDescriptor2D(
            64, 64, RhiTextureFormat2D.Depth24Stencil8,
            RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled));
        Assert.Throws<NotSupportedException>(() => new RhiTextureDescriptor2D(
            64, 64, RhiTextureFormat2D.Depth24Stencil8,
            RhiTextureUsage2D.RenderTarget,
            RhiTextureDimension2D.Texture2DArray, arrayLayers: 2));
    }

    [Fact]
    public void RejectsNonPortableShaderAndExcessMipCount()
    {
        Assert.Throws<ArgumentException>(() => new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Vertex, "void main(){}"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RhiTextureDescriptor2D(
            4, 4, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.Sampled, mipLevels: 4));
    }

    [Fact]
    public void VertexAttributeRangeValidationCannotBeBypassedByIntegerOverflow()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RhiVertexBufferLayout2D(
            0,
            16,
            RhiVertexStepMode2D.Vertex,
            [new RhiVertexAttribute2D("position", 0, RhiVertexFormat2D.Float4, int.MaxValue)]));
    }
}
