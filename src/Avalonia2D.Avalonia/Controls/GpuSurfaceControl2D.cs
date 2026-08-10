using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia2D.Avalonia.Hosting;
using Avalonia2D.Avalonia.Scheduling;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Hosting;
using Avalonia2D.Graphics;
using Avalonia2D.Scene.Input;
using System.Numerics;

namespace Avalonia2D.Avalonia.Controls;

public sealed class GpuSurfaceControl2D : Border, IDisposable
{
    public static readonly StyledProperty<Color> ClearColorProperty =
        AvaloniaProperty.Register<GpuSurfaceControl2D, Color>(nameof(ClearColor), Color.FromArgb(255, 9, 14, 23));
    public static readonly StyledProperty<bool> ContinuousRenderingProperty =
        AvaloniaProperty.Register<GpuSurfaceControl2D, bool>(nameof(ContinuousRendering), true);
    public static readonly StyledProperty<double> TargetFramesPerSecondProperty =
        AvaloniaProperty.Register<GpuSurfaceControl2D, double>(nameof(TargetFramesPerSecond), 60d);
    public static readonly StyledProperty<bool> ShowDiagnosticsProperty =
        AvaloniaProperty.Register<GpuSurfaceControl2D, bool>(nameof(ShowDiagnostics), true);

    private readonly Grid _root;
    private readonly Border _diagnosticsHost;
    private readonly TextBlock _diagnosticsText;
    private readonly Border _faultHost;
    private readonly TextBlock _faultText;
    private readonly RenderSurfaceScheduler2D _scheduler = new();
    private int _animationFrameScheduled;
    private int _frameLoopGeneration;
    private Action<TimeSpan>? _animationFrameCallback;
    private IRenderSurfacePresenter2D? _presenter;
    private long _lastMetricsTimestamp;
    private int _metricsFrames;
    private double _metricsMilliseconds;
    private int _logicalViewportWidthBits = BitConverter.SingleToInt32Bits(1f);
    private int _logicalViewportHeightBits = BitConverter.SingleToInt32Bits(1f);
    private int _presenterGeneration;
    private bool _disposed;

