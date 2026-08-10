using System.Diagnostics;
using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Timing;

namespace Avalonia2D.Core.Hosting;

public enum SimulationExecutionMode2D : byte
{
    Automatic = 0,
    Cooperative = 1,
    DedicatedThread = 2
}

public readonly record struct BrowserSimulationThreadCapabilities2D(
    bool WasmThreadsEnabled,
    bool CrossOriginIsolated,
    bool SharedArrayBufferAvailable)
{
    public bool IsSupported => WasmThreadsEnabled && CrossOriginIsolated && SharedArrayBufferAvailable;
}

/// <summary>
/// Browser worker capability contract. Browser hosts must explicitly publish the environment probe before
/// requesting DedicatedThread; the engine never silently falls back to cooperative simulation.
/// </summary>
public static class SimulationThreadCapabilities2D
{
    private const int ConfiguredBit = 1 << 0;
    private const int WasmThreadsBit = 1 << 1;
    private const int CrossOriginIsolatedBit = 1 << 2;
    private const int SharedArrayBufferBit = 1 << 3;
    private static int s_browserMask;

    public static bool BrowserWorkerConfigured => (Volatile.Read(ref s_browserMask) & ConfiguredBit) != 0;

    public static BrowserSimulationThreadCapabilities2D Browser
    {
        get
        {
            var mask = Volatile.Read(ref s_browserMask);
            return new BrowserSimulationThreadCapabilities2D(
                (mask & WasmThreadsBit) != 0,
                (mask & CrossOriginIsolatedBit) != 0,
                (mask & SharedArrayBufferBit) != 0);
        }
    }

    public static void ConfigureBrowserWorker(BrowserSimulationThreadCapabilities2D capabilities)
    {
        var mask = ConfiguredBit;
        if (capabilities.WasmThreadsEnabled) mask |= WasmThreadsBit;
        if (capabilities.CrossOriginIsolated) mask |= CrossOriginIsolatedBit;
        if (capabilities.SharedArrayBufferAvailable) mask |= SharedArrayBufferBit;
        Volatile.Write(ref s_browserMask, mask);
    }
}

public readonly record struct SimulationHostSnapshot2D(
    SimulationExecutionMode2D ConfiguredMode,
    SimulationExecutionMode2D ResolvedMode,
    bool IsRunning,
    bool WorkerAlive,
    int WorkerThreadId,
    long StepNumber,
    long AdvanceCount,
    long FaultCount,
    long LastAdvanceTimestamp,
    long LastFaultTimestamp,
    string? LastFaultType,
    string? LastFaultMessage,
    double LastStepMilliseconds,
    long LastStepManagedAllocatedBytes,
    long ManagedAllocatedBytesTotal,
    double TotalStepMilliseconds);

public sealed class SimulationFaultedEventArgs2D : EventArgs
{
    public SimulationFaultedEventArgs2D(Exception exception, SimulationHostSnapshot2D snapshot)
    {
        Exception = exception ?? throw new ArgumentNullException(nameof(exception));
        Snapshot = snapshot;
    }

    public Exception Exception { get; }
    public SimulationHostSnapshot2D Snapshot { get; }
}

/// <summary>
/// Fixed-step simulation host. Desktop Automatic mode executes fixed updates on one dedicated
/// worker; browser Automatic mode is cooperative and must be advanced by the host UI loop.
/// </summary>
public sealed class SimulationHost2D : IDisposable
{
    private const int WorkerShutdownTimeoutMilliseconds = 1000;
    private readonly object _settingsGate = new();
    private AutoResetEvent? _wake;
    private readonly FixedStepAccumulator2D _accumulator;
    private readonly Action<double> _fixedStepCallback;
    private readonly IEngineClock2D _clock;
    private Thread? _thread;
    private volatile bool _disposed;
    private volatile bool _running;
    private volatile bool _stopWorker;
    private SimulationExecutionMode2D _mode;
    private SimulationExecutionMode2D _resolvedMode;
    private double _fixedUpdatesPerSecond = 60d;
    private int _maximumCatchUpSteps = 4;
    private double _timeScale = 1d;
    private bool _isPaused;
    private long _stepNumber;
    private long _advanceCount;
    private long _faultCount;
    private long _lastAdvanceTimestamp;
    private long _lastFaultTimestamp;
    private long _lastStepStopwatchTicks;
    private long _lastStepManagedAllocatedBytes;
    private long _managedAllocatedBytesTotal;
    private long _totalStepStopwatchTicks;
    private Exception? _lastFault;
    private int _advanceState;
    private int _executionEndingState;

