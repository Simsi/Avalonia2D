using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class RhiPipelineCache2DTests
{
    [Fact]
    public void StructurallyEquivalentDescriptorsSharePipeline()
    {
        using var resources = new RhiResourceRegistry2D();
        using var cache = new RhiPipelineCache2D(resources);
        var vertex = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Vertex, "#version 300 es\nlayout(location=0) in vec2 p; void main(){gl_Position=vec4(p,0,1);}"));
        var fragment = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Fragment, "#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(1);}"));

        var first = CreateDescriptor(vertex, fragment);
        var second = CreateDescriptor(vertex, fragment);
        var firstHandle = cache.GetOrCreate(first);
        var secondHandle = cache.GetOrCreate(second);

        Assert.Equal(firstHandle, secondHandle);
        Assert.Equal(1, cache.Count);
    }

    private static RhiRenderPipelineDescriptor2D CreateDescriptor(RhiResourceHandle2D vertex, RhiResourceHandle2D fragment)
        => new(vertex, fragment,
            [new RhiVertexBufferLayout2D(0, 8, RhiVertexStepMode2D.Vertex,
                [new RhiVertexAttribute2D("p", 0, RhiVertexFormat2D.Float2, 0)])],
            label: "label-is-not-part-of-gpu-identity");
}
