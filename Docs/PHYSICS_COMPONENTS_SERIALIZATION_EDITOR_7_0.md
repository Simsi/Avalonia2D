# Stage 7.0 — Physics2D, composition, serialization and production tooling

## Physics2D runtime

`Avalonia2D.Physics` is a native 2D subsystem; it does not constrain a 3D solver to a plane and it has no external physics dependency. `PhysicsWorld2D` stores bodies in generation-checked dense slots and implements circle/circle, oriented box/box SAT and circle/OBB contacts. The broad phase is a retained sweep-and-prune set on body AABBs: body create/destroy changes membership, while each fixed step insertion-sorts the previous X order to exploit temporal coherence rather than rebuilding the active-body array. The solver uses sequential normal/friction impulses, restitution, positional correction, sleeping, triggers and fixed-step integration. Queries include AABB overlap and rotated-shape raycast.

Physics is a CPU simulation subsystem by design. It never substitutes CPU rendering for a GPU feature. Dynamic/kinematic body transforms are written into `World2D` only when they actually changed, so the retained renderer receives ordinary incremental world patches rather than a physics-specific render path.

`PhysicsWorld2D` follows the engine ownership model. Desktop simulation may release ownership on the creating thread and claim it on the dedicated worker. Browser may retain host-thread ownership. Last-step statistics are published to observers with an allocation-free seqlock. Other live body reads/queries are owner-thread APIs; construction options are copied into the world so retaining and mutating the caller's options object cannot bypass ownership.

## Components

`ComponentWorld2D` is a composition layer over `NodeHandle2D`, not a heavyweight object graph. It is owner-thread bound and supports explicit release/claim so mutable component stores cannot become a cross-thread exception to the engine single-writer rule. Each component type has a dense node/value array and sparse slot-to-dense lookup with swap removal. `Add` now rejects duplicate components while `Set` is the explicit add-or-update operation; both participate in tracked mutation versions. Public `ref` mutation is intentionally not exposed because it would bypass change tracking.

Each typed store has a monotonic mutation version and a bounded mutation journal. `PhysicsComponentSystem2D` performs no component scan on unchanged fixed steps and normally consumes only journaled changed nodes; duplicate mutations coalesce naturally through applied-state comparison. If a consumer falls behind the bounded history it reports an explicit history gap and performs one correctness-preserving full resynchronization. `World2D.StructureVersion` tracks create/destroy operations separately from transform traffic; `ComponentWorld2D.SynchronizeLifetime()` scans for stale components only after structural changes.

## Serialization and prefabs

`Avalonia2D.Serialization` provides:

- `SceneSerializer2D` with explicit format/version fields;
- sequential `ISceneMigration2D` migrations;
- `SceneLoadMode2D.ReplaceChildren` and `Append` semantics;
- stable string node ids in files instead of runtime slot/generation handles;
- component codecs with independent component payload versions;
- `StableAssetReference2D` using asset type + `ResourceKey2D` + optional content id, never a GPU/atlas handle;
- `Prefab2D.Capture`, versioned prefab `Save`/`Load`, and subtree instantiation.

Scene load performs semantic preflight before mutating the live scene: hierarchy ordering, finite transforms, stable asset records and every serialized component payload are validated/decoded first. `Append` preserves existing stable aliases; `ReplaceChildren` resets them intentionally. Prefab instantiation likewise validates component payloads before creating its first node. Serialization is tooling/loading work and is allowed to allocate. It is not part of the render hot path.

## High-level API

`Avalonia2D.Engine.EngineWorld2D` was the Stage 7.0 optional convenience facade. **Stage 8.5 intentionally removes it** in favor of `Engine2D.CreateBuilder()`, entity/component authoring, `EngineAdvanced2D`, `EngineWriters2D` and `EngineCommandQueue2D`. Simulation ownership transfer remains part of the successor `Engine2D` API. See `Docs/PUBLIC_API_2_0_8_5.md`.

## Editor/toolchain

`Avalonia2D.Editor` is deliberately desktop-only (`net8.0`) so browser runtime packages do not pull editor/Avalonia desktop tooling. `EditorSession2D` provides hierarchy capture, selection, undo/redo transform/name/enabled/reparent operations, prefab capture, scene validation, save/load, profiling and structured diagnostic-bundle generation. `EditorAssetBrowser2D` edits stable asset aliases. `EditorAssetImportService2D` asynchronously loads through the existing `AssetManager2D` provider/importer pipeline, records the imported content identity into a stable alias and returns the caller-owned runtime handle; failed alias binding releases the acquired reference. `EditorDebugDraw2D` emits GPU shapes rather than CPU overlay bitmaps. `EngineEditorPanel2D` is a functional embeddable Avalonia authoring surface: it creates root/child entities, edits name/enabled/parent/position/rotation/scale/pivot through the undoable session, validates the live scene and edits stable asset aliases. Applications may still compose richer docking/viewport shells over the same services.

## Production hardening

- `FrameProfiler2D`: bounded frame history and explicit p50/p95/p99 aggregation.
- `PerformanceBudget2D`: CPU/GPU p50+p95+p99 plus allocation/draw-call/command-count regression gates.
- `RuntimeHealthMonitor2D`: allocation-free steady frame/context-generation/resize/budget-failure counters.
- `RhiResourceRegistry2D.CaptureStatistics()`: live resource counts and retained CPU byte inspection without temporary counter arrays.
- `EngineDiagnosticBundle2D`: portable structured JSON bundle with runtime identity, sections, recent structured logs and optional crash exception data.
- CI runs source/WebGL contracts plus managed test/demo builds on Windows and Linux when the .NET SDK is available.

Avalonia is fixed at **11.2.5**. Stage 7.0 does not introduce Avalonia 12 APIs or packages.
