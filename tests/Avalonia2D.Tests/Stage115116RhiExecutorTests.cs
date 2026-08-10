using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class Stage115116RhiExecutorTests
{
    [Fact]
    public void BulkBufferUploadRangesJournalSparseUpdatesWithoutPerRangeRegistryCalls()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            2048,
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic));
        var source = Enumerable.Range(0, 64).Select(static value => (byte)value).ToArray();
        var baseline = resources.Serial;
        var notifications = 0;
        resources.Changed += (_, _) => notifications++;

        resources.WriteBufferRanges(buffer, source,
        [
            new RhiBufferUploadRange2D(0, 32, 16),
            new RhiBufferUploadRange2D(32, 1536, 16)
        ]);

        Assert.Equal(1, notifications);
        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureDelta(baseline, forceFullSnapshot: false, scratch);
        Assert.Equal(2, delta.ChangeCount);
        Assert.Equal(32, delta.Changes[0].BufferUpdate.Offset);
        Assert.Equal(source.AsSpan(0, 16).ToArray(), delta.Changes[0].BufferUpdate.Data.ToArray());
        Assert.Equal(1536, delta.Changes[1].BufferUpdate.Offset);
        Assert.Equal(source.AsSpan(32, 16).ToArray(), delta.Changes[1].BufferUpdate.Data.ToArray());
    }

    [Fact]
    public void BulkBufferUploadRangesRejectInvalidBatchBeforeJournalMutation()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            256,
            RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic));
        var source = new byte[32];
        var baseline = resources.Serial;

        Assert.Throws<ArgumentOutOfRangeException>(() => resources.WriteBufferRanges(buffer, source,
        [
            new RhiBufferUploadRange2D(0, 0, 16),
            new RhiBufferUploadRange2D(16, 250, 16)
        ]));

        Assert.Equal(baseline, resources.Serial);
        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureDelta(baseline, forceFullSnapshot: false, scratch);
        Assert.Equal(0, delta.ChangeCount);
    }

    [Fact]
    public void RecordingViewRejectsDestroyedHandleImmediately()
    {
        using var resources = new RhiResourceRegistry2D();
        var pipeline = CreatePipeline(resources);
        var vertex = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
        resources.Destroy(vertex);
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        pass.SetPipeline(pipeline);

        Assert.Throws<InvalidOperationException>(() => pass.SetVertexBuffer(0, vertex, 0, 64));
    }

    [Fact]
    public void RepeatedSlicesOfSameBufferAreReferencedOncePerCommandBuffer()
    {
        using var resources = new RhiResourceRegistry2D();
        var pipeline = CreatePipeline(resources);
        var vertex = resources.CreateBuffer(new RhiBufferDescriptor2D(128, RhiBufferUsage2D.Vertex));
        var encoder = new RhiCommandEncoder2D(resources);
        using (var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D()))
        {
            pass.SetPipeline(pipeline);
            pass.SetVertexBuffer(0, vertex, 0, 64);
            pass.Draw(3);
            pass.SetVertexBuffer(0, vertex, 64, 64);
            pass.Draw(3);
            pass.SetVertexBuffer(0, vertex, 0, 64);
            pass.Draw(3);
        }

        var commandBuffer = encoder.Finish();
        var occurrences = 0;
        foreach (var handle in commandBuffer.ReferencedResources)
            if (handle == vertex) occurrences++;
        Assert.Equal(1, occurrences);
    }

    [Fact]
    public void BoundSliceCapacityIsRecomputedOnlyWhenVertexBindingChanges()
    {
        using var resources = new RhiResourceRegistry2D();
        var pipeline = CreatePipeline(resources);
        var vertex = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Vertex));
        var encoder = new RhiCommandEncoder2D(resources);
        using var pass = encoder.BeginRenderPass(new RhiRenderPassDescriptor2D());
        pass.SetPipeline(pipeline);
        pass.SetVertexBuffer(0, vertex, 0, 24);
        pass.Draw(3);
        Assert.Throws<InvalidOperationException>(() => pass.Draw(4));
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
}