    public GpuSurfaceControl2D()
    {
        Surface = new RenderSurface2D();
        Simulation = new SimulationHost2D();
        Input = new InputState2D();
        Focusable = true;
        Simulation.FixedUpdate += OnSimulationFixedUpdate;
        Simulation.Faulted += OnSimulationFaulted;
        Surface.Changed += OnSurfaceChanged;

        _root = new Grid { ClipToBounds = true };
        _diagnosticsText = new TextBlock
        {
            FontFamily = FontFamily.Parse("Consolas"),
            FontSize = 12,
            Foreground = Brushes.White,
            Text = "Avalonia2D: waiting for GPU presenter"
        };
        _diagnosticsHost = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0)),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 5),
            Margin = new Thickness(8),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Child = _diagnosticsText,
            IsHitTestVisible = false
        };
        _faultText = new TextBlock { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
        _faultHost = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(230, 130, 24, 24)),
            Padding = new Thickness(12),
            Margin = new Thickness(12),
            CornerRadius = new CornerRadius(6),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Bottom,
            Child = _faultText,
            IsVisible = false
        };
        _root.Children.Add(_diagnosticsHost);
        _root.Children.Add(_faultHost);
        Child = _root;

    }

    public event EventHandler<FrameRenderedEventArgs2D>? FrameRendered;
    public event EventHandler<GpuSurfaceRuntimeFaultedEventArgs2D>? RuntimeFaulted;
    public RenderSurface2D Surface { get; }
    public SimulationHost2D Simulation { get; }
    public InputState2D Input { get; }
    public InputSnapshot2D InputSnapshot => Input.Current;
    /// <summary>Thread-safe logical viewport size snapshot suitable for the dedicated simulation worker.</summary>
    public Vector2 LogicalViewportSize => new(
        Math.Max(1f, BitConverter.Int32BitsToSingle(Volatile.Read(ref _logicalViewportWidthBits))),
        Math.Max(1f, BitConverter.Int32BitsToSingle(Volatile.Read(ref _logicalViewportHeightBits))));

    public Color ClearColor
    {
        get => GetValue(ClearColorProperty);
        set => SetValue(ClearColorProperty, value);
    }

    public bool ContinuousRendering
    {
        get => GetValue(ContinuousRenderingProperty);
        set => SetValue(ContinuousRenderingProperty, value);
    }

    public double TargetFramesPerSecond
    {
        get => GetValue(TargetFramesPerSecondProperty);
        set => SetValue(TargetFramesPerSecondProperty, value);
    }

    public bool ShowDiagnostics
    {
        get => GetValue(ShowDiagnosticsProperty);
        set => SetValue(ShowDiagnosticsProperty, value);
    }

    public BackendKind2D? ActiveBackend => _presenter?.Kind;
    public int PresenterGeneration => Volatile.Read(ref _presenterGeneration);
    public Avalonia2D.Graphics.Rhi.RhiDeviceCapabilities2D? DeviceCapabilities => (_presenter as IRenderSurfacePresenterDiagnostics2D)?.Capabilities;
    public RenderFramePacingStatistics2D FramePacingStatistics => _scheduler.CaptureStatistics();
    public RenderFramePacingMode2D FramePacingMode
    {
        get => _scheduler.Mode;
        set => _scheduler.Mode = value;
    }
    public void ResetFramePacingStatistics() => _scheduler.ResetStatistics();

    public void RequestFrame() => _presenter?.RequestRender();

    /// <summary>
    /// Requests the strongest context-recovery test exposed by the active presenter. WebGL uses
    /// WEBGL_lose_context; desktop OpenGL recreates the Avalonia GL presenter/context as a controlled
    /// full-resource-rebuild test. No software renderer is activated.
    /// </summary>
    public bool RequestContextRecoveryTest()
    {
        if (_disposed || _presenter is null) return false;
        if (_presenter is IRenderSurfaceContextRecoveryTest2D contextTest && contextTest.RequestContextLossAndRestore())
            return true;
        if (_presenter.Kind != BackendKind2D.OpenGlDesktop || TopLevel.GetTopLevel(this) is null) return false;
        DestroyPresenter();
        EnsurePresenter();
        UpdateFrameLoopState();
        return _presenter is not null;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_disposed) return;
        EnsurePresenter();
        UpdateFrameLoopState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopFrameLoop();
        Simulation.Stop();
        Input.Reset();
        DestroyPresenter();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            var bounds = Bounds;
            Volatile.Write(ref _logicalViewportWidthBits, BitConverter.SingleToInt32Bits((float)Math.Max(1d, bounds.Width)));
            Volatile.Write(ref _logicalViewportHeightBits, BitConverter.SingleToInt32Bits((float)Math.Max(1d, bounds.Height)));
        }
        if (change.Property == ClearColorProperty)
        {
            Surface.ClearColor = ToRgba(ClearColor);
        }
        else if (change.Property == ContinuousRenderingProperty || change.Property == TargetFramesPerSecondProperty)
        {
            UpdateFrameLoopState();
        }
        else if (change.Property == ShowDiagnosticsProperty)
        {
            _diagnosticsHost.IsVisible = ShowDiagnostics;
        }
    }


    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        UpdatePointer(e, 0f, true);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdatePointer(e, 0f, false);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdatePointer(e, 0f, true);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        e.Pointer.Capture(this);
        UpdatePointer(e, 0f, true);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        UpdatePointer(e, 0f, true);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed && !point.Properties.IsRightButtonPressed && !point.Properties.IsMiddleButtonPressed && !point.Properties.IsXButton1Pressed && !point.Properties.IsXButton2Pressed)
            e.Pointer.Capture(null);
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        UpdatePointer(e, (float)e.Delta.Y, true);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        Input.SetKey(MapKey(e.Key), true);
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        Input.SetKey(MapKey(e.Key), false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopFrameLoop();
        Surface.Changed -= OnSurfaceChanged;
        Simulation.FixedUpdate -= OnSimulationFixedUpdate;
        Simulation.Faulted -= OnSimulationFaulted;
        Simulation.Dispose();
        DestroyPresenter();
        Surface.Dispose();
        FrameRendered = null;
        RuntimeFaulted = null;
    }

    private void EnsurePresenter()
    {
        if (_presenter is not null) return;
        try
        {
            Surface.ClearColor = ToRgba(ClearColor);
            var presenter = Engine2DPlatform.CreatePresenter();
            presenter.Surface = Surface;
            presenter.FrameRendered += OnFrameRendered;
            if (presenter is IRenderSurfacePresenterDiagnostics2D diagnostics)
                diagnostics.Faulted += OnPresenterFaulted;
            _root.Children.Insert(0, presenter.View);
            _presenter = presenter;
            Interlocked.Increment(ref _presenterGeneration);
            _faultHost.IsVisible = false;
            _scheduler.Reset();
            presenter.RequestRender();
            EngineLog2D.Information("Avalonia.Lifecycle", $"GPU surface attached with {presenter.Kind}.");
        }
        catch (Exception exception)
        {
            ShowFault("GPU presenter initialization failed", exception);
            EngineLog2D.Critical("Avalonia.Lifecycle", "GPU presenter initialization failed.", exception);
            PublishRuntimeFault(exception, "GPU presenter initialization failed");
        }
    }

    private void DestroyPresenter()
    {
        var presenter = _presenter;
        if (presenter is null) return;
        _presenter = null;
        presenter.FrameRendered -= OnFrameRendered;
        if (presenter is IRenderSurfacePresenterDiagnostics2D diagnostics)
            diagnostics.Faulted -= OnPresenterFaulted;
        _root.Children.Remove(presenter.View);
        presenter.Dispose();
        EngineLog2D.Information("Avalonia.Lifecycle", $"GPU surface detached from {presenter.Kind}.");
    }


    private void OnSimulationFixedUpdate(object? sender, FixedUpdateEventArgs2D e)
        => Input.Publish(System.Diagnostics.Stopwatch.GetTimestamp());

    private void UpdatePointer(PointerEventArgs e, float wheelDelta, bool isInside)
    {
        var point = e.GetCurrentPoint(this);
        var position = point.Position;
        var scale = (float)(TopLevel.GetTopLevel(this)?.RenderScaling ?? 1d);
        var properties = point.Properties;
        var buttons = PointerButtons2D.None;
        if (properties.IsLeftButtonPressed) buttons |= PointerButtons2D.Left;
        if (properties.IsRightButtonPressed) buttons |= PointerButtons2D.Right;
        if (properties.IsMiddleButtonPressed) buttons |= PointerButtons2D.Middle;
        if (properties.IsXButton1Pressed) buttons |= PointerButtons2D.X1;
        if (properties.IsXButton2Pressed) buttons |= PointerButtons2D.X2;
        Input.SetPointer(
            e.Pointer.Id,
            new Vector2((float)position.X, (float)position.Y),
            new Vector2((float)position.X * scale, (float)position.Y * scale),
            buttons,
            wheelDelta,
            isInside,
            MapPointerKind(e.Pointer.Type));
    }

    private static PointerDeviceKind2D MapPointerKind(PointerType type) => type switch
    {
        PointerType.Touch => PointerDeviceKind2D.Touch,
        PointerType.Pen => PointerDeviceKind2D.Pen,
        _ => PointerDeviceKind2D.Mouse
    };

    private static InputKey2D MapKey(Key key) => key switch
    {
        Key.A => InputKey2D.A, Key.B => InputKey2D.B, Key.C => InputKey2D.C, Key.D => InputKey2D.D,
        Key.E => InputKey2D.E, Key.F => InputKey2D.F, Key.G => InputKey2D.G, Key.H => InputKey2D.H,
        Key.I => InputKey2D.I, Key.J => InputKey2D.J, Key.K => InputKey2D.K, Key.L => InputKey2D.L,
        Key.M => InputKey2D.M, Key.N => InputKey2D.N, Key.O => InputKey2D.O, Key.P => InputKey2D.P,
        Key.Q => InputKey2D.Q, Key.R => InputKey2D.R, Key.S => InputKey2D.S, Key.T => InputKey2D.T,
        Key.U => InputKey2D.U, Key.V => InputKey2D.V, Key.W => InputKey2D.W, Key.X => InputKey2D.X,
        Key.Y => InputKey2D.Y, Key.Z => InputKey2D.Z,
        Key.D0 => InputKey2D.Digit0, Key.D1 => InputKey2D.Digit1, Key.D2 => InputKey2D.Digit2,
        Key.D3 => InputKey2D.Digit3, Key.D4 => InputKey2D.Digit4, Key.D5 => InputKey2D.Digit5,
        Key.D6 => InputKey2D.Digit6, Key.D7 => InputKey2D.Digit7, Key.D8 => InputKey2D.Digit8,
        Key.D9 => InputKey2D.Digit9,
        Key.Left => InputKey2D.Left, Key.Right => InputKey2D.Right, Key.Up => InputKey2D.Up, Key.Down => InputKey2D.Down,
        Key.Space => InputKey2D.Space, Key.Enter => InputKey2D.Enter, Key.Escape => InputKey2D.Escape,
        Key.Tab => InputKey2D.Tab, Key.Back => InputKey2D.Backspace,
        Key.LeftShift => InputKey2D.LeftShift, Key.RightShift => InputKey2D.RightShift,
        Key.LeftCtrl => InputKey2D.LeftControl, Key.RightCtrl => InputKey2D.RightControl,
        Key.LeftAlt => InputKey2D.LeftAlt, Key.RightAlt => InputKey2D.RightAlt,
        Key.Home => InputKey2D.Home, Key.End => InputKey2D.End, Key.PageUp => InputKey2D.PageUp,
        Key.PageDown => InputKey2D.PageDown, Key.Insert => InputKey2D.Insert, Key.Delete => InputKey2D.Delete,
        _ => InputKey2D.Unknown
    };

    private void OnAnimationFrame(TimeSpan timestamp, int generation, Action<TimeSpan> callback)
    {
        if (generation != Volatile.Read(ref _frameLoopGeneration) || !ReferenceEquals(callback, _animationFrameCallback)) return;
        Volatile.Write(ref _animationFrameScheduled, 0);
        if (_disposed || !ContinuousRendering || _presenter is null || TopLevel.GetTopLevel(this) is null) return;
        if (Simulation.RequiresHostAdvance) Simulation.Advance();
        _scheduler.TargetFramesPerSecond = ValidateFps(TargetFramesPerSecond);
        if (_scheduler.ShouldRequestFrame()) _presenter.RequestRender();
        ScheduleNextAnimationFrame(callback, generation);
    }

    private void EnsureFrameLoopCallback()
    {
        if (_animationFrameCallback is not null) return;
        var generation = Interlocked.Increment(ref _frameLoopGeneration);
        Action<TimeSpan>? callback = null;
        callback = timestamp => OnAnimationFrame(timestamp, generation, callback!);
        _animationFrameCallback = callback;
    }

    private void ScheduleNextAnimationFrame(Action<TimeSpan>? callback = null, int generation = 0)
    {
        if (_disposed || !ContinuousRendering || _presenter is null) return;
        EnsureFrameLoopCallback();
        callback ??= _animationFrameCallback;
        generation = generation == 0 ? Volatile.Read(ref _frameLoopGeneration) : generation;
        if (callback is null || generation != Volatile.Read(ref _frameLoopGeneration) || !ReferenceEquals(callback, _animationFrameCallback)) return;
        if (Interlocked.CompareExchange(ref _animationFrameScheduled, 1, 0) != 0) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
        {
            Volatile.Write(ref _animationFrameScheduled, 0);
            return;
        }
        topLevel.RequestAnimationFrame(callback);
    }

    private void StopFrameLoop()
    {
        Interlocked.Increment(ref _frameLoopGeneration);
        _animationFrameCallback = null;
        Volatile.Write(ref _animationFrameScheduled, 0);
    }

    private void UpdateFrameLoopState()
    {
        _diagnosticsHost.IsVisible = ShowDiagnostics;
        if (_disposed || TopLevel.GetTopLevel(this) is null || !ContinuousRendering || _presenter is null)
        {
            StopFrameLoop();
            Simulation.Stop();
            return;
        }
        _scheduler.TargetFramesPerSecond = ValidateFps(TargetFramesPerSecond);
        _scheduler.Reset();
        if (!Simulation.IsRunning)
        {
            try
            {
                Simulation.Start();
            }
            catch (Exception exception)
            {
                StopFrameLoop();
                EngineLog2D.Critical("Simulation", "Simulation host could not be started safely.", exception);
                ShowFault("Simulation start failed", exception);
                PublishRuntimeFault(exception, "Simulation start failed");
                return;
            }
        }
        ScheduleNextAnimationFrame();
    }

    private void OnSurfaceChanged(object? sender, EventArgs e) => _presenter?.RequestRender();

    private void OnFrameRendered(object? sender, FrameRenderedEventArgs2D e)
    {
        _scheduler.NotifyPresented();
        _metricsFrames++;
        _metricsMilliseconds += e.Statistics.BackendMilliseconds;
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_lastMetricsTimestamp == 0) _lastMetricsTimestamp = now;
        var elapsed = (now - _lastMetricsTimestamp) / (double)System.Diagnostics.Stopwatch.Frequency;
        if (elapsed >= 0.5)
        {
            var fps = _metricsFrames / elapsed;
            var average = _metricsFrames == 0 ? 0d : _metricsMilliseconds / _metricsFrames;
            var rhi = e.Statistics.Rhi;
            var gpu = rhi.GpuMilliseconds >= 0d ? $"{rhi.GpuMilliseconds:0.000} ms GPU" : "GPU timer n/a";
            var recording = Surface.LastRecordingStatistics;
            var simulation = Simulation.CaptureSnapshot();
            var simulationLabel = simulation.ResolvedMode == SimulationExecutionMode2D.DedicatedThread
                ? $"worker #{simulation.WorkerThreadId}"
                : "host thread";
            var pacing = _scheduler.CaptureStatistics();
            var transport = rhi.TransportBytes > 0
                ? $"  transport {rhi.TransportBytes / 1024d:0.0} KiB ({rhi.TransportBuildMilliseconds:0.000}/{rhi.TransportExecuteMilliseconds:0.000} ms) cacheReuse={rhi.TransportCommandStreamReuseCount}"
                : string.Empty;
            _diagnosticsText.Text = $"{e.Statistics.Backend}\n{e.Statistics.PixelWidth}×{e.Statistics.PixelHeight}\n{fps:0.0} FPS  {average:0.000} ms frame CPU  {gpu}\nrecord {e.Statistics.RecordMilliseconds:0.000} ms  submit {e.Statistics.SubmitMilliseconds:0.000} ms\nRHI Δ {rhi.RegistryDeltaMilliseconds:0.000}  prep {rhi.BackendPrepareMilliseconds:0.000}  exec {rhi.BackendExecuteMilliseconds:0.000} ms\n{rhi.DrawCallCount} draws  {rhi.PipelineBindCount} pipelines  {rhi.BindGroupBindCount} binds  {rhi.CommandCount} cmds  {rhi.UploadedBytes / 1024d:0.0} KiB{transport}\nrecord alloc {recording.ManagedAllocatedBytes / 1024d:0.00} KiB  cmd cap {recording.CommandCapacity}\nsim {simulation.ResolvedMode} ({simulationLabel})  {simulation.LastStepMilliseconds:0.000} ms  {simulation.LastStepManagedAllocatedBytes / 1024d:0.00} KiB alloc  step {simulation.StepNumber}\nframe {e.Statistics.FrameNumber}  ctx {e.Statistics.ContextGeneration}  fence {rhi.CompletedFence.Value}/{rhi.SubmittedFence.Value}  skipped {pacing.SkippedDeadlines}  jitter {pacing.AveragePresentationJitterMilliseconds:0.000} ms";
            _metricsFrames = 0;
            _metricsMilliseconds = 0d;
            _lastMetricsTimestamp = now;
        }
        _faultHost.IsVisible = false;
        try { FrameRendered?.Invoke(this, e); }
        catch (Exception exception) { EngineLog2D.Error("Avalonia.Events", "FrameRendered subscriber failed.", exception); }
    }

    private void OnSimulationFaulted(object? sender, SimulationFaultedEventArgs2D e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_disposed) return;
            ShowFault("Simulation worker failed", e.Exception);
            PublishRuntimeFault(e.Exception, "Simulation worker failed");
        });
    }

    private void OnPresenterFaulted(object? sender, RenderSurfacePresenterFaultedEventArgs2D e)
    {
        ShowFault($"{e.Snapshot.Backend} presenter fault", e.Exception);
        PublishRuntimeFault(e.Exception, $"{e.Snapshot.Backend} presenter fault");
    }

    private void PublishRuntimeFault(Exception exception, string source)
    {
        try { RuntimeFaulted?.Invoke(this, new GpuSurfaceRuntimeFaultedEventArgs2D(exception, source)); }
        catch (Exception subscriberException) { EngineLog2D.Error("Avalonia.Events", "RuntimeFaulted subscriber failed.", subscriberException); }
    }

    private void ShowFault(string title, Exception exception)
    {
        _faultText.Text = $"{title}\n{exception.GetType().Name}: {exception.Message}\nNo CPU rendering fallback was activated.";
        _faultHost.IsVisible = true;
    }

    private static double ValidateFps(double value)
    {
        if (!double.IsFinite(value) || value <= 0d || value > 1000d)
            throw new ArgumentOutOfRangeException(nameof(TargetFramesPerSecond), "TargetFramesPerSecond must be finite and in the range (0, 1000].");
        return value;
    }

    private static ColorRgba2D ToRgba(Color color)
        => new(color.R / 255f, color.G / 255f, color.B / 255f, color.A / 255f);
}


public sealed class GpuSurfaceRuntimeFaultedEventArgs2D : EventArgs
{
    public GpuSurfaceRuntimeFaultedEventArgs2D(Exception exception, string source)
    {
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
        Source = string.IsNullOrWhiteSpace(source) ? "Unknown" : source;
    }

    public Exception Exception { get; }
    public string Source { get; }
}
