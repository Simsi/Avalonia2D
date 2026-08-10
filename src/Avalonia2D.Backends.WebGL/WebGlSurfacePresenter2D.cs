using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Graphics;
using Avalonia2D.Graphics.Rhi;

namespace Avalonia2D.Backends.WebGL;

internal sealed class WebGlSurfacePresenter2D : Control, IRenderSurfacePresenter2D, IRenderSurfacePresenterDiagnostics2D, IRenderSurfaceContextRecoveryTest2D
{
    private readonly Action _applyInvalidation;
    private RenderSurface2D? _surface;
    private WebGlRhiDevice2D? _device;
    private bool _attached;
    private bool _initializing;
    private bool _moduleReady;
    private bool _renderPending;
    private int _invalidateScheduled;
    private bool _rendering;
    private bool _disposed;
    private int _hostId = -1;
    private int _pixelWidth;
    private int _pixelHeight;
    private int _contextGeneration;
    private long _requestCount;
    private long _frameCount;
    private long _faultCount;
    private Exception? _lastFault;
    private bool _fatalFaultPublished;
    private double _lastX = double.NaN, _lastY = double.NaN, _lastWidth = double.NaN, _lastHeight = double.NaN;
    private bool _lastVisible;
    private double _pendingCpuMilliseconds;
    private double _pendingRecordMilliseconds;
    private double _pendingSubmitMilliseconds;
    private long _pendingManagedAllocatedBytes;
    private RhiSubmissionStatistics2D _pendingSubmissionStatistics = RhiSubmissionStatistics2D.Empty;

    public WebGlSurfacePresenter2D()
    {
        _applyInvalidation = ApplyInvalidation;
        Focusable = false;
        ClipToBounds = true;
        LayoutUpdated += OnLayoutUpdated;
    }

