# Stage 9.9 — Assets, serialization, prefabs, editor and API 1.0 preparation

Baseline remains .NET 8 / SDK 8.0.100 / Avalonia 11.2.5.

## Stable asset bindings

High-level scene documents never persist device-local RHI handles or object identities. `EngineAssetBindings2D` maps a stable alias/reference tuple (`type`, `ResourceKey2D`, optional content id) to the runtime texture/font/tileset instance required by the current device. Loading performs asset-binding preflight before destructive scene replacement. A missing or incompatible binding is therefore a load error, not a partial scene restore or a fallback resource.

`AssetManager2D` now tracks dependency and reverse-dependency graphs. Importers may return dependencies in `AssetImportResult2D`; invalidation propagates transitively, including through resources that are currently evicted from the generic CPU cache. Invalidation removes the invalidated key and that entry's owned content-dedupe mapping, so a derived asset is reimported after a dependency changes even when its own source bytes/content id are unchanged. Handles acquired before invalidation remain valid until released; once unaddressable and unreferenced, the stale slot is retired. Slot retirement removes a content index only when the slot still owns it, so it cannot erase a newer replacement mapping. Content dedupe also requires matching dependency sets. Existing source/import/GPU residency rules remain explicit: CPU source/cache and GPU residency are separate budgets, and no RHI-wide full managed mirror is reintroduced.

## Engine scene format

`EngineSceneSerializer2D` is the application-level serializer. Format `Avalonia2D.EngineScene`, schema version 2, includes hierarchy plus the built-in engine state:

- Sprite;
- Text;
- Shape;
- Vector;
- Tilemap, including layers, chunks, projection, render origin and stable tileset alias;
- Camera and primary-camera designation;
- Animation clip/tracks/keyframes/events and playback state;
- registered custom/physics component codecs through the lower serialization layer.

Entity identity uses `StableEntityId2D` rather than slot/generation handles. Stable GUID allocation is lazy: ordinary transient entities do not allocate a GUID/dictionary entry until `StableId` is requested or a scene/prefab persistence operation needs one. Destruction is consumed incrementally from the existing `World2D` change journal so subtree deletion retires persistent identities without an O(N) steady-state sweep; only a genuine bounded-journal gap triggers reconciliation of the identity table. Runtime node/RHI/physics handles are never serialized. Migrations are sequential through `IEngineSceneMigration2D` and `EngineSceneMigrationRegistry2D`.

High-level loading preflights format, version, built-ins and required runtime asset bindings before delegating hierarchy/custom-component creation. `ReplaceChildren` therefore cannot destroy the current scene merely because a later built-in asset resolution fails.

## Prefabs and variants

`EnginePrefab2D` captures an entity subtree including high-level built-ins. Serialized stable IDs are template identities only. Every instantiate creates fresh runtime `StableEntityId2D` values, preventing identity collisions between prefab instances. Capture computes the subtree under a short immutable world-snapshot lease, releases that lease, and then serializes; it does not require asset bindings used only by unrelated entities outside the subtree.

Prefab documents may carry a superset of authoring-time alias metadata inherited from the source scene. Instantiation does not merge that metadata into the destination low-level `SceneAssetReferenceTable2D`; instead, the high-level preflight resolves every resource actually used by prefab built-ins through `EngineAssetBindings2D`. This permits repeated instantiation into a scene that already uses identical aliases and prevents unrelated source aliases from creating false conflicts. Low-level scene append itself permits an existing alias only when the complete stable reference is identical.

`EnginePrefabVariant2D` applies authoring-time overrides by template stable ID after instantiation. Transform/name/enabled overrides are validated before mutation.

## Editor path

`EditorSession2D` now accepts `Engine2D` and routes save/load/prefab authoring through the same high-level serialization path as applications. The inspector reports built-in component families together with registered custom components. The editor no longer maintains a second, incomplete scene-save path.

## API surgery

The low-level composition handle formerly named `Avalonia2D.Scene.Composition.Entity2D` is now `ComponentEntity2D`; the unqualified `Entity2D` name is reserved for the application-level `Avalonia2D.Engine.Entity2D` façade.

The intended API tiers are documented in `PUBLIC_API_1_0.md`. `EngineAdvanced2D` is the deliberate escape hatch for stores/RHI/tooling integration; ordinary application code should not be forced through raw retained stores or backend objects.

## Validation

Stage-specific managed regressions live in `Stage99AssetsSerializationApiTests.cs`. The source gate is `node eng/validate-stage99.mjs`; the current final successor gate is `node eng/validate-control-debug.mjs`, which chains Stage 9.10 and the post-roadmap debug regressions.
