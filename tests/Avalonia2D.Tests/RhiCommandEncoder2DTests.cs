using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class RhiCommandEncoder2DTests
{
    [Fact]
    public void RecordsPortableInstancedDrawAndPassStatistics()
    {
        using var resources = new RhiResourceRegistry2D();
        var vertexBuffer = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
        var pipeline = CreatePipeline(resources);
        var encoder = new RhiCommandEncoder2D(resources);

        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(clearColor: ColorRgba2D.Black)))
        {
            pass.SetViewport(new RhiViewport2D(0, 0, 640, 360));
            pass.SetScissorRect(new RhiScissorRect2D(16, 12, 608, 336));
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, vertexBuffer, 0, 64);
            pass.Draw(4, 128);
            pass.DisableScissor();
        }

        var commands = encoder.Finish();
        Assert.Equal(1, commands.RenderPassCount);
        Assert.Equal(1, commands.DrawCallCount);
        Assert.Equal(8, commands.CommandCount);
        Assert.True(ContainsResource(commands, pipeline));
        Assert.True(ContainsResource(commands, vertexBuffer));
    }

    [Fact]
    public void DrawRequiresPipelineAndAllVertexSlots()
    {
        using var resources = new RhiResourceRegistry2D();
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        var missingStateThrown = false;
        try { pass.Draw(3); }
        catch (InvalidOperationException) { missingStateThrown = true; }
        Assert.True(missingStateThrown);
    }

    [Fact]
    public void BaseInstanceIsRejectedByPortableContract()
    {
        using var resources = new RhiResourceRegistry2D();
        var vertexBuffer = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
        var pipeline = CreatePipeline(resources);
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, vertexBuffer, 0, 64);
        var baseInstanceThrown = false;
        try { pass.Draw(3, firstInstance: 1); }
        catch (NotSupportedException) { baseInstanceThrown = true; }
        Assert.True(baseInstanceThrown);
    }

    [Fact]
    public void CopiesCannotBeRecordedInsideRenderPass()
    {
        using var resources = new RhiResourceRegistry2D();
        var source = resources.CreateBuffer(new RhiBufferDescriptor2D(16, RhiBufferUsage2D.CopySource));
        var destination = resources.CreateBuffer(new RhiBufferDescriptor2D(16, RhiBufferUsage2D.CopyDestination));
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        Assert.Throws<InvalidOperationException>(() => encoder.CopyBufferToBuffer(source, 0, destination, 0, 16));
    }

    [Fact]
    public void BufferSliceRangeValidationCannotBeBypassedByIntegerOverflow()
    {
        using var resources = new RhiResourceRegistry2D();
        var source = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.CopySource));
        var destination = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.CopyDestination));
        var vertex = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
        var index = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Index));
        var feedback = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.TransformFeedback));
        var encoder = new RhiCommandEncoder2D(resources);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            encoder.CopyBufferToBuffer(source, int.MaxValue, destination, 0, 2));

        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        var vertexRejected = false;
        try { pass.SetVertexBuffer(0, vertex, int.MaxValue, 2); }
        catch (ArgumentOutOfRangeException) { vertexRejected = true; }
        Assert.True(vertexRejected);

        var indexRejected = false;
        try { pass.SetIndexBuffer(index, RhiIndexFormat2D.UInt16, int.MaxValue - 1, 4); }
        catch (ArgumentOutOfRangeException) { indexRejected = true; }
        Assert.True(indexRejected);

        var feedbackRejected = false;
        try { pass.SetTransformFeedbackBuffer(feedback, int.MaxValue - 3, 4); }
        catch (ArgumentOutOfRangeException) { feedbackRejected = true; }
        Assert.True(feedbackRejected);
    }


    [Fact]
    public void IndexedDrawValidatesInstanceBufferCapacity()
    {
        using var resources = new RhiResourceRegistry2D();
        var vertexShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Vertex,
            "#version 300 es\nlayout(location=0) in vec2 p; layout(location=1) in vec2 o; void main(){gl_Position=vec4(p+o,0.0,1.0);}"));
        var fragmentShader = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Fragment,
            "#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(1.0);}"));
        var pipeline = resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            vertexShader, fragmentShader,
            [
                new RhiVertexBufferLayout2D(0, 8, RhiVertexStepMode2D.Vertex,
                    [new RhiVertexAttribute2D("p", 0, RhiVertexFormat2D.Float2, 0)]),
                new RhiVertexBufferLayout2D(1, 8, RhiVertexStepMode2D.Instance,
                    [new RhiVertexAttribute2D("o", 1, RhiVertexFormat2D.Float2, 0)])
            ]));
        var vertices = resources.CreateBuffer(new RhiBufferDescriptor2D(32, RhiBufferUsage2D.Vertex));
        var instances = resources.CreateBuffer(new RhiBufferDescriptor2D(8, RhiBufferUsage2D.Vertex));
        var indices = resources.CreateBuffer(new RhiBufferDescriptor2D(6, RhiBufferUsage2D.Index));
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, vertices, 0, 32);
        pass.SetVertexBuffer(1, instances, 0, 8);
        pass.SetIndexBuffer(indices, RhiIndexFormat2D.UInt16, 0, 6);

        var rangeThrown = false;
        try { pass.DrawIndexed(3, instanceCount: 2); }
        catch (InvalidOperationException) { rangeThrown = true; }
        Assert.True(rangeThrown);
    }

    private static RhiResourceHandle2D CreatePipeline(RhiResourceRegistry2D resources)
    {
        var vertex = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Vertex,
            "#version 300 es\nlayout(location=0) in vec2 aPosition; void main(){gl_Position=vec4(aPosition,0.0,1.0);}"));
        var fragment = resources.CreateShaderModule(new RhiShaderModuleDescriptor2D(
            RhiShaderStage2D.Fragment,
            "#version 300 es\nprecision highp float; out vec4 c; void main(){c=vec4(1.0);}"));
        return resources.CreateRenderPipeline(new RhiRenderPipelineDescriptor2D(
            vertex,
            fragment,
            [new RhiVertexBufferLayout2D(0, 8, RhiVertexStepMode2D.Vertex,
                [new RhiVertexAttribute2D("aPosition", 0, RhiVertexFormat2D.Float2, 0)])]));
    }

    private static bool ContainsResource(RhiCommandBuffer2D buffer, RhiResourceHandle2D resource)
    {
        foreach (var handle in buffer.ReferencedResources) if (handle == resource) return true;
        return false;
    }
}
