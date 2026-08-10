using Avalonia2D.Scene.Cameras;
using Avalonia2D.Scene.Input;
using Avalonia2D.Scene.World;

namespace Avalonia2D.Scene;

public readonly record struct SceneFixedUpdateEventArgs2D(
    double DeltaSeconds,
    long StepNumber,
    InputSnapshot2D Input);

public delegate void SceneFixedUpdateEventHandler2D(object? sender, SceneFixedUpdateEventArgs2D e);

public readonly record struct SceneStepResult2D(
    long StepNumber,
    WorldCommandFlushResult2D Commands,
    bool SnapshotPublished,
    long ChangeVersion);

public struct SceneSnapshotLease2D : IDisposable
{
    private WorldSnapshotLease2D? _world;

    internal SceneSnapshotLease2D(WorldSnapshotLease2D world, Camera2D cameraSource, CameraSnapshot2D camera, long stepNumber, InputSnapshot2D input)
    {
        _world = world;
        CameraSource = cameraSource;
        Camera = camera;
        StepNumber = stepNumber;
        Input = input;
    }

    public WorldSnapshotLease2D World => _world ?? throw new ObjectDisposedException(nameof(SceneSnapshotLease2D));
    /// <summary>
    /// Camera object whose state produced <see cref="Camera"/>. The identity is captured under the
    /// same scene publication lock, allowing multi-view renderers to distinguish the published
    /// primary camera from independent cameras without racing a primary-camera replacement.
    /// </summary>
    public Camera2D CameraSource { get; }
    public CameraSnapshot2D Camera { get; }
    public long StepNumber { get; }
    public InputSnapshot2D Input { get; }

    public void Dispose()
    {
        if (!_world.HasValue) return;
        var world = _world.Value;
        world.Dispose();
        _world = null;
    }
}

public sealed class Scene2D : IDisposable
{
    private readonly object _stateGate = new();
    private bool _disposed;
    private long _stepNumber;
    private CameraSnapshot2D _publishedCamera;
    private InputSnapshot2D _publishedInput = InputSnapshot2D.Empty;
    private long _publishedStepNumber;
    private int _isStepping;
    private Camera2D _camera;

    public Scene2D(int initialNodeCapacity = 128)
    {
        World = new World2D(initialNodeCapacity);
        _camera = new Camera2D();
        _publishedCamera = _camera.CaptureSnapshot();
    }

    public event SceneFixedUpdateEventHandler2D? FixedUpdating;
    public event SceneFixedUpdateEventHandler2D? FixedUpdated;
    /// <summary>Raised after a changed camera snapshot has been atomically published for rendering.</summary>
    public event EventHandler? CameraPublished;

    public World2D World { get; }
    public Camera2D Camera => Volatile.Read(ref _camera);
    public Node2D Root => World.RootNode;
    public long StepNumber => Interlocked.Read(ref _stepNumber);

    public SceneStepResult2D Step(double deltaSeconds, InputSnapshot2D input = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!double.IsFinite(deltaSeconds) || deltaSeconds <= 0d || deltaSeconds > 1d)
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "Delta must be finite and in the range (0, 1].");
        if (Interlocked.Exchange(ref _isStepping, 1) != 0)
            throw new InvalidOperationException("Scene2D.Step cannot be called recursively or concurrently.");
        try
        {
            var commands = World.FlushCommands();
            var step = Interlocked.Increment(ref _stepNumber);
            var args = new SceneFixedUpdateEventArgs2D(deltaSeconds, step, input);
            FixedUpdating?.Invoke(this, args);
            bool published;
            bool cameraPublished;
            lock (_stateGate)
            {
                published = World.PublishSnapshot();
                var camera = Volatile.Read(ref _camera).CaptureSnapshot();
                cameraPublished = camera.Version != _publishedCamera.Version;
                // Camera/input/step publication is independent from World2D buffer availability.
                // Rendering can therefore observe camera-only fixed updates even when a world
                // publication is temporarily blocked by immutable snapshot leases.
                _publishedCamera = camera;
                _publishedInput = input;
                _publishedStepNumber = step;
            }
            FixedUpdated?.Invoke(this, args);
            if (cameraPublished) CameraPublished?.Invoke(this, EventArgs.Empty);
            return new SceneStepResult2D(step, commands, published, World.ChangeVersion);
        }
        finally
        {
            Volatile.Write(ref _isStepping, 0);
        }
    }

    /// <summary>Replaces the camera published as the primary scene camera without rebuilding world state.</summary>
    public void SetPrimaryCamera(Camera2D camera)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(camera);
        CameraSnapshot2D snapshot;
        lock (_stateGate)
        {
            Volatile.Write(ref _camera, camera);
            snapshot = camera.CaptureSnapshot();
            _publishedCamera = snapshot;
        }
        CameraPublished?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Captures the immutable camera state last published to render consumers. Direct Camera2D
    /// mutations remain simulation-side until the next Scene2D.Step publication, preventing a
    /// renderer from observing half-authored camera state between fixed updates.
    /// </summary>
    public CameraSnapshot2D CapturePublishedCamera()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_stateGate) return _publishedCamera;
    }

    public SceneSnapshotLease2D AcquireSnapshot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_stateGate)
        {
            return new SceneSnapshotLease2D(World.AcquireSnapshot(), _camera, _publishedCamera, _publishedStepNumber, _publishedInput);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        FixedUpdating = null;
        FixedUpdated = null;
        CameraPublished = null;
        World.Dispose();
    }
}