    public event EventHandler<FrameRenderedEventArgs2D>? FrameRendered;
    public event EventHandler<RenderSurfacePresenterFaultedEventArgs2D>? Faulted;
    public BackendKind2D Kind => BackendKind2D.WebGl2Browser;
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
        Volatile.Write(ref _renderPending, true);
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyRenderRequestOnUiThread();
            return;
        }
        ScheduleInvalidation();
    }

    private void ApplyRenderRequestOnUiThread()
    {
        if (_disposed) return;
        if (_attached && !_moduleReady && !_initializing) _ = EnsureHostAsync();
        if (!_rendering) InvalidateVisual();
        else ScheduleInvalidation();
    }

    public PresenterSnapshot2D CaptureSnapshot()
        => new(Kind, _attached, _moduleReady && _hostId >= 0 && _device is not null, _disposed, _rendering,
            Interlocked.Read(ref _requestCount), Interlocked.Read(ref _frameCount), Interlocked.Read(ref _faultCount),
            $"host={_hostId}; rhi={_device is not null}; ready={_moduleReady}; pixel={_pixelWidth}x{_pixelHeight}; bounds={Bounds.Width:0.##}x{Bounds.Height:0.##}",
            _lastFault?.GetType().FullName, _lastFault?.Message);

    public void ResetFaultState()
    {
        _fatalFaultPublished = false;
        _lastFault = null;
    }

    public bool RequestContextLossAndRestore()
    {
        if (_disposed || !_moduleReady || _hostId < 0 || _device is null) return false;
        return WebGlInterop2D.RequestContextLossAndRestore(_hostId);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_disposed) return;
        _attached = true;
        EngineLog2D.Information("WebGL.Lifecycle", "Presenter attached.");
        _ = EnsureHostAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        DestroyHost();
        EngineLog2D.Information("WebGL.Lifecycle", "Presenter detached.");
        base.OnDetachedFromVisualTree(e);
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        if (!_attached || !_moduleReady || _hostId < 0 || _device is null) return;
        _rendering = true;
        try
        {
            UpdateHostRect();
            if (!_renderPending || _pixelWidth <= 0 || _pixelHeight <= 0) return;
            _renderPending = false;
            RenderRhiFrame();
        }
        catch (Exception exception)
        {
            PublishFault(exception, "WebGL2 raster-RHI presentation callback failed.");
        }
        finally { _rendering = false; }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty || change.Property == IsVisibleProperty) RequestRender();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        LayoutUpdated -= OnLayoutUpdated;
        DestroyHost();
        _surface = null;
        FrameRendered = null;
        Faulted = null;
    }

    private async Task EnsureHostAsync()
    {
        if (_disposed || !_attached || _initializing || _moduleReady) return;
        _initializing = true;
        try
        {
            await WebGlInterop2D.EnsureImportedAsync();
            if (_disposed || !_attached) return;
            _hostId = WebGlInterop2D.CreateHost();
            _device = new WebGlRhiDevice2D(_hostId);
            _surface?.Resources.UpdateDeviceCapabilities(_device.Capabilities);
            _moduleReady = true;
            _contextGeneration = 1;
            ResetFaultState();
            UpdateHostRect(force: true);
            _renderPending = false;
            RequestRender();
            EngineLog2D.Information("WebGL", $"WebGL2 host and raster-RHI initialized; host={_hostId}; generation={_contextGeneration}.");
        }
        catch (Exception exception)
        {
            PublishFault(exception, "WebGL2 raster-RHI backend initialization failed.");
            DestroyHost();
        }
        finally { _initializing = false; }
    }

    private void RenderRhiFrame()
    {
        if (_hostId < 0 || _device is null || _pixelWidth <= 0 || _pixelHeight <= 0) return;
        if (WebGlInterop2D.ConsumeContextResetFlag(_hostId))
        {
            _contextGeneration++;
            ResetPendingSubmissionTelemetry();
            _device.ResetAfterContextRestore();
            EngineLog2D.Warning("WebGL", $"Context restored; generation={_contextGeneration}. The next packet contains a full GPU resource snapshot.");
        }

        var start = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var surface = Surface;
        var nextFrame = Interlocked.Read(ref _frameCount) + 1;
        var phaseStart = Stopwatch.GetTimestamp();
        var commandBuffer = surface.RecordFrame(_pixelWidth, _pixelHeight, nextFrame, _contextGeneration);
        var recordMilliseconds = ElapsedMilliseconds(phaseStart);

        phaseStart = Stopwatch.GetTimestamp();
        var outcome = _device.Submit(surface.Resources, commandBuffer);
        var submitMilliseconds = ElapsedMilliseconds(phaseStart);
        var milliseconds = ElapsedMilliseconds(start);
        var managedAllocatedBytes = Math.Max(0L, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
        if (!outcome.Presented)
        {
            _pendingCpuMilliseconds += milliseconds;
            _pendingRecordMilliseconds += recordMilliseconds;
            _pendingSubmitMilliseconds += submitMilliseconds;
            _pendingManagedAllocatedBytes = checked(_pendingManagedAllocatedBytes + managedAllocatedBytes);
            _pendingSubmissionStatistics = MergeSubmissionStatistics(_pendingSubmissionStatistics, outcome.Statistics, preserveLatestGpuTimer: false);
            _renderPending = true;
            return;
        }

        var frame = Interlocked.Increment(ref _frameCount);
        var combinedStatistics = MergeSubmissionStatistics(_pendingSubmissionStatistics, outcome.Statistics, preserveLatestGpuTimer: true);
        var combinedCpuMilliseconds = _pendingCpuMilliseconds + milliseconds;
        var combinedRecordMilliseconds = _pendingRecordMilliseconds + recordMilliseconds;
        var combinedSubmitMilliseconds = _pendingSubmitMilliseconds + submitMilliseconds;
        var combinedManagedAllocatedBytes = checked(_pendingManagedAllocatedBytes + managedAllocatedBytes);
        ResetPendingSubmissionTelemetry();
        PublishFrame(new FrameRenderedEventArgs2D(new RenderFrameStatistics2D(
            frame, Kind, _pixelWidth, _pixelHeight, combinedCpuMilliseconds, combinedRecordMilliseconds, combinedSubmitMilliseconds, surface.Version, _contextGeneration, combinedStatistics, combinedManagedAllocatedBytes)));
    }


    private static RhiSubmissionStatistics2D MergeSubmissionStatistics(
        in RhiSubmissionStatistics2D carried,
        in RhiSubmissionStatistics2D current,
        bool preserveLatestGpuTimer)
    {
        if (carried.CommandCount == 0 && carried.ResourceChangeCount == 0 && carried.TransportBytes == 0) return current;
        return new RhiSubmissionStatistics2D(
            checked(carried.CommandCount + current.CommandCount),
            checked(carried.RenderPassCount + current.RenderPassCount),
            checked(carried.DrawCallCount + current.DrawCallCount),
            checked(carried.ResourceChangeCount + current.ResourceChangeCount),
            checked(carried.UploadedBytes + current.UploadedBytes),
            current.SubmittedFence.IsValid ? current.SubmittedFence : carried.SubmittedFence,
            current.CompletedFence.IsValid ? current.CompletedFence : carried.CompletedFence,
            carried.RegistryDeltaMilliseconds + current.RegistryDeltaMilliseconds,
            carried.BackendPrepareMilliseconds + current.BackendPrepareMilliseconds,
            carried.BackendExecuteMilliseconds + current.BackendExecuteMilliseconds,
            preserveLatestGpuTimer ? current.GpuMilliseconds : -1d,
            checked(carried.TransportBytes + current.TransportBytes),
            carried.TransportBuildMilliseconds + current.TransportBuildMilliseconds,
            carried.TransportExecuteMilliseconds + current.TransportExecuteMilliseconds,
            checked(carried.PipelineBindCount + current.PipelineBindCount),
            checked(carried.BindGroupBindCount + current.BindGroupBindCount),
            checked(carried.TransportCommandStreamReuseCount + current.TransportCommandStreamReuseCount));
    }

    private void ResetPendingSubmissionTelemetry()
    {
        _pendingCpuMilliseconds = 0d;
        _pendingRecordMilliseconds = 0d;
        _pendingSubmitMilliseconds = 0d;
        _pendingManagedAllocatedBytes = 0;
        _pendingSubmissionStatistics = RhiSubmissionStatistics2D.Empty;
    }

    private static double ElapsedMilliseconds(long startTimestamp)
        => (Stopwatch.GetTimestamp() - startTimestamp) * 1000d / Stopwatch.Frequency;

    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_disposed && _moduleReady && _hostId >= 0) UpdateHostRect();
    }

    private void UpdateHostRect(bool force = false)
    {
        if (_hostId < 0) return;
        var root = this.GetVisualRoot() as Visual;
        var origin = root is null ? null : this.TranslatePoint(new Point(0, 0), root);
        var x = origin?.X ?? 0d;
        var y = origin?.Y ?? 0d;
        var width = Bounds.Width;
        var height = Bounds.Height;
        var visible = IsVisible && width > 0 && height > 0;
        if (!force && visible == _lastVisible && NearlyEqual(x, _lastX) && NearlyEqual(y, _lastY) && NearlyEqual(width, _lastWidth) && NearlyEqual(height, _lastHeight)) return;

        var packedSize = WebGlInterop2D.UpdateHost(_hostId, x, y, width, height, visible);
        if (packedSize > 0)
        {
            var packed = checked((long)packedSize);
            _pixelWidth = checked((int)(packed / 65536L));
            _pixelHeight = checked((int)(packed % 65536L));
        }
        else
        {
            _pixelWidth = 0;
            _pixelHeight = 0;
        }
        _lastX = x; _lastY = y; _lastWidth = width; _lastHeight = height; _lastVisible = visible;
    }

    private void ScheduleInvalidation()
    {
        if (_disposed || Interlocked.CompareExchange(ref _invalidateScheduled, 1, 0) != 0) return;
        Dispatcher.UIThread.Post(_applyInvalidation, DispatcherPriority.Render);
    }

    private void ApplyInvalidation()
    {
        Volatile.Write(ref _invalidateScheduled, 0);
        ApplyRenderRequestOnUiThread();
    }

    private void DestroyHost()
    {
        _moduleReady = false;
        _renderPending = false;
        _pixelWidth = 0;
        _pixelHeight = 0;
        _device?.Dispose();
        _device = null;
        ResetPendingSubmissionTelemetry();
        if (_hostId >= 0)
        {
            try { WebGlInterop2D.DestroyHost(_hostId); }
            catch (Exception exception) { EngineLog2D.Error("WebGL", "Host destruction failed.", exception); }
            _hostId = -1;
        }
    }

    private void PublishFrame(FrameRenderedEventArgs2D frame)
    {
        try { FrameRendered?.Invoke(this, frame); }
        catch (Exception exception) { EngineLog2D.Error("WebGL.Events", "FrameRendered subscriber failed.", exception); }
    }

    private void PublishFault(Exception exception, string message)
    {
        if (_fatalFaultPublished) return;
        _fatalFaultPublished = true;
        _lastFault = exception;
        Interlocked.Increment(ref _faultCount);
        EngineLog2D.Critical("WebGL", message, exception);
        try { Faulted?.Invoke(this, new RenderSurfacePresenterFaultedEventArgs2D(exception, CaptureSnapshot())); }
        catch (Exception subscriberException) { EngineLog2D.Error("WebGL", "Fault subscriber failed.", subscriberException); }
        DestroyHost();
    }

    private static bool NearlyEqual(double a, double b) => Math.Abs(a - b) <= 0.25d;
}
