using System.Numerics;

namespace Avalonia2D.Scene.Input;

[Flags]
public enum PointerButtons2D : byte
{
    None = 0,
    Left = 1 << 0,
    Right = 1 << 1,
    Middle = 1 << 2,
    X1 = 1 << 3,
    X2 = 1 << 4
}

public enum PointerDeviceKind2D : byte
{
    Mouse = 1,
    Touch = 2,
    Pen = 3
}

public enum InputKey2D : ushort
{
    Unknown = 0,
    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    Digit0, Digit1, Digit2, Digit3, Digit4,
    Digit5, Digit6, Digit7, Digit8, Digit9,
    Left, Right, Up, Down,
    Space, Enter, Escape, Tab, Backspace,
    LeftShift, RightShift, LeftControl, RightControl,
    LeftAlt, RightAlt, Home, End, PageUp, PageDown,
    Insert, Delete
}

public readonly record struct PointerSnapshot2D(
    int PointerId,
    Vector2 LogicalPosition,
    Vector2 PixelPosition,
    Vector2 LogicalDelta,
    PointerButtons2D Buttons,
    PointerButtons2D Pressed,
    PointerButtons2D Released,
    float WheelDelta,
    bool IsInside,
    PointerDeviceKind2D DeviceKind = PointerDeviceKind2D.Mouse);

/// <summary>Allocation-free fixed-capacity multi-pointer publication for mouse, pen and touch input.</summary>
public readonly record struct PointerSetSnapshot2D(
    int Count,
    PointerSnapshot2D P0,
    PointerSnapshot2D P1,
    PointerSnapshot2D P2,
    PointerSnapshot2D P3,
    PointerSnapshot2D P4,
    PointerSnapshot2D P5,
    PointerSnapshot2D P6,
    PointerSnapshot2D P7)
{
    public const int Capacity = 8;
    public PointerSnapshot2D this[int index] => index switch
    {
        0 when Count > 0 => P0, 1 when Count > 1 => P1, 2 when Count > 2 => P2, 3 when Count > 3 => P3,
        4 when Count > 4 => P4, 5 when Count > 5 => P5, 6 when Count > 6 => P6, 7 when Count > 7 => P7,
        _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public bool TryGet(int pointerId, out PointerSnapshot2D pointer)
    {
        for (var i = 0; i < Count; i++)
        {
            var candidate = this[i];
            if (candidate.PointerId != pointerId) continue;
            pointer = candidate;
            return true;
        }
        pointer = default;
        return false;
    }
}