    public SimulationHost2D(IEngineClock2D? clock = null, SimulationExecutionMode2D mode = SimulationExecutionMode2D.Automatic)
    {
        _clock = clock ?? StopwatchEngineClock2D.Shared;
        _wake = OperatingSystem.IsBrowser() ? null : new AutoResetEvent(false);
        _accumulator = new FixedStepAccumulator2D(_clock);
        _fixedStepCallback = OnFixedStep;
        SetModeCore(mode, allowRunning: false);
    }

    public event FixedUpdateEventHandler2D? FixedUpdate;
    public event EventHandler<SimulationFaultedEventArgs2D>? Faulted;
    /// <summary>
    /// Raised exactly once on the execution thread when a started execution is ending.
    /// Mutable simulation subsystems can release thread ownership here before a later restart.
    /// </summary>
    public event EventHandler? ExecutionEnding;

    public bool IsRunning => _running && !_disposed;
    public bool UsesDedicatedThread => Volatile.Read(ref _thread) is not null;
    public bool RequiresHostAdvance => IsRunning && !UsesDedicatedThread;
    public int WorkerThreadId => Volatile.Read(ref _thread)?.ManagedThreadId ?? 0;
    public long StepNumber => Interlocked.Read(ref _stepNumber);
    public double LastStepMilliseconds => Volatile.Read(ref _lastStepStopwatchTicks) * 1000d / Stopwatch.Frequency;
    public long LastStepManagedAllocatedBytes => Math.Max(0L, Volatile.Read(ref _lastStepManagedAllocatedBytes));
    public long ManagedAllocatedBytesTotal => Math.Max(0L, Interlocked.Read(ref _managedAllocatedBytesTotal));
    public double TotalStepMilliseconds => Math.Max(0L, Interlocked.Read(ref _totalStepStopwatchTicks)) * 1000d / Stopwatch.Frequency;
    public SimulationExecutionMode2D Mode => _mode;
    public SimulationExecutionMode2D ResolvedMode => _resolvedMode;

    public double FixedUpdatesPerSecond
    {
        get { lock (_settingsGate) return _fixedUpdatesPerSecond; }
        set
        {
            if (!double.IsFinite(value) || value <= 0d || value > 1000d)
                throw new ArgumentOutOfRangeException(nameof(value), "FixedUpdatesPerSecond must be finite and in the range (0, 1000].");
            lock (_settingsGate) _fixedUpdatesPerSecond = value;
            WakeWorker();
        }
    }

    public int MaximumCatchUpSteps
    {
        get { lock (_settingsGate) return _maximumCatchUpSteps; }
        set
        {
            if (value < 1 || value > 64)
                throw new ArgumentOutOfRangeException(nameof(value), "MaximumCatchUpSteps must be in the range [1, 64].");
            lock (_settingsGate) _maximumCatchUpSteps = value;
        }
    }

    public double TimeScale
    {
        get { lock (_settingsGate) return _timeScale; }
        set
        {
            if (!double.IsFinite(value) || value < 0d || value > 100d)
                throw new ArgumentOutOfRangeException(nameof(value), "TimeScale must be finite and in the range [0, 100].");
            lock (_settingsGate) _timeScale = value;
        }
    }

    public bool IsPaused
    {
        get { lock (_settingsGate) return _isPaused; }
        set
        {
            lock (_settingsGate) _isPaused = value;
            WakeWorker();
        }
    }

