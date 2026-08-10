using System.Numerics;

namespace Avalonia2D.Scene.Cameras;

public sealed class Camera2D
{
    private readonly object _gate = new();
    private Vector2 _position;
    private float _rotation;
    private float _zoom = 1f;
    private Vector2 _virtualResolution = new(1280f, 720f);
    private CameraScalingMode2D _scalingMode = CameraScalingMode2D.Fit;
    private CameraOrigin2D _origin = CameraOrigin2D.Center;
    private bool _pixelSnapping = true;
    private long _version = 1;

    public event EventHandler? Changed;

    public long Version
    {
        get { lock (_gate) return _version; }
    }

    public Vector2 Position
    {
        get { lock (_gate) return _position; }
        set
        {
            RequireFinite(value, nameof(value));
            bool changed;
            lock (_gate)
            {
                changed = _position != value;
                if (changed)
                {
                    _position = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public float Rotation
    {
        get { lock (_gate) return _rotation; }
        set
        {
            if (!float.IsFinite(value)) throw new ArgumentOutOfRangeException(nameof(value));
            bool changed;
            lock (_gate)
            {
                changed = _rotation != value;
                if (changed)
                {
                    _rotation = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public float Zoom
    {
        get { lock (_gate) return _zoom; }
        set
        {
            if (!float.IsFinite(value) || value <= 0f || value > 100000f)
                throw new ArgumentOutOfRangeException(nameof(value), "Zoom must be finite and in the range (0, 100000].");
            bool changed;
            lock (_gate)
            {
                changed = _zoom != value;
                if (changed)
                {
                    _zoom = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public Vector2 VirtualResolution
    {
        get { lock (_gate) return _virtualResolution; }
        set
        {
            RequirePositiveFinite(value, nameof(value));
            bool changed;
            lock (_gate)
            {
                changed = _virtualResolution != value;
                if (changed)
                {
                    _virtualResolution = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public CameraScalingMode2D ScalingMode
    {
        get { lock (_gate) return _scalingMode; }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            bool changed;
            lock (_gate)
            {
                changed = _scalingMode != value;
                if (changed)
                {
                    _scalingMode = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public CameraOrigin2D Origin
    {
        get { lock (_gate) return _origin; }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            bool changed;
            lock (_gate)
            {
                changed = _origin != value;
                if (changed)
                {
                    _origin = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool PixelSnapping
    {
        get { lock (_gate) return _pixelSnapping; }
        set
        {
            bool changed;
            lock (_gate)
            {
                changed = _pixelSnapping != value;
                if (changed)
                {
                    _pixelSnapping = value;
                    _version++;
                }
            }
            if (changed) Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public CameraSnapshot2D CaptureSnapshot()
    {
        lock (_gate)
        {
            return new CameraSnapshot2D(
                _position,
                _rotation,
                _zoom,
                _virtualResolution,
                _scalingMode,
                _origin,
                _pixelSnapping,
                _version);
        }
    }

    public CameraView2D CreateView(Vector2 logicalViewportSize, float deviceScale = 1f)
        => CaptureSnapshot().CreateView(logicalViewportSize, deviceScale);

    public void Pan(Vector2 worldDelta)
    {
        RequireFinite(worldDelta, nameof(worldDelta));
        if (worldDelta == Vector2.Zero) return;
        lock (_gate)
        {
            _position += worldDelta;
            _version++;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ZoomBy(float factor, float minimumZoom = 0.01f, float maximumZoom = 1000f)
    {
        if (!float.IsFinite(factor) || factor <= 0f) throw new ArgumentOutOfRangeException(nameof(factor));
        ValidateZoomRange(minimumZoom, maximumZoom);
        bool changed;
        lock (_gate)
        {
            var next = global::System.Math.Clamp(_zoom * factor, minimumZoom, maximumZoom);
            changed = next != _zoom;
            if (changed)
            {
                _zoom = next;
                _version++;
            }
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ZoomAtLogicalPoint(
        Vector2 logicalPoint,
        Vector2 logicalViewportSize,
        float factor,
        float deviceScale = 1f,
        float minimumZoom = 0.01f,
        float maximumZoom = 1000f)
    {
        RequireFinite(logicalPoint, nameof(logicalPoint));
        RequirePositiveFinite(logicalViewportSize, nameof(logicalViewportSize));
        if (!float.IsFinite(deviceScale) || deviceScale <= 0f || deviceScale > 16f) throw new ArgumentOutOfRangeException(nameof(deviceScale));
        if (!float.IsFinite(factor) || factor <= 0f) throw new ArgumentOutOfRangeException(nameof(factor));
        ValidateZoomRange(minimumZoom, maximumZoom);

        bool changed;
        lock (_gate)
        {
            var nextZoom = global::System.Math.Clamp(_zoom * factor, minimumZoom, maximumZoom);
            changed = nextZoom != _zoom;
            if (!changed) return;

            var before = new CameraSnapshot2D(_position, _rotation, _zoom, _virtualResolution, _scalingMode, _origin, _pixelSnapping, _version);
            var anchorWorld = before.CreateView(logicalViewportSize, deviceScale).LogicalToWorldPoint(logicalPoint);
            var after = before with { Zoom = nextZoom };
            var worldAfterZoom = after.CreateView(logicalViewportSize, deviceScale).LogicalToWorldPoint(logicalPoint);
            _position += anchorWorld - worldAfterZoom;
            _zoom = nextZoom;
            _version++;
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void ResetView(Vector2 position = default, float zoom = 1f, float rotation = 0f)
    {
        RequireFinite(position, nameof(position));
        if (!float.IsFinite(zoom) || zoom <= 0f || zoom > 100000f) throw new ArgumentOutOfRangeException(nameof(zoom));
        if (!float.IsFinite(rotation)) throw new ArgumentOutOfRangeException(nameof(rotation));
        bool changed;
        lock (_gate)
        {
            changed = _position != position || _zoom != zoom || _rotation != rotation;
            if (changed)
            {
                _position = position;
                _zoom = zoom;
                _rotation = rotation;
                _version++;
            }
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    private static void ValidateZoomRange(float minimumZoom, float maximumZoom)
    {
        if (!float.IsFinite(minimumZoom) || !float.IsFinite(maximumZoom) || minimumZoom <= 0f || maximumZoom < minimumZoom || maximumZoom > 100000f)
            throw new ArgumentOutOfRangeException(nameof(minimumZoom), "Zoom range must be finite, positive and ordered.");
    }

    private static void RequireFinite(Vector2 value, string parameter)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(parameter);
    }

    private static void RequirePositiveFinite(Vector2 value, string parameter)
    {
        RequireFinite(value, parameter);
        if (value.X <= 0f || value.Y <= 0f) throw new ArgumentOutOfRangeException(parameter);
    }
}
