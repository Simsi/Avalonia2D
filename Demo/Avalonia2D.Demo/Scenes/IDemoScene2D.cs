namespace Avalonia2D.Demo.Scenes;

public interface IDemoScene2D
{
    string Name { get; }
    string Description { get; }
    Stage6DemoMode2D Mode { get; }
}

public enum Stage6DemoMode2D
{
    RetainedDirtyRanges = 0,
    NodeAttachedIncremental = 1,
    ExplicitReorderable = 2,
    MultipleCamerasAndTargets = 3,
    BlendModesAndSrgb = 4,
    AssetStreamingAndHotReload = 5,
    MassiveTilemapAndPicking = 6,
    GpuTextVectorClipping = 7,
    AnimationGpuParticles = 8,
    LightingAndPostFx = 9,
    PhysicsComponentsSerialization = 10,
    UnifiedEngineLayers = 11
}

public enum Stage5DemoMode2D
{
    StaticAtlasBatching = 0,
    DynamicAtlasUploads = 1,
    MultiPageAndBleed = 2
}
