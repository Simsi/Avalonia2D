using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Backends.OpenGL;

internal sealed class OpenGlSurfacePresenter2D : OpenGlControlBase, IRenderSurfacePresenter2D, IRenderSurfacePresenterDiagnostics2D
{
    private readonly Action _requestRenderOnUiThread;
    private RenderSurface2D? _surface;
    private OpenGlRhiDevice2D? _device;
    private bool _disposed;
    private bool _initialized;
    private bool _rendering;
    private int _contextGeneration;
    private int _renderRequestScheduled;
    private long _requestCount;
    private long _frameCount;
    private long _faultCount;
    private Exception? _lastFault;
    private bool _fatalFaultPublished;

    public OpenGlSurfacePresenter2D()
    {
        _requestRenderOnUiThread = RequestRenderOnUiThread;
        Focusable = false;
        ClipToBounds = true;
    }

    public event EventHandler<FrameRenderedEventArgs2D>? FrameRendered;
    public event EventHandler<RenderSurfacePresenterFaultedEventArgs2D>? Faulted;
    public BackendKind2D Kind => BackendKind2D.OpenGlDesktop;
    public Control View => this;
    public RhiDeviceCapabilities2D? Capabilities => _device?.Capabilities;

    public RenderSurface2D Surface
    {
        get => _surface ?? throw new InvalidOperationException("A render surface must be assigned before rendering.");
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _surface = value ?? throw new ArgumentNullException(nameof(value));
            RequestRender();
        }
    }

    public void RequestRender()
    {
        if (_disposed) return;
        Interlocked.Increment(ref _requestCount);
        if (Dispatcher.UIThread.CheckAccess())
        {
            RequestNextFrameRendering();
            return;
        }
        if (Interlocked.CompareExchange(ref _renderRequestScheduled, 1, 0) == 0)
            Dispatcher.UIThread.Post(_requestRenderOnUiThread, DispatcherPriority.Render);
    }

    private void RequestRenderOnUiThread()
    {
        Volatile.Write(ref _renderRequestScheduled, 0);
        if (!_disposed) RequestNextFrameRendering();
    }

    public PresenterSnapshot2D CaptureSnapshot()
        => new(Kind, TopLevel.GetTopLevel(this) is not null, _initialized, _disposed, _rendering,
            Interlocked.Read(ref _requestCount), Interlocked.Read(ref _frameCount), Interlocked.Read(ref _faultCount),
            $"contextGeneration={_contextGeneration}; rhi={_device is not null}; bounds={Bounds.Width:0.##}x{Bounds.Height:0.##}",
            _lastFault?.GetType().FullName, _lastFault?.Message);

    public void ResetFaultState()
    {
        _fatalFaultPublished = false;
        _lastFault = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _surface = null;
        FrameRendered = null;
        Faulted = null;
        EngineLog2D.Information("OpenGL", "Presenter disposed.");
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        base.OnOpenGlInit(gl);
        try
        {
            _contextGeneration++;
            _device = new OpenGlRhiDevice2D(gl);
            _surface?.Resources.UpdateDeviceCapabilities(_device.Capabilities);
            _initialized = true;
            ResetFaultState();
            EngineLog2D.Information("OpenGL", $"Context and raster-RHI initialized; generation={_contextGeneration}.");
        }
        catch (Exception exception)
        {
            PublishFault(exception, "OpenGL raster-RHI initialization failed.");
            throw;
        }
    }

    protected override void OnOpenGlRender(GlInterface gl, int framebuffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _rendering = true;
        var start = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            var surface = Surface;
            var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d;
            var width = Math.Max(1, (int)Math.Ceiling(Bounds.Width * scaling));
            var height = Math.Max(1, (int)Math.Ceiling(Bounds.Height * scaling));
            var nextFrame = Interlocked.Read(ref _frameCount) + 1;
            var phaseStart = Stopwatch.GetTimestamp();
            var commandBuffer = surface.RecordFrame(width, height, nextFrame, _contextGeneration);
            var recordMilliseconds = ElapsedMilliseconds(phaseStart);

            phaseStart = Stopwatch.GetTimestamp();
            var submission = (_device ?? throw new InvalidOperationException("OpenGL RHI device is not initialized."))
                .Submit(surface.Resources, commandBuffer, framebuffer, width, height);
            var submitMilliseconds = ElapsedMilliseconds(phaseStart);

            var frame = Interlocked.Increment(ref _frameCount);
            var milliseconds = ElapsedMilliseconds(start);
            var managedAllocatedBytes = Math.Max(0L, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            PublishFrame(new FrameRenderedEventArgs2D(new RenderFrameStatistics2D(
                frame, Kind, width, height, milliseconds, recordMilliseconds, submitMilliseconds, surface.Version, _contextGeneration, submission.Statistics, managedAllocatedBytes)));
        }
        catch (Exception exception)
        {
            PublishFault(exception, "OpenGL raster-RHI frame failed.");
            throw;
        }
        finally
        {
            _rendering = false;
        }
    }

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        _device?.Dispose();
        _device = null;
        _initialized = false;
        EngineLog2D.Information("OpenGL", $"Context deinitialized; generation={_contextGeneration}.");
        base.OnOpenGlDeinit(gl);
    }

    protected override void OnOpenGlLost()
    {
        _device?.Abandon();
        _device = null;
        _initialized = false;
        EngineLog2D.Warning("OpenGL", "Graphics context lost; RHI resources will be recreated from the registry. No software fallback will be used.");
        base.OnOpenGlLost();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) RequestRender();
    }

    private void PublishFrame(FrameRenderedEventArgs2D frame)
    {
        try { FrameRendered?.Invoke(this, frame); }
        catch (Exception exception) { EngineLog2D.Error("OpenGL.Events", "FrameRendered subscriber failed.", exception); }
    }

    private void PublishFault(Exception exception, string message)
    {
        if (_fatalFaultPublished) return;
        _fatalFaultPublished = true;
        _lastFault = exception;
        Interlocked.Increment(ref _faultCount);
        EngineLog2D.Critical("OpenGL", message, exception);
        try { Faulted?.Invoke(this, new RenderSurfacePresenterFaultedEventArgs2D(exception, CaptureSnapshot())); }
        catch (Exception subscriberException) { EngineLog2D.Error("OpenGL", "Fault subscriber failed.", subscriberException); }
    }
}
