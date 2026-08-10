namespace Avalonia2D.Graphics.Rhi;

public sealed class RhiDynamicBuffer2D : IDisposable
{
    private readonly RhiResourceRegistry2D _resources;
    private readonly int _framesInFlight;
    private readonly int _bytesPerFrame;
    private int _frameSlot;
    private int _cursor;
    private bool _frameBegun;
    private bool _disposed;

    public RhiDynamicBuffer2D(
        RhiResourceRegistry2D resources,
        int bytesPerFrame,
        RhiBufferUsage2D usage,
        int framesInFlight = 3,
        int frameAlignment = 256,
        string? label = null)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        if (bytesPerFrame <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerFrame));
        if (framesInFlight < 2 || framesInFlight > 8) throw new ArgumentOutOfRangeException(nameof(framesInFlight));
        if (frameAlignment <= 0 || (frameAlignment & (frameAlignment - 1)) != 0)
            throw new ArgumentOutOfRangeException(nameof(frameAlignment), "Frame alignment must be a positive power of two.");
        if ((usage & (RhiBufferUsage2D.Vertex | RhiBufferUsage2D.Index | RhiBufferUsage2D.Uniform)) == 0)
            throw new ArgumentException("A dynamic buffer must be usable as a vertex, index or uniform buffer.", nameof(usage));
        _bytesPerFrame = Align(bytesPerFrame, frameAlignment);
        _framesInFlight = framesInFlight;
        Buffer = resources.CreateBuffer(new RhiBufferDescriptor2D(
            checked(_bytesPerFrame * framesInFlight),
            usage | RhiBufferUsage2D.Dynamic | RhiBufferUsage2D.CopyDestination,
            label ?? "dynamic-ring"));
    }

    public RhiResourceHandle2D Buffer { get; }
    public int CapacityPerFrame => _bytesPerFrame;
    public int FramesInFlight => _framesInFlight;

    public void BeginFrame(long frameNumber)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frameNumber < 0) throw new ArgumentOutOfRangeException(nameof(frameNumber));
        _frameSlot = (int)(frameNumber % _framesInFlight);
        _cursor = 0;
        _frameBegun = true;
    }

    public RhiBufferSlice2D Write(ReadOnlySpan<byte> data, int alignment = 16)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_frameBegun) throw new InvalidOperationException("BeginFrame must be called before writing a dynamic buffer.");
        if (data.IsEmpty) throw new ArgumentException("Dynamic-buffer write cannot be empty.", nameof(data));
        if (alignment <= 0 || (alignment & (alignment - 1)) != 0) throw new ArgumentOutOfRangeException(nameof(alignment), "Alignment must be a positive power of two.");
        var localOffset = Align(_cursor, alignment);
        if (data.Length > _bytesPerFrame || localOffset > _bytesPerFrame - data.Length)
            throw new InvalidOperationException($"Dynamic buffer frame capacity exceeded: requested {data.Length} bytes with {_bytesPerFrame - localOffset} bytes remaining.");
        var absoluteOffset = checked(_frameSlot * _bytesPerFrame + localOffset);
        _resources.WriteBuffer(Buffer, absoluteOffset, data);
        _cursor = checked(localOffset + data.Length);
        return new RhiBufferSlice2D(Buffer, absoluteOffset, data.Length);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_resources.IsAlive(Buffer)) _resources.Destroy(Buffer);
    }

    private static int Align(int value, int alignment) => checked((value + alignment - 1) & -alignment);
}
