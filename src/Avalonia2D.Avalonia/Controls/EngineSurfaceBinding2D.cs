using Avalonia2D.Core.Diagnostics;
using Avalonia2D.Core.Hosting;
using Avalonia2D.Engine;
using Avalonia2D.Engine.Rendering;

namespace Avalonia2D.Avalonia.Controls;

public static class EngineSurfaceExtensions2D
{
    /// <summary>
    /// Binds one Engine2D runtime to the GPU surface. The binding owns the renderer and simulation
    /// ownership transfer; the caller continues to own Engine2D itself.
    /// </summary>
    public static EngineSurfaceBinding2D BindEngine(this GpuSurfaceControl2D surface, Engine2D engine)
        => new(surface, engine);
}

/// <summary>
/// Avalonia lifecycle adapter for Engine2D. Desktop simulation mutates on the dedicated worker;
/// browser cooperative mode uses the host thread with the identical ownership contract.
/// </summary>
public sealed class EngineSurfaceBinding2D : IDisposable
{
    private readonly GpuSurfaceControl2D _surface;
    private readonly Engine2D _engine;
    private bool _simulationOwnershipClaimed;
    private bool _disposed;

    internal EngineSurfaceBinding2D(GpuSurfaceControl2D surface, Engine2D engine)
    {
        _surface = surface ?? throw new ArgumentNullException(nameof(surface));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        if (surface.Surface.FrameSource is not null)
            throw new InvalidOperationException("GpuSurfaceControl2D already has a FrameSource. Dispose/detach the existing frame source before BindEngine.");
        var hostSnapshot = surface.Simulation.CaptureSnapshot();
        if (surface.Simulation.IsRunning || hostSnapshot.WorkerAlive)
            throw new InvalidOperationException("BindEngine must run while the SimulationHost2D is stopped. Bind before attaching/starting the surface, or stop the host first.");

        Renderer = engine.CreateRenderer(surface.Surface.Resources);
        var ownershipReleased = false;
        try
        {
            // Transfer the complete simulation ownership unit before exposing renderer/callbacks to
            // the host. This removes the previous window where rendering or FixedUpdate could race
            // an ownership transition during binding.
            engine.ReleaseSimulationOwnership();
            ownershipReleased = true;
            surface.Surface.FrameSource = Renderer;
            surface.Simulation.FixedUpdate += OnFixedUpdate;
            surface.Simulation.ExecutionEnding += OnExecutionEnding;
        }
        catch (Exception bindError)
        {
            var rollbackErrors = new List<Exception>();
            surface.Simulation.FixedUpdate -= OnFixedUpdate;
            surface.Simulation.ExecutionEnding -= OnExecutionEnding;
            if (ReferenceEquals(surface.Surface.FrameSource, Renderer)) surface.Surface.FrameSource = null;
            try { Renderer.Dispose(); }
            catch (Exception error) { rollbackErrors.Add(error); }
            try
            {
                if (ownershipReleased && engine.SimulationOwnerThreadId == 0)
                    engine.ClaimSimulationOwnership();
            }
            catch (Exception error) { rollbackErrors.Add(error); }

            if (rollbackErrors.Count != 0)
            {
                rollbackErrors.Insert(0, bindError);
                EngineLog2D.Critical("Engine.Avalonia", "BindEngine failed and one or more rollback actions also failed.");
                throw new AggregateException("Engine2D surface binding failed and rollback was incomplete.", rollbackErrors);
            }
            throw;
        }
        EngineLog2D.Information("Engine.Avalonia", "Engine2D bound to GpuSurfaceControl2D; mutable stores released for simulation host ownership.");
    }

    public Engine2D Engine => _engine;
    public EngineRenderer2D Renderer { get; }

    public void Dispose()
    {
        if (_disposed) return;

        // Do not detach callbacks or destroy GPU resources while a dedicated simulation callback
        // may still be executing. SimulationHost2D deliberately uses bounded shutdown; on timeout
        // the binding remains intact and Dispose can be retried after the worker exits.
        if (_surface.Simulation.IsRunning) _surface.Simulation.Stop();
        var simulation = _surface.Simulation.CaptureSnapshot();
        if (simulation.WorkerAlive)
        {
            EngineLog2D.Critical(
                "Engine.Avalonia",
                $"Engine surface binding disposal deferred: simulation worker {simulation.WorkerThreadId} is still alive after bounded shutdown. Renderer and ownership callbacks were intentionally retained.");
            return;
        }

        if (_engine.SimulationOwnerThreadId != 0 &&
            _engine.SimulationOwnerThreadId != Environment.CurrentManagedThreadId)
        {
            // A completed host is required to raise ExecutionEnding and release ownership. Keeping
            // the binding alive is safer than tearing down resources under an inconsistent owner.
            EngineLog2D.Critical(
                "Engine.Avalonia",
                $"Engine surface binding disposal deferred: simulation ownership is still held by thread {_engine.SimulationOwnerThreadId} after host shutdown.");
            return;
        }

        _disposed = true;
        _surface.Simulation.FixedUpdate -= OnFixedUpdate;
        _surface.Simulation.ExecutionEnding -= OnExecutionEnding;
        if (ReferenceEquals(_surface.Surface.FrameSource, Renderer)) _surface.Surface.FrameSource = null;
        var cleanupErrors = new List<Exception>();
        try { Renderer.Dispose(); }
        catch (Exception error) { cleanupErrors.Add(error); }

        try
        {
            // Ownership reclamation is independent from GPU renderer cleanup. A disposal failure
            // must not strand all mutable simulation stores in the released owner=0 state.
            if (_engine.SimulationOwnerThreadId == 0)
            {
                _engine.ClaimSimulationOwnership();
                EngineLog2D.Information("Engine.Avalonia", "Engine2D returned to caller-thread ownership after surface binding disposal.");
            }
        }
        catch (Exception error) { cleanupErrors.Add(error); }

        if (cleanupErrors.Count != 0)
        {
            EngineLog2D.Critical("Engine.Avalonia", "Engine surface binding disposal completed with one or more cleanup failures.");
            throw new AggregateException("Engine2D surface binding disposal encountered cleanup failures.", cleanupErrors);
        }
    }

    private void OnFixedUpdate(object? sender, FixedUpdateEventArgs2D e)
    {
        if (_disposed) return;
        if (!_simulationOwnershipClaimed)
        {
            _engine.ClaimSimulationOwnership();
            _simulationOwnershipClaimed = true;
        }
        _engine.Step(e.DeltaSeconds, _surface.InputSnapshot);
    }

    private void OnExecutionEnding(object? sender, EventArgs e)
    {
        if (!_simulationOwnershipClaimed) return;
        _engine.ReleaseSimulationOwnership();
        _simulationOwnershipClaimed = false;
    }
}
