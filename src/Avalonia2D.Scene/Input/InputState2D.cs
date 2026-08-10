using System.Numerics;

namespace Avalonia2D.Scene.Input;

public sealed class InputState2D
{
    private readonly object _gate = new();
    private readonly PointerSlot[] _pointers = new PointerSlot[PointerSetSnapshot2D.Capacity];
    private int _pointerCount;
    private int _primaryPointerId;
    private ulong _keysDown;
    private ulong _keysPressed;
    private ulong _keysReleased;
    private long _sequence;
    private InputSnapshot2D _current;

    public InputSnapshot2D Current { get { lock (_gate) return _current; } }
    public int PointerCount { get { lock (_gate) return _pointerCount; } }

    public void SetPointer(int pointerId, Vector2 logicalPosition, Vector2 pixelPosition, PointerButtons2D buttons, float wheelDelta, bool isInside, PointerDeviceKind2D deviceKind = PointerDeviceKind2D.Mouse)
    {
        RequireFinite(logicalPosition, nameof(logicalPosition));
        RequireFinite(pixelPosition, nameof(pixelPosition));
        if (!float.IsFinite(wheelDelta)) throw new ArgumentOutOfRangeException(nameof(wheelDelta));
        if (!Enum.IsDefined(deviceKind)) throw new ArgumentOutOfRangeException(nameof(deviceKind));
        lock (_gate)
        {
            var index = FindPointer(pointerId);
            if (index < 0)
            {
                if (_pointerCount == _pointers.Length) throw new InvalidOperationException($"InputState2D supports at most {_pointers.Length} concurrent pointers.");
                index = _pointerCount++;
                _pointers[index] = new PointerSlot(pointerId);
                if (_pointerCount == 1 || deviceKind == PointerDeviceKind2D.Mouse) _primaryPointerId = pointerId;
            }
            ref var slot = ref _pointers[index];
            var previous = slot.Snapshot;
            var pressed = buttons & ~previous.Buttons;
            var released = previous.Buttons & ~buttons;
            var eventDelta = previous.PointerId == pointerId ? logicalPosition - previous.LogicalPosition : Vector2.Zero;
            slot.Snapshot = new PointerSnapshot2D(pointerId, logicalPosition, pixelPosition, previous.LogicalDelta + eventDelta,
                buttons, previous.Pressed | pressed, previous.Released | released, previous.WheelDelta + wheelDelta, isInside, deviceKind);
            // Mouse remains resident so hover can continue across frames. Touch/pen IDs
            // are session-like on several platforms and may never emit an Exited event
            // after release, so retire them after publishing the release edge as well.
            slot.RemoveAfterPublish = deviceKind != PointerDeviceKind2D.Mouse
                && buttons == PointerButtons2D.None
                && (!isInside || previous.Buttons != PointerButtons2D.None);
        }
    }

    public bool TryGetPointer(int pointerId, out PointerSnapshot2D pointer)
    {
        lock (_gate)
        {
            var index = FindPointer(pointerId);
            if (index >= 0) { pointer = _pointers[index].Snapshot; return true; }
            pointer = default;
            return false;
        }
    }

    public int CopyPointersTo(Span<PointerSnapshot2D> destination)
    {
        lock (_gate)
        {
            var count = global::System.Math.Min(destination.Length, _pointerCount);
            for (var i = 0; i < count; i++) destination[i] = _pointers[i].Snapshot;
            return count;
        }
    }

    public void SetKey(InputKey2D key, bool isDown)
    {
        var index = (int)key;
        if (index == 0) return;
        if (index is < 0 or >= 64) throw new ArgumentOutOfRangeException(nameof(key));
        var bit = 1UL << index;
        lock (_gate)
        {
            var wasDown = (_keysDown & bit) != 0;
            if (wasDown == isDown) return;
            if (isDown) { _keysDown |= bit; _keysPressed |= bit; }
            else { _keysDown &= ~bit; _keysReleased |= bit; }
        }
    }

    public InputSnapshot2D Publish(long timestamp)
    {
        lock (_gate)
        {
            var set = CapturePointerSet();
            var primary = set.TryGet(_primaryPointerId, out var selected) ? selected : set.Count > 0 ? set[0] : default;
            _current = new InputSnapshot2D(++_sequence, timestamp, primary, set, _keysDown, _keysPressed, _keysReleased);
            _keysPressed = 0;
            _keysReleased = 0;
            for (var i = _pointerCount - 1; i >= 0; i--)
            {
                ref var slot = ref _pointers[i];
                slot.Snapshot = slot.Snapshot with { LogicalDelta = Vector2.Zero, Pressed = PointerButtons2D.None, Released = PointerButtons2D.None, WheelDelta = 0f };
                if (!slot.RemoveAfterPublish) continue;
                _pointers[i] = _pointers[_pointerCount - 1];
                _pointers[_pointerCount - 1] = default;
                _pointerCount--;
            }
            return _current;
        }
    }

    public void Reset()
    {
        lock (_gate)
        {
            _keysDown = _keysPressed = _keysReleased = 0;
            Array.Clear(_pointers);
            _pointerCount = 0;
            _primaryPointerId = 0;
            _current = default;
        }
    }

    private PointerSetSnapshot2D CapturePointerSet()
    {
        return new PointerSetSnapshot2D(
            _pointerCount,
            _pointerCount > 0 ? _pointers[0].Snapshot : default,
            _pointerCount > 1 ? _pointers[1].Snapshot : default,
            _pointerCount > 2 ? _pointers[2].Snapshot : default,
            _pointerCount > 3 ? _pointers[3].Snapshot : default,
            _pointerCount > 4 ? _pointers[4].Snapshot : default,
            _pointerCount > 5 ? _pointers[5].Snapshot : default,
            _pointerCount > 6 ? _pointers[6].Snapshot : default,
            _pointerCount > 7 ? _pointers[7].Snapshot : default);
    }

    private int FindPointer(int pointerId)
    {
        for (var i = 0; i < _pointerCount; i++) if (_pointers[i].PointerId == pointerId) return i;
        return -1;
    }

    private static void RequireFinite(Vector2 value, string parameter)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y)) throw new ArgumentOutOfRangeException(parameter);
    }

    private struct PointerSlot
    {
        public PointerSlot(int pointerId) { Snapshot = new PointerSnapshot2D(pointerId, default, default, default, default, default, default, 0f, false); RemoveAfterPublish = false; }
        public PointerSnapshot2D Snapshot;
        public bool RemoveAfterPublish;
        public int PointerId => Snapshot.PointerId;
    }
}
