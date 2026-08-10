using Avalonia2D.Physics.Dynamics;
using Avalonia2D.Engine.Rendering;
using Avalonia2D.Render2D.Sprites;

namespace Avalonia2D.Engine;

/// <summary>Construction-time policy for the high-level Engine2D runtime.</summary>
public sealed record Engine2DOptions
{
    public int InitialEntityCapacity { get; init; } = 1024;
    public int ComponentChangeJournalCapacity { get; init; } = 4096;
    public int MaximumPostedCommandsPerStep { get; init; } = 4096;
    public int MaximumQueuedCommands { get; init; } = 65_536;
    public PhysicsWorldOptions2D Physics { get; init; } = new();
    public SpriteRendererOptions2D SpriteRenderer { get; init; } = new();
    public IReadOnlyList<Func<RenderFeature2D>> RenderFeatureFactories { get; init; } = Array.Empty<Func<RenderFeature2D>>();
    internal IReadOnlyList<EngineServiceRegistration2D> ServiceRegistrations { get; init; } = Array.Empty<EngineServiceRegistration2D>();
    internal IReadOnlyList<EngineSystemRegistration2D> SystemRegistrations { get; init; } = Array.Empty<EngineSystemRegistration2D>();
    internal IReadOnlyList<EngineAssetProviderRegistration2D> AssetProviderRegistrations { get; init; } = Array.Empty<EngineAssetProviderRegistration2D>();
    internal IReadOnlyList<EngineAssetImporterRegistration2D> AssetImporterRegistrations { get; init; } = Array.Empty<EngineAssetImporterRegistration2D>();
    internal IReadOnlyList<EngineSceneMigrationRegistration2D> SceneMigrationRegistrations { get; init; } = Array.Empty<EngineSceneMigrationRegistration2D>();
    internal IReadOnlyList<EngineSceneExtensionRegistration2D> SceneExtensionRegistrations { get; init; } = Array.Empty<EngineSceneExtensionRegistration2D>();
    internal IReadOnlyList<EngineComponentRegistration2D> ComponentRegistrations { get; init; } = Array.Empty<EngineComponentRegistration2D>();

    internal void Validate()
    {
        if (InitialEntityCapacity < 16 || InitialEntityCapacity > 10_000_000)
            throw new ArgumentOutOfRangeException(nameof(InitialEntityCapacity));
        if (ComponentChangeJournalCapacity < 16 || ComponentChangeJournalCapacity > 1_048_576)
            throw new ArgumentOutOfRangeException(nameof(ComponentChangeJournalCapacity));
        if (MaximumPostedCommandsPerStep < 1 || MaximumPostedCommandsPerStep > 1_048_576)
            throw new ArgumentOutOfRangeException(nameof(MaximumPostedCommandsPerStep));
        if (MaximumQueuedCommands < 1 || MaximumQueuedCommands > 4_194_304)
            throw new ArgumentOutOfRangeException(nameof(MaximumQueuedCommands));
        ArgumentNullException.ThrowIfNull(Physics);
        ArgumentNullException.ThrowIfNull(SpriteRenderer);
        ArgumentNullException.ThrowIfNull(RenderFeatureFactories);
        ArgumentNullException.ThrowIfNull(ServiceRegistrations);
        ArgumentNullException.ThrowIfNull(SystemRegistrations);
        ArgumentNullException.ThrowIfNull(AssetProviderRegistrations);
        ArgumentNullException.ThrowIfNull(AssetImporterRegistrations);
        ArgumentNullException.ThrowIfNull(SceneMigrationRegistrations);
        ArgumentNullException.ThrowIfNull(SceneExtensionRegistrations);
        ArgumentNullException.ThrowIfNull(ComponentRegistrations);
        for (var index = 0; index < RenderFeatureFactories.Count; index++) ArgumentNullException.ThrowIfNull(RenderFeatureFactories[index]);
        SpriteRenderer.Validate();
    }
}
