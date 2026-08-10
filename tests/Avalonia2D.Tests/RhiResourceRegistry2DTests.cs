using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Tests;

public sealed class RhiResourceRegistry2DTests
{
    [Fact]
    public void TextureArraySubregionUpdateIsRetainedAndJournaled()
    {
        using var resources = new RhiResourceRegistry2D();
        var descriptor = new RhiTextureDescriptor2D(
            4, 4, RhiTextureFormat2D.Rgba8Unorm,
            RhiTextureUsage2D.Sampled | RhiTextureUsage2D.CopyDestination,
            RhiTextureDimension2D.Texture2DArray, arrayLayers: 2);
        var texture = resources.CreateTexture(descriptor, new byte[descriptor.GetTotalDataSize()]);
        var patch = Enumerable.Range(0, 2 * 2 * 4).Select(static value => (byte)(value + 1)).ToArray();

        var before = resources.Serial;
        resources.WriteTextureRegion(texture, layer: 1, mipLevel: 0, x: 1, y: 1, width: 2, height: 2, patch);

        var scratch = new RhiRegistryDeltaBuffer2D();
        var delta = resources.CaptureDelta(before, forceFullSnapshot: false, scratch);
        Assert.Equal(1, delta.ChangeCount);
        var update = delta.Changes[0];
        Assert.Equal(RhiRegistryChangeKind2D.UpdateTexture, update.Kind);
        var payload = update.TextureUpdate;
        Assert.Equal(1, payload.Layer);
        Assert.Equal(1, payload.X);
        Assert.Equal(1, payload.Y);
        Assert.Equal(8, payload.TightRowPitch);
        Assert.Equal(16, payload.SourceRowPitch);
        Assert.NotEmpty(payload.Data.ToArray());

        var full = resources.CaptureDelta(0, forceFullSnapshot: true, scratch);
        Assert.Equal(1, full.ChangeCount);
        var create = full.Changes[0].CreatePayload;
        var layerOffset = descriptor.GetSubresourceOffset(1, 0);
        Assert.Equal(patch.AsSpan(0, 8).ToArray(), create.Data.Slice(layerOffset + (1 * 4 + 1) * 4, 8).ToArray());
        Assert.Equal(patch.AsSpan(8, 8).ToArray(), create.Data.Slice(layerOffset + (2 * 4 + 1) * 4, 8).ToArray());
    }

    [Fact]
    public void DependentResourcesMustBeDestroyedFirst()
    {
        using var resources = new RhiResourceRegistry2D();
        var texture = resources.CreateTexture(new RhiTextureDescriptor2D(
            2, 2, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.Sampled));
        var sampler = resources.CreateSampler(RhiSamplerDescriptor2D.NearestClamp);
        var group = resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, texture, sampler)]));

        Assert.Throws<InvalidOperationException>(() => resources.Destroy(texture));
        resources.Destroy(group);
        resources.Destroy(texture);
        resources.Destroy(sampler);
    }

    [Fact]
    public void StaleAndWrongKindHandlesAreRejected()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            64, RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Dynamic));
        var forged = buffer with { Generation = buffer.Generation + 1 };
        Assert.False(resources.IsAlive(forged));
        Assert.Throws<InvalidOperationException>(() => resources.GetDescriptor<RhiBufferDescriptor2D>(forged));
        Assert.Throws<InvalidOperationException>(() => resources.GetDescriptor<RhiTextureDescriptor2D>(buffer));
    }

    [Fact]
    public void RenderTargetsDoNotRetainUnnecessaryCpuPixelMirrors()
    {
        using var resources = new RhiResourceRegistry2D();
        resources.CreateTexture(new RhiTextureDescriptor2D(
            256, 128, RhiTextureFormat2D.Rgba8Unorm,
            RhiTextureUsage2D.RenderTarget | RhiTextureUsage2D.Sampled));

        var scratch = new RhiRegistryDeltaBuffer2D();
        var full = resources.CaptureDelta(0, forceFullSnapshot: true, scratch);
        Assert.Equal(1, full.ChangeCount);
        Assert.True(full.Changes[0].CreatePayload.Data.IsEmpty);
    }

    [Fact]
    public void BindGroupRejectsTextureWithoutSampledUsage()
    {
        using var resources = new RhiResourceRegistry2D();
        var texture = resources.CreateTexture(new RhiTextureDescriptor2D(
            16, 16, RhiTextureFormat2D.Rgba8Unorm, RhiTextureUsage2D.RenderTarget));
        var sampler = resources.CreateSampler(RhiSamplerDescriptor2D.LinearClamp);

        Assert.Throws<ArgumentException>(() => resources.CreateBindGroup(new RhiBindGroupDescriptor2D(
            [new RhiTextureBinding2D(0, texture, sampler)])));
    }

    [Fact]
    public void UniformBindingRangeValidationCannotBeBypassedByIntegerOverflow()
    {
        using var resources = new RhiResourceRegistry2D();
        var buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(64, RhiBufferUsage2D.Uniform));
        var descriptor = new RhiBindGroupDescriptor2D(
            uniformBuffers: [new RhiUniformBufferBinding2D(0, buffer, int.MaxValue, 2)]);

        Assert.Throws<ArgumentOutOfRangeException>(() => resources.CreateBindGroup(descriptor));
    }
}
