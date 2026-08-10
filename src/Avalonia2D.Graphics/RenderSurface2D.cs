using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Graphics;

public sealed class RenderSurface2D : IDisposable
{
    private readonly object _gate = new();
    private ColorRgba2D _clearColor = new(0.035f, 0.055f, 0.09f, 1f);
    private IRhiFrameSource2D? _frameSource;
    private readonly RhiCommandEncoder2D _encoder;
    private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
    private RhiCommandRecordingStatistics2D _lastRecordingStatistics;
    private long _version;
    private bool _disposed;

    public RenderSurface2D()
    {
        Resources = new RhiResourceRegistry2D();
        _encoder = new RhiCommandEncoder2D(Resources);
        Resources.Changed += OnResourcesChanged;
    }

    public event EventHandler? Changed;

    public RhiResourceRegistry2D Resources { get; }
    public long Version => Interlocked.Read(ref _version);
    public RhiCommandRecordingStatistics2D LastRecordingStatistics => _lastRecordingStatistics;

    public ColorRgba2D ClearColor
    {
        get { lock (_gate) return _clearColor; }
        set
        {
            ThrowIfDisposed();
            value = value.Clamped();
            lock (_gate)
            {
                if (_clearColor == value) return;
                _clearColor = value;
                Interlocked.Increment(ref _version);
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public IRhiFrameSource2D? FrameSource
    {
        get { lock (_gate) return _frameSource; }
        set
        {
            ThrowIfDisposed();
            IRhiFrameSource2D? previous;
            lock (_gate)
            {
                if (ReferenceEquals(_frameSource, value)) return;
                previous = _frameSource;
                _frameSource = value;
                Interlocked.Increment(ref _version);
            }
            if (previous is not null) previous.Invalidated -= OnFrameSourceInvalidated;
            if (value is not null) value.Invalidated += OnFrameSourceInvalidated;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public RenderSurfaceSnapshot2D CaptureSnapshot()
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            return new RenderSurfaceSnapshot2D(_clearColor, Version, _frameSource);
        }
    }

    internal RhiCommandBuffer2D RecordFrame(int pixelWidth, int pixelHeight, long frameNumber, int contextGeneration)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) throw new ArgumentOutOfRangeException(nameof(pixelWidth));
        var snapshot = CaptureSnapshot();
        _encoder.Reset();
        var trackAllocations = EngineDiagnostics2D.TrackManagedFrameAllocations;
        var allocatedBefore = trackAllocations ? GC.GetAllocatedBytesForCurrentThread() : 0L;
        var context = new RhiFrameContext2D(pixelWidth, pixelHeight, frameNumber, contextGeneration, snapshot.Version, snapshot.ClearColor, _clock.Elapsed.TotalSeconds);
        // Resource writes performed while the frame source records this very frame are consumed by
        // the same submission. They must not recursively invalidate the surface and schedule another
        // frame per WriteBuffer/WriteTextureRegion call.
        using var resourceTransaction = Resources.BeginFrameTransaction();
        Resources.NotifyContextGeneration(contextGeneration);
        if (snapshot.FrameSource is null)
        {
            using var pass = _encoder.BeginRenderPass(new RhiRenderPassDescriptor2D(
                clearColor: snapshot.ClearColor,
                label: "surface-clear"));
        }
        else
        {
            snapshot.FrameSource.RecordFrame(_encoder, context);
        }
        var commandBuffer = _encoder.Finish();
        var allocatedAfter = trackAllocations ? GC.GetAllocatedBytesForCurrentThread() : allocatedBefore;
        _lastRecordingStatistics = new RhiCommandRecordingStatistics2D(
            commandBuffer.CommandCount,
            commandBuffer.DrawCallCount,
            commandBuffer.RenderPassCount,
            _encoder.CommandCapacity,
            _encoder.ReferenceCapacity,
            Math.Max(0, allocatedAfter - allocatedBefore));
        return commandBuffer;
    }

    public void Dispose()
    {
        IRhiFrameSource2D? source;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            source = _frameSource;
            _frameSource = null;
        }
        if (source is not null) source.Invalidated -= OnFrameSourceInvalidated;
        Resources.Changed -= OnResourcesChanged;
        Resources.Dispose();
        Changed = null;
    }

    private void OnFrameSourceInvalidated(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Interlocked.Increment(ref _version);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void OnResourcesChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        Interlocked.Increment(ref _version);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}

public readonly record struct RenderSurfaceSnapshot2D(ColorRgba2D ClearColor, long Version, IRhiFrameSource2D? FrameSource);
