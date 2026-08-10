# Stage 10.9 — Public API 1.0, assets, serialization and editor contracts

## Construction-time extension model

Stage 10.9 centralizes application extension registration on `Engine2DBuilder`; no global service locator or mutable runtime plugin table is introduced.

- `AddService<TService>` creates one engine-scoped service and exposes it through `EngineServices2D`.
- `AddSystem` creates deterministic fixed-step `IEngineSystem2D` instances. Ordering is `Stage`, then `Order`, then type name. Duplicate concrete system types are rejected to keep ordering unambiguous.
- `AddComponent<T>` registers data-oriented custom components and optional versioned `ComponentCodec2D<T>` serialization.
- `AddAssetProvider` / `AddAssetImporter` register engine-local asset sources/importers.
- `AddSceneMigration` registers one-version-at-a-time EngineScene migrations.
- `AddSceneExtension` registers versioned non-entity scene state.
- Existing `AddRenderFeature` remains the Tier-3 GPU draw extension and still records inside the unified graphics pass.

Systems run on the simulation owner thread at explicit insertion points: `BeforeBuiltIns`, `AfterPhysics`, `AfterScene`, `AfterPublish`. They do not receive a render-thread escape hatch.

## Ownership/disposal

Services/providers marked `disposeWithEngine` are disposed in reverse construction order. Shared instances are reference-deduplicated to avoid double disposal. Systems are disposed in reverse deterministic order. Construction failures clean up extension-owned objects before rethrowing. `Engine2D.Dispose` continues teardown after extension/subsystem errors and reports an aggregate failure at the end.

## EngineScene v3 extensions

Scene extensions are stored as:

```json
"extensions": {
  "vendor.feature": {
    "version": 2,
    "data": { }
  }
}
```

`Read` is the preflight step and must parse/validate without mutating the engine. `Apply` runs only after the base scene and built-ins are loaded. Unknown keys, unsupported extension versions or preflight failures reject the load; data is never silently dropped. Schema version 2 migrates to 3 by adding an empty extension object.

Prefab capture includes only explicitly opted-in scene extensions. Normal scene saves include all registered scene extensions.

## Asset/import contract

Providers and importers can now be registered at engine construction rather than by reaching through `engine.Advanced`. They still use the retained `AssetManager2D` cache/dependency/invalidation model. Source decoding/compilation is tooling/CPU work; rendering remains GPU-only.

## Editor contract

`EditorExtensionRegistry2D` lets tooling register `IEditorExtension2D` implementations for scene validation, hierarchy annotations and inspector models without making the runtime depend on the editor assembly. Editor validation aggregates extension diagnostics and rejects null validation sequences.

## API tiers

See `Docs/PUBLIC_API_1_0.md`. Tier 1 is an explicit stable top-level identity contract in `eng/public-api-tier1-1.0.txt`. The complete public inventory remains separately tracked so accidental API leakage is still visible.
