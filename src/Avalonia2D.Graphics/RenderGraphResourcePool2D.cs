using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics;

public readonly record struct RenderGraphResourcePoolStatistics2D(
    long RetainedBytes,
    int LeasedResources,
    long TextureReuseHits,
    long TextureMisses,
    long BufferReuseHits,
    long BufferMisses,
    long EvictedResources);

/// <summary>
/// Cross-frame/cross-graph retained pool for physical render-graph resources. A compiled graph leases
/// resources for its lifetime and returns them on resize/dispose; another graph using the same RHI
/// registry can reuse the exact GPU allocations. The pool never substitutes incompatible resources.
/// </summary>
public sealed class RenderGraphResourcePool2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly object _gate = new();
    private readonly Dictionary<TextureKey, Stack<PooledTexture>> _textures = new();
    private readonly Dictionary<BufferKey, Stack<PooledBuffer>> _buffers = new();
    private bool _disposed;
    private long _retainedBytes;
    private int _leasedResources;
    private long _maximumRetainedBytes = 256L * 1024L * 1024L;
    private long _textureReuseHits;
    private long _textureMisses;
    private long _bufferReuseHits;
    private long _bufferMisses;
    private long _evictedResources;

    public RenderGraphResourcePool2D(RhiResourceRegistry2D resources)
        => _resources = resources ?? throw new ArgumentNullException(nameof(resources));

    public RhiResourceRegistry2D Resources => _resources;
    public long RetainedBytes { get { lock (_gate) return _retainedBytes; } }
    public int LeasedResources { get { lock (_gate) return _leasedResources; } }
    public long MaximumRetainedBytes
    {
        get { lock (_gate) return _maximumRetainedBytes; }
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate)
            {
                ThrowIfDisposed();
                _maximumRetainedBytes = value;
                if (_retainedBytes > value) TrimToBudgetLocked(value);
            }
        }
    }

    internal RhiResourceHandle2D AcquireTexture(RhiTextureDescriptor2D descriptor)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var key = TextureKey.From(descriptor);
            if (_textures.TryGetValue(key, out var free))
            {
                while (free.Count != 0)
                {
                    var reused = free.Pop();
                    _retainedBytes -= reused.SizeInBytes;
                    if (!_resources.IsAlive(reused.Handle)) continue;
                    _leasedResources++;
                    _textureReuseHits++;
                    return reused.Handle;
                }
            }
            _leasedResources++;
            _textureMisses++;
        }
        try { return _resources.CreateTexture(descriptor); }
        catch
        {
            lock (_gate) if (_leasedResources > 0) _leasedResources--;
            throw;
        }
    }

    internal RhiResourceHandle2D AcquireBuffer(RhiBufferDescriptor2D descriptor)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var key = BufferKey.From(descriptor);
            if (_buffers.TryGetValue(key, out var free))
            {
                while (free.Count != 0)
                {
                    var reused = free.Pop();
                    _retainedBytes -= reused.SizeInBytes;
                    if (!_resources.IsAlive(reused.Handle)) continue;
                    _leasedResources++;
                    _bufferReuseHits++;
                    return reused.Handle;
                }
            }
            _leasedResources++;
            _bufferMisses++;
        }
        try { return _resources.CreateBuffer(descriptor); }
        catch
        {
            lock (_gate) if (_leasedResources > 0) _leasedResources--;
            throw;
        }
    }

    internal void ReleaseTexture(RhiResourceHandle2D handle, RhiTextureDescriptor2D descriptor)
    {
        if (!handle.IsValid) return;
        lock (_gate)
        {
            if (_leasedResources > 0) _leasedResources--;
            if (_disposed || !_resources.IsAlive(handle))
            {
                if (_resources.IsAlive(handle)) _resources.Destroy(handle);
                return;
            }
            var key = TextureKey.From(descriptor);
            if (!_textures.TryGetValue(key, out var free)) _textures.Add(key, free = new Stack<PooledTexture>());
            var bytes = descriptor.GetEstimatedGpuSize();
            if (bytes > _maximumRetainedBytes)
            {
                _resources.Destroy(handle);
                _evictedResources++;
                return;
            }
            TrimToBudgetLocked(_maximumRetainedBytes - bytes);
            free.Push(new PooledTexture(handle, bytes));
            _retainedBytes = checked(_retainedBytes + bytes);
        }
    }

    internal void ReleaseBuffer(RhiResourceHandle2D handle, RhiBufferDescriptor2D descriptor)
    {
        if (!handle.IsValid) return;
        lock (_gate)
        {
            if (_leasedResources > 0) _leasedResources--;
            if (_disposed || !_resources.IsAlive(handle))
            {
                if (_resources.IsAlive(handle)) _resources.Destroy(handle);
                return;
            }
            var key = BufferKey.From(descriptor);
            if (!_buffers.TryGetValue(key, out var free)) _buffers.Add(key, free = new Stack<PooledBuffer>());
            var bytes = (long)descriptor.SizeInBytes;
            if (bytes > _maximumRetainedBytes)
            {
                _resources.Destroy(handle);
                _evictedResources++;
                return;
            }
            TrimToBudgetLocked(_maximumRetainedBytes - bytes);
            free.Push(new PooledBuffer(handle, bytes));
            _retainedBytes = checked(_retainedBytes + bytes);
        }
    }


    public RenderGraphResourcePoolStatistics2D GetStatistics()
    {
        lock (_gate)
            return new RenderGraphResourcePoolStatistics2D(
                _retainedBytes, _leasedResources, _textureReuseHits, _textureMisses,
                _bufferReuseHits, _bufferMisses, _evictedResources);
    }

    /// <summary>Destroys currently unleased cached allocations. Leased graph resources are unaffected.</summary>
    public void Trim()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            DestroyFreeResourcesLocked();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            DestroyFreeResourcesLocked();
        }
    }

    private void TrimToBudgetLocked(long targetBytes)
    {
        targetBytes = Math.Max(0, targetBytes);
        if (_retainedBytes <= targetBytes) return;
        foreach (var free in _textures.Values)
        {
            while (free.Count != 0 && _retainedBytes > targetBytes)
            {
                var item = free.Pop();
                _retainedBytes = Math.Max(0, _retainedBytes - item.SizeInBytes);
                if (_resources.IsAlive(item.Handle)) { _resources.Destroy(item.Handle); _evictedResources++; }
            }
            if (_retainedBytes <= targetBytes) return;
        }
        foreach (var free in _buffers.Values)
        {
            while (free.Count != 0 && _retainedBytes > targetBytes)
            {
                var item = free.Pop();
                _retainedBytes = Math.Max(0, _retainedBytes - item.SizeInBytes);
                if (_resources.IsAlive(item.Handle)) { _resources.Destroy(item.Handle); _evictedResources++; }
            }
            if (_retainedBytes <= targetBytes) return;
        }
    }

    private void DestroyFreeResourcesLocked()
    {
        foreach (var free in _textures.Values)
            while (free.Count != 0)
            {
                var item = free.Pop();
                if (_resources.IsAlive(item.Handle)) { _resources.Destroy(item.Handle); _evictedResources++; }
            }
        foreach (var free in _buffers.Values)
            while (free.Count != 0)
            {
                var item = free.Pop();
                if (_resources.IsAlive(item.Handle)) { _resources.Destroy(item.Handle); _evictedResources++; }
            }
        _textures.Clear();
        _buffers.Clear();
        _retainedBytes = 0;
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    private readonly record struct PooledTexture(RhiResourceHandle2D Handle, long SizeInBytes);
    private readonly record struct PooledBuffer(RhiResourceHandle2D Handle, long SizeInBytes);

    // Labels are diagnostic metadata and deliberately excluded from pool compatibility.
    private readonly record struct TextureKey(
        int Width, int Height, int Layers, int MipLevels, int SampleCount,
        RhiTextureFormat2D Format, RhiTextureUsage2D Usage, RhiTextureDimension2D Dimension, RhiResourceResidency2D Residency)
    {
        public static TextureKey From(in RhiTextureDescriptor2D descriptor)
            => new(descriptor.Width, descriptor.Height, descriptor.ArrayLayers, descriptor.MipLevels, descriptor.SampleCount,
                descriptor.Format, descriptor.Usage, descriptor.Dimension, descriptor.Residency);
    }

    private readonly record struct BufferKey(int SizeInBytes, RhiBufferUsage2D Usage, RhiResourceResidency2D Residency)
    {
        public static BufferKey From(in RhiBufferDescriptor2D descriptor)
            => new(descriptor.SizeInBytes, descriptor.Usage, descriptor.Residency);
    }
}
