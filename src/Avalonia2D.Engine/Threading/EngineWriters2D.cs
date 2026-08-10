using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Engine.Threading;

/// <summary>
/// Explicit high-throughput simulation writers. These APIs require simulation ownership and keep
/// the Stage 8.1-8.4 K-change/retained-layout path intact; they never route through object wrappers.
/// </summary>
public sealed class EngineWriters2D
{
    private readonly Engine2D _engine;
    internal EngineWriters2D(Engine2D engine) => _engine = engine;

    public SpriteMutationWriter2D BeginSpriteMutation()
    {
        _engine.EnsureSimulationOwner();
        return _engine.Advanced.Sprites.BeginMutationBatch();
    }

    public void SetSpriteTransforms(ReadOnlySpan<SpriteTransformUpdate2D> updates)
    {
        _engine.EnsureSimulationOwner();
        _engine.Advanced.Sprites.SetTransforms(updates);
    }
}
