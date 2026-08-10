using System.Collections.Concurrent;

namespace Avalonia2D.Scene.World;

internal enum WorldCommandKind2D : byte
{
    ActivateReservedNode = 1,
    DestroyNode = 2,
    SetTransform = 3,
    SetParent = 4,
    SetEnabled = 5,
    SetName = 6
}

internal readonly record struct WorldCommand2D(
    WorldCommandKind2D Kind,
    NodeHandle2D Node,
    NodeHandle2D RelatedNode,
    Transform2D Transform,
    string? Name,
    bool BooleanValue);

public readonly record struct WorldCommandFlushResult2D(int Applied, int Rejected, int Remaining);

internal sealed class WorldCommandQueue2D
{
    private readonly ConcurrentQueue<WorldCommand2D> _queue = new();
    private int _count;

    public int Count => global::System.Math.Max(0, Volatile.Read(ref _count));

    public void Enqueue(in WorldCommand2D command)
    {
        _queue.Enqueue(command);
        Interlocked.Increment(ref _count);
    }

    public bool TryDequeue(out WorldCommand2D command)
    {
        if (!_queue.TryDequeue(out command)) return false;
        Interlocked.Decrement(ref _count);
        return true;
    }
}
