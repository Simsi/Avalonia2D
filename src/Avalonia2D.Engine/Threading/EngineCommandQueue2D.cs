using System.Collections.Concurrent;

namespace Avalonia2D.Engine.Threading;

/// <summary>
/// Cross-thread authoring queue. Posted work executes on the simulation owner before the next fixed
/// update. This is deliberately separate from the zero-allocation hot writers used inside simulation.
/// </summary>
public sealed class EngineCommandQueue2D
{
    private readonly Engine2D _engine;
    private readonly ConcurrentQueue<Action<Engine2D>> _commands = new();
    private readonly int _capacity;
    private int _pendingCount;

    internal EngineCommandQueue2D(Engine2D engine)
    {
        _engine = engine;
        _capacity = engine.Options.MaximumQueuedCommands;
    }

    public int Capacity => _capacity;
    public int PendingCount => Math.Max(0, Volatile.Read(ref _pendingCount));

    public void Post(Action<Engine2D> command)
    {
        if (!TryPost(command))
            throw new InvalidOperationException($"Engine2D command queue reached its configured capacity of {_capacity:N0} commands.");
    }

    public bool TryPost(Action<Engine2D> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _engine.ThrowIfDisposed();
        while (true)
        {
            var pending = Volatile.Read(ref _pendingCount);
            if (pending >= _capacity) return false;
            if (Interlocked.CompareExchange(ref _pendingCount, pending + 1, pending) == pending) break;
        }

        try
        {
            _commands.Enqueue(command);
            return true;
        }
        catch
        {
            Interlocked.Decrement(ref _pendingCount);
            throw;
        }
    }

    internal EngineCommandDrainResult2D Drain(int maximumCommands)
    {
        var executed = 0;
        var rejected = 0;
        while (executed + rejected < maximumCommands && _commands.TryDequeue(out var command))
        {
            Interlocked.Decrement(ref _pendingCount);
            try
            {
                command(_engine);
                executed++;
            }
            catch (Exception exception)
            {
                rejected++;
                Avalonia2D.Core.Diagnostics.EngineLog2D.Error("Engine.Commands", "Posted Engine2D command failed.", exception);
            }
        }
        return new EngineCommandDrainResult2D(executed, rejected, PendingCount);
    }
}

public readonly record struct EngineCommandDrainResult2D(int Executed, int Rejected, int Remaining);
