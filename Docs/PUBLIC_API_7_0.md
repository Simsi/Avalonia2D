# Stage 7.0 public API baseline

> Historical note (Stage 8.5): `EngineWorld2D` described below was intentionally removed. The successor application API is `Engine2D.CreateBuilder()`, `EngineScene2D`, `Entity2D`, built-in component façades, `EngineWriters2D`, `EngineCommandQueue2D` and `EngineAdvanced2D`. See `PUBLIC_API_2_0_8_5.md`. No compatibility wrapper is retained.


This file is the post-roadmap API baseline for subsequent maintenance. Breaking changes remain possible before 1.0, but new code should prefer these layers instead of bypassing their invariants.

## Application-level entry points

- `Avalonia2D.Engine.EngineWorld2D`
- `Avalonia2D.Scene.Scene2D`, `World2D`, `Camera2D`
- `Avalonia2D.Scene.Composition.ComponentEntity2D`, `ComponentWorld2D`
- `Avalonia2D.Render2D.Sprites.Sprite2D`, `SpriteStore2D`, `SpriteRenderer2D`
- `Avalonia2D.Resources.Assets.AssetManager2D`, `StableAssetReference2D`
- `Avalonia2D.Physics.Dynamics.PhysicsWorld2D`, `PhysicsBodyDescriptor2D`, `PhysicsBodyComponent2D`
- `Avalonia2D.Serialization.SceneSerializer2D`, `Prefab2D`
- Desktop tooling: `Avalonia2D.Editor.Tooling.EditorSession2D`, `EditorAssetBrowser2D`, `EditorAssetImportService2D`, `EngineEditorPanel2D`

## Advanced rendering entry points

`RenderSurface2D`, `RenderGraph2D`, RHI descriptors/handles/encoder and specialized retained renderers remain public for custom GPU rendering. Engine code must not reach into OpenGL/WebGL backend objects directly.

## Mutation rules

- Simulation-owned stores are single-writer and may transfer ownership explicitly. This includes `ComponentWorld2D` and live `PhysicsWorld2D` body/query state; do not read them from the UI thread after ownership has moved to simulation. `PhysicsWorld2D.LastStatistics` is the explicit coherent cross-thread observer snapshot.
- Renderer-visible state crosses thread boundaries through immutable/triple-buffered publications.
- Components mutate through tracked APIs: `Add` requires absence, `Set` performs add-or-update, and neither exposes public ref returns.
- Serialized references never persist runtime node, RHI, atlas, asset-manager or physics handles. Scene/prefab loaders preflight serializable structure and component payloads before normal live-scene mutation; `Append` preserves existing stable aliases and `ReplaceChildren` resets them.
- GPU-only features fail explicitly when required capabilities are unavailable; they do not silently switch to CPU rendering.

## Platform baseline

- .NET 8
- Desktop OpenGL
- Browser WebGL2
- Avalonia **11.2.5 exactly**