    public void SetMode(SimulationExecutionMode2D mode)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running) throw new InvalidOperationException("Stop the simulation host before changing execution mode.");
        if (Volatile.Read(ref _thread)?.IsAlive == true)
            throw new InvalidOperationException("The previous simulation worker is still shutting down; execution mode cannot change until it exits.");
        SetModeCore(mode, allowRunning: false);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_running) return;

        var previousWorker = Volatile.Read(ref _thread);
        if (previousWorker is not null)
        {
            if (previousWorker.IsAlive)
                throw new InvalidOperationException("The previous simulation worker is still shutting down. Starting a second worker would violate single-writer ownership.");
            Interlocked.CompareExchange(ref _thread, null, previousWorker);
        }

        _resolvedMode = Resolve(_mode);
        ApplySettings();
        _accumulator.Reset();
        _stopWorker = false;
        Volatile.Write(ref _executionEndingState, 0);
        _running = true;
        _lastFault = null;

        if (_resolvedMode == SimulationExecutionMode2D.DedicatedThread)
        {
            _wake ??= new AutoResetEvent(false);
            var worker = new Thread(WorkerMain)
            {
                IsBackground = true,
                Name = "Avalonia2D Simulation"
            };
            Volatile.Write(ref _thread, worker);
            worker.Start();
            EngineLog2D.Information("Simulation", $"Dedicated fixed-step worker started; thread={worker.ManagedThreadId}; fixedHz={FixedUpdatesPerSecond:0.###}.");
        }
        else
        {
            EngineLog2D.Information("Simulation", $"Cooperative fixed-step host started; thread={Environment.CurrentManagedThreadId}; fixedHz={FixedUpdatesPerSecond:0.###}.");
        }
    }

    public void Stop()
    {
        if (_disposed || !_running) return;
        _running = false;
        var worker = Volatile.Read(ref _thread);
        if (worker is not null)
        {
            _stopWorker = true;
            WakeWorker();
            if (ReferenceEquals(Thread.CurrentThread, worker))
            {
                EngineLog2D.Information("Simulation", $"Fixed-step host stop requested from its worker at step {StepNumber}; worker will exit after the current callback.");
                return;
            }
            if (!worker.Join(WorkerShutdownTimeoutMilliseconds))
            {
                var exception = new TimeoutException($"Simulation worker did not stop within {WorkerShutdownTimeoutMilliseconds} ms. A FixedUpdate subscriber is blocked or running too long.");
                RecordFault(exception, "Bounded simulation shutdown timed out; the UI thread was not blocked indefinitely.");
                EngineLog2D.Critical("Simulation", "Dedicated simulation worker shutdown timed out.", exception);
                return;
            }
            Interlocked.CompareExchange(ref _thread, null, worker);
            _stopWorker = false;
        }
        else
        {
            NotifyExecutionEnding();
        }
        EngineLog2D.Information("Simulation", $"Fixed-step host stopped at step {StepNumber}.");
    }

    /// <summary>Advances cooperative mode. Dedicated mode ignores host advances.</summary>
    public int Advance()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_running || UsesDedicatedThread) return 0;
        return AdvanceCore(rethrowFault: true);
    }

    public SimulationHostSnapshot2D CaptureSnapshot()
    {
        var worker = Volatile.Read(ref _thread);
        Exception? fault;
        lock (_settingsGate) fault = _lastFault;
        return new SimulationHostSnapshot2D(
            _mode,
            _resolvedMode,
            IsRunning,
            worker?.IsAlive == true,
            worker?.ManagedThreadId ?? 0,
            StepNumber,
            Interlocked.Read(ref _advanceCount),
            Interlocked.Read(ref _faultCount),
            Volatile.Read(ref _lastAdvanceTimestamp),
            Volatile.Read(ref _lastFaultTimestamp),
            fault?.GetType().FullName,
            fault?.Message,
            LastStepMilliseconds,
            LastStepManagedAllocatedBytes,
            ManagedAllocatedBytesTotal,
            TotalStepMilliseconds);
    }

    private void WorkerMain()
    {
        EngineLog2D.Information("Simulation", $"Simulation worker entered loop; thread={Environment.CurrentManagedThreadId}.");
        try
        {
            while (!_stopWorker && !_disposed)
            {
                AdvanceCore(rethrowFault: false);
                if (_stopWorker || _disposed) break;
                (_wake ?? throw new InvalidOperationException("Dedicated simulation worker has no wake event.")).WaitOne(ComputeWorkerWaitMilliseconds());
            }
        }
        catch (Exception exception)
        {
            RecordFault(exception, "Dedicated simulation worker terminated unexpectedly.");
        }
        finally
        {
            NotifyExecutionEnding();
            Interlocked.CompareExchange(ref _thread, null, Thread.CurrentThread);
            if (_disposed)
            {
                _wake?.Dispose();
                ExecutionEnding = null;
            }
            EngineLog2D.Information("Simulation", $"Simulation worker exited; thread={Environment.CurrentManagedThreadId}; step={StepNumber}.");
        }
    }

    private int AdvanceCore(bool rethrowFault)
    {
        if (Interlocked.Exchange(ref _advanceState, 1) != 0)
            return 0;
        try
        {
            ApplySettings();
            Interlocked.Increment(ref _advanceCount);
            Volatile.Write(ref _lastAdvanceTimestamp, _clock.Timestamp);
            return _accumulator.Advance(_fixedStepCallback);
        }
        catch (Exception exception)
        {
            RecordFault(exception, UsesDedicatedThread
                ? "Dedicated fixed-step simulation faulted."
                : "Cooperative fixed-step simulation faulted.");
            _running = false;
            _stopWorker = true;
            if (!UsesDedicatedThread) NotifyExecutionEnding();
            if (rethrowFault) throw;
            return 0;
        }
        finally
        {
            Volatile.Write(ref _advanceState, 0);
        }
    }

    private void ApplySettings()
    {
        lock (_settingsGate)
        {
            _accumulator.FixedStepSeconds = 1d / _fixedUpdatesPerSecond;
            _accumulator.MaximumCatchUpSteps = _maximumCatchUpSteps;
            _accumulator.TimeScale = _timeScale;
            _accumulator.IsPaused = _isPaused;
        }
    }

    private int ComputeWorkerWaitMilliseconds()
    {
        double hz;
        lock (_settingsGate) hz = _fixedUpdatesPerSecond;
        return Math.Clamp((int)Math.Ceiling(500d / hz), 1, 8);
    }

    private void OnFixedStep(double deltaSeconds)
    {
        var start = Stopwatch.GetTimestamp();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        try
        {
            var step = Interlocked.Increment(ref _stepNumber);
            FixedUpdate?.Invoke(this, new FixedUpdateEventArgs2D(deltaSeconds, step));
        }
        finally
        {
            var allocated = Math.Max(0L, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
            Volatile.Write(ref _lastStepManagedAllocatedBytes, allocated);
            Interlocked.Add(ref _managedAllocatedBytesTotal, allocated);
            var elapsedTicks = Stopwatch.GetTimestamp() - start;
            Volatile.Write(ref _lastStepStopwatchTicks, elapsedTicks);
            Interlocked.Add(ref _totalStepStopwatchTicks, elapsedTicks);
        }
    }

    private void RecordFault(Exception exception, string message)
    {
        lock (_settingsGate) _lastFault = exception;
        Interlocked.Increment(ref _faultCount);
        Volatile.Write(ref _lastFaultTimestamp, _clock.Timestamp);
        EngineLog2D.Critical("Simulation", message, exception);
        try { Faulted?.Invoke(this, new SimulationFaultedEventArgs2D(exception, CaptureSnapshot())); }
        catch (Exception subscriberException)
        {
            EngineLog2D.Error("Simulation", "Simulation Faulted subscriber failed.", subscriberException);
        }
    }


    private void NotifyExecutionEnding()
    {
        if (Interlocked.Exchange(ref _executionEndingState, 1) != 0) return;
        var handlers = ExecutionEnding;
        if (handlers is null) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
        {
            try { handler(this, EventArgs.Empty); }
            catch (Exception exception)
            {
                EngineLog2D.Error("Simulation", "Simulation ExecutionEnding subscriber failed.", exception);
            }
        }
    }

    private bool WakeWorker()
    {
        var worker = Volatile.Read(ref _thread);
        if (_disposed || worker is null || !worker.IsAlive) return false;
        try { _wake?.Set(); return _wake is not null; }
        catch (ObjectDisposedException) { return false; }
    }

    private void SetModeCore(SimulationExecutionMode2D mode, bool allowRunning)
    {
        if (!Enum.IsDefined(typeof(SimulationExecutionMode2D), mode)) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!allowRunning && _running) throw new InvalidOperationException("Execution mode cannot change while running.");
        _mode = mode;
        _resolvedMode = Resolve(mode);
    }

    private static SimulationExecutionMode2D Resolve(SimulationExecutionMode2D mode)
    {
        if (OperatingSystem.IsBrowser())
        {
            if (mode == SimulationExecutionMode2D.Automatic) return SimulationExecutionMode2D.Cooperative;
            if (mode == SimulationExecutionMode2D.DedicatedThread)
            {
                var capabilities = SimulationThreadCapabilities2D.Browser;
                if (!SimulationThreadCapabilities2D.BrowserWorkerConfigured || !capabilities.IsSupported)
                    throw new PlatformNotSupportedException(
                        "Browser DedicatedThread simulation requires an explicit host capability probe confirming thread-enabled WebAssembly, cross-origin isolation, and SharedArrayBuffer. No cooperative fallback is performed.");
            }
            return mode;
        }
        return mode == SimulationExecutionMode2D.Automatic ? SimulationExecutionMode2D.DedicatedThread : mode;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Stop();
        _disposed = true;
        if (Volatile.Read(ref _thread) is null) _wake?.Dispose();
        else EngineLog2D.Warning("Simulation", "Wait handle retained because a timed-out background simulation worker may still exit later.");
        FixedUpdate = null;
        Faulted = null;
        if (Volatile.Read(ref _thread) is null) ExecutionEnding = null;
    }
}
