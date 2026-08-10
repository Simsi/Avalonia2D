namespace Avalonia2D.Scene.Input;

public readonly record struct InputSnapshot2D
{
    public InputSnapshot2D(long sequence, long timestamp, PointerSnapshot2D pointer, ulong keysDownMask, ulong keysPressedMask, ulong keysReleasedMask)
        : this(sequence, timestamp, pointer, default, keysDownMask, keysPressedMask, keysReleasedMask) { }

    public InputSnapshot2D(long sequence, long timestamp, PointerSnapshot2D pointer, PointerSetSnapshot2D pointers, ulong keysDownMask, ulong keysPressedMask, ulong keysReleasedMask)
    {
        Sequence = sequence;
        Timestamp = timestamp;
        Pointer = pointer;
        Pointers = pointers;
        KeysDownMask = keysDownMask;
        KeysPressedMask = keysPressedMask;
        KeysReleasedMask = keysReleasedMask;
    }

    public static InputSnapshot2D Empty => default;
    public long Sequence { get; }
    public long Timestamp { get; }
    public PointerSnapshot2D Pointer { get; }
    public PointerSetSnapshot2D Pointers { get; }
    public ulong KeysDownMask { get; }
    public ulong KeysPressedMask { get; }
    public ulong KeysReleasedMask { get; }

    public bool IsDown(InputKey2D key) => Contains(KeysDownMask, key);
    public bool WasPressed(InputKey2D key) => Contains(KeysPressedMask, key);
    public bool WasReleased(InputKey2D key) => Contains(KeysReleasedMask, key);

    private static bool Contains(ulong mask, InputKey2D key)
    {
        var index = (int)key;
        return index is > 0 and < 64 && (mask & (1UL << index)) != 0;
    }
}
