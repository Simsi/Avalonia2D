# Public API 1.0 policy — Stage 10.9

Stage 10.9 replaces the old “every public implementation type is frozen” rule with an explicit three-tier contract. This avoids forcing application code onto RHI/store internals while keeping advanced extensibility available.

## Tier 1 — stable application contract

`eng/public-api-tier1-1.0.txt` is the compatibility contract. `eng/validate-public-api-tier1.mjs` requires every listed identity to remain public. It contains the high-level `Engine2D`/`Entity2D` façade and the descriptor/value types needed by those signatures. RHI types and `EngineRenderer2D`/`RenderFeature2D` are deliberately excluded.

Primary construction and authoring:

```csharp
using var engine = Engine2D.CreateBuilder()
    .WithInitialCapacity(16_384)
    .AddService<GameServices>(_ => new GameServices())
    .AddSystem<GameplaySystem>()
    .AddComponent(new ComponentCodec2D<Health>(...))
    .AddAssetProvider(_ => new FileAssetProvider2D("Content"))
    .AddAssetImporter(_ => new MyImporter())
    .AddSceneExtension(() => new MySceneExtensionCodec())
    .Build();
```

Tier 1 includes `Engine2D`, `Engine2DBuilder`, `EngineScene2D`, `Entity2D`, the built-in component façades, stable entity/asset identity, scene/prefab serialization, deterministic systems/services, and the normal Sprite/Text/Shape/Vector/Tilemap/Camera/Physics/Animation authoring values. `GpuSurfaceControl2D`/engine binding are the normal Avalonia integration surface.

Breaking a Tier-1 identity after a 1.0 release requires an explicit major-version decision. Before 1.0, any change still requires a changelog entry and snapshot update; compatibility wrappers are not required when they would preserve a bad ownership/performance contract.

## Tier 2 — authoring and extension contracts

Tier 2 is public and supported, but is not frozen identity-by-identity by the 1.0 Tier-1 snapshot. It includes:

- `IAssetProvider2D`, `IAssetImporter2D`, `AssetManager2D` and compiled-asset tooling;
- `IComponentCodec2D`/`ComponentWorld2D` for data-oriented custom components;
- `IEngineSceneMigration2D` and editor extension contracts;
- material/render-graph authoring types;
- diagnostics/production-evidence APIs.

Tier-2 changes must preserve documented semantics and migration paths, but can evolve in minor pre-1.0 checkpoints.

## Tier 3 — advanced/low-level contract

`EngineAdvanced2D`, retained stores/renderers, `EngineRenderer2D`, `RenderFeature2D`, RenderGraph implementation primitives, platform presenter contracts and `Avalonia2D.Graphics.Rhi` are Tier 3. They exist for engines/tools/custom GPU integrations, not as the default gameplay API. They can change when necessary to preserve GPU-first architecture and performance.

No backend-specific GL/WebGL object or device-local RHI handle is a persistence identifier.

## All-public inventory

`eng/public-api-types-1.0-rc.txt` remains a generated inventory of every top-level public type so accidental exposure/removal is visible during development. It is **not** the 1.0 compatibility promise. `eng/validate-public-api.mjs` verifies both the inventory and Tier-1 contract.

## Serialization/versioning contract

`EngineSceneSerializer2D.CurrentVersion` is 3 in Stage 10.9. Version 3 adds the top-level `extensions` object. Built-in 2→3 migration inserts an empty extension set. Registered `IEngineSceneExtensionCodec2D` implementations own their data version and parse/validate during preflight before destructive scene replacement. Unknown extension keys fail rather than being silently discarded.

Prefabs use the same scene schema version. An extension is captured into a prefab only when `IncludeInPrefabs` is true. `EnginePrefab2D.FormatVersion` and `TemplateRootId` expose portable metadata.

Custom struct components are registered once through `Engine2DBuilder.AddComponent<T>` with a versioned codec and are serialized by the existing component-world serializer. Device-local handles must never be written by user codecs.
