namespace Avalonia2D.Graphics.Rhi;

public sealed class RhiPipelineCache2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly Dictionary<RhiRenderPipelineDescriptor2D, RhiResourceHandle2D> _pipelines;
    private bool _disposed;

    public RhiPipelineCache2D(RhiResourceRegistry2D resources)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _pipelines = new Dictionary<RhiRenderPipelineDescriptor2D, RhiResourceHandle2D>(PipelineDescriptorComparer.Instance);
    }

    public int Count => _pipelines.Count;

    public RhiResourceHandle2D GetOrCreate(RhiRenderPipelineDescriptor2D descriptor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (_pipelines.TryGetValue(descriptor, out var existing) && _resources.IsAlive(existing)) return existing;
        var created = _resources.CreateRenderPipeline(descriptor);
        _pipelines[descriptor] = created;
        return created;
    }

    public bool Remove(RhiRenderPipelineDescriptor2D descriptor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(descriptor);
        if (!_pipelines.Remove(descriptor, out var handle)) return false;
        if (_resources.IsAlive(handle)) _resources.Destroy(handle);
        return true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var handle in _pipelines.Values)
            if (_resources.IsAlive(handle)) _resources.Destroy(handle);
        _pipelines.Clear();
    }

    private sealed class PipelineDescriptorComparer : IEqualityComparer<RhiRenderPipelineDescriptor2D>
    {
        public static PipelineDescriptorComparer Instance { get; } = new();

        public bool Equals(RhiRenderPipelineDescriptor2D? x, RhiRenderPipelineDescriptor2D? y)
        {
            if (ReferenceEquals(x, y)) return true;
            if (x is null || y is null) return false;
            return x.VertexShader == y.VertexShader &&
                   x.FragmentShader == y.FragmentShader &&
                   x.Topology == y.Topology &&
                   x.CullMode == y.CullMode &&
                   x.FrontFace == y.FrontFace &&
                   x.Blend == y.Blend &&
                   x.DepthStencil == y.DepthStencil &&
                   x.ColorWriteMask == y.ColorWriteMask &&
                   x.ColorFormat == y.ColorFormat &&
                   x.DepthStencilFormat == y.DepthStencilFormat &&
                   x.VertexBuffers.SequenceEqual(y.VertexBuffers, VertexBufferComparer.Instance) &&
                   x.Bindings.SequenceEqual(y.Bindings);
        }

        public int GetHashCode(RhiRenderPipelineDescriptor2D descriptor)
        {
            var hash = new HashCode();
            hash.Add(descriptor.VertexShader);
            hash.Add(descriptor.FragmentShader);
            hash.Add(descriptor.Topology);
            hash.Add(descriptor.CullMode);
            hash.Add(descriptor.FrontFace);
            hash.Add(descriptor.Blend);
            hash.Add(descriptor.DepthStencil);
            hash.Add(descriptor.ColorWriteMask);
            hash.Add(descriptor.ColorFormat);
            hash.Add(descriptor.DepthStencilFormat);
            foreach (var layout in descriptor.VertexBuffers)
            {
                hash.Add(layout.Slot);
                hash.Add(layout.Stride);
                hash.Add(layout.StepMode);
                foreach (var attribute in layout.Attributes) hash.Add(attribute);
            }
            foreach (var binding in descriptor.Bindings) hash.Add(binding);
            return hash.ToHashCode();
        }
    }

    private sealed class VertexBufferComparer : IEqualityComparer<RhiVertexBufferLayout2D>
    {
        public static VertexBufferComparer Instance { get; } = new();
        public bool Equals(RhiVertexBufferLayout2D? x, RhiVertexBufferLayout2D? y)
            => ReferenceEquals(x, y) || x is not null && y is not null && x.Slot == y.Slot && x.Stride == y.Stride &&
               x.StepMode == y.StepMode && x.Attributes.SequenceEqual(y.Attributes);
        public int GetHashCode(RhiVertexBufferLayout2D value)
        {
            var hash = new HashCode();
            hash.Add(value.Slot);
            hash.Add(value.Stride);
            hash.Add(value.StepMode);
            foreach (var attribute in value.Attributes) hash.Add(attribute);
            return hash.ToHashCode();
        }
    }
}
