using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics;

/// <summary>Records several GPU frame sources in deterministic order without per-frame enumeration allocations.</summary>
public sealed class CompositeFrameSource2D : IRhiFrameSource2D, IDisposable
{
    private IRhiFrameSource2D[] _sources = Array.Empty<IRhiFrameSource2D>();
    private bool _disposed;

    public CompositeFrameSource2D(params IRhiFrameSource2D[] sources) => SetSources(sources);
    public event EventHandler? Invalidated;
    public ReadOnlySpan<IRhiFrameSource2D> Sources => _sources;

    public void SetSources(params IRhiFrameSource2D[] sources)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(sources);
        var copy = new IRhiFrameSource2D[sources.Length];
        for (var i = 0; i < sources.Length; i++)
            copy[i] = sources[i] ?? throw new ArgumentException("Composite frame sources cannot contain null.", nameof(sources));

        for (var i = 0; i < _sources.Length; i++) _sources[i].Invalidated -= OnInvalidated;
        for (var i = 0; i < copy.Length; i++) copy[i].Invalidated += OnInvalidated;
        Volatile.Write(ref _sources, copy);
        Invalidated?.Invoke(this, EventArgs.Empty);
    }

    public void RecordFrame(RhiCommandEncoder2D encoder, in RhiFrameContext2D context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var sources = Volatile.Read(ref _sources);
        for (var i = 0; i < sources.Length; i++) sources[i].RecordFrame(encoder, context);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (var source in _sources) source.Invalidated -= OnInvalidated;
        _sources = Array.Empty<IRhiFrameSource2D>();
        Invalidated = null;
    }

    private void OnInvalidated(object? sender, EventArgs e) => Invalidated?.Invoke(this, EventArgs.Empty);
}
