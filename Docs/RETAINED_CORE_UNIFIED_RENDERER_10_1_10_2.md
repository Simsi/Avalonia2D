# Stage 10.1 / 10.2 — Retained Core 2.0 and True Unified Renderer

Date: 2026-08-09

This document is the implementation handoff for roadmap items 1 and 2 created by the post-Stage-9.10 audit. The package identity intentionally remains `0.1.0-alpha.9.10`; Stage 10.x is the active architectural milestone sequence and is not a compatibility promise.

## Product constraints preserved

- .NET 8 / SDK 8.0.100 and Avalonia 11.2.5 stay pinned.
- Windows/OpenGL and Browser/WebGL2 remain equal production targets.
- A GPU-defined rendering feature either executes through the RHI on the required backend or fails explicitly. There is no Canvas2D/WebGL1/software/CPU raster fallback.
- Breaking changes are acceptable while pre-1.0; no compatibility shim was added for superseded renderer scheduling.
- CPU shaping, vector tessellation and physics remain legitimate CPU workloads; they are not raster fallbacks.

## Stage 10.1 — Retained Core 2.0

### Retained publication journals

`TextScene2D`, `ShapeScene2D` and `VectorScene2D` now separate publication concerns:

- `PublicationVersion` advances for any published mutation;
- `OrderingPublicationVersion` advances only for topology/order/visibility changes;
- changed slots are deduplicated between publications;
- `RetainedSceneChangeJournal2D<THandle>` stores bounded publication changes and reports history gaps/truncation explicitly;
- `TryCapturePublished` resolves an individual immutable published slot without materializing an O(N) snapshot;
- `CaptureSnapshot` remains an explicit cold-path/tooling/recovery operation.

A value-only mutation of K retained objects therefore reaches a renderer through K journal entries. A topology/layer/order/visibility mutation intentionally performs an authoritative ordering synchronization.

### Text renderer

`TextRenderer2D` no longer relayouts every visible block whenever the text store publishes. It keeps a retained `TextBlockState` per scene slot and patches changed blocks through `PatchTextPublication`.

Important behavior:

- unchanged blocks keep shaped/layout results, atlas batches and instance-arena segments;
- transform-only World changes patch only blocks linked to changed Node slots;
- text changed while hidden invalidates its cached layout so a later show cannot resurrect stale glyphs;
- visibility/layer/order topology performs one ordering synchronization while reusing layout state when `LayoutEquivalent` is true;
- `TextRendererStatistics2D.RebuiltLayouts` is now a direct regression signal for dynamic-text K behavior.

The glyph instance arena is retained and can contain holes after growth. `TrimRetainedMemory()` compacts it explicitly; steady-state mutation does not compact or reallocate the entire scene.

### Shape renderer

`ShapeRenderer2D` keeps slot-to-render-index state and uses the shape journal for value-only changes. Node-to-shape links remain flat arrays. Changed shape values rebuild only the corresponding analytic GPU instance and dirty index. Ordering changes retain the cold authoritative rebuild.

### Vector renderer

`VectorMeshRenderer2D` keeps one retained state/arena segment per vector block. Value-only changes patch the affected state. Ordering synchronization reuses vertex geometry when the mesh/paint/transform contract allows it. Hidden geometry that changes cannot incorrectly reuse an undersized/stale segment when it becomes visible.

### Sprite planner cleanup

The obsolete private Stage 6-era view patch branch was removed from `SpriteRenderPlanner2D` (`CanPatchView`, `TryPatchView`, `RebuildView`, `ApplyIncremental`). The active retained master-plan/chunk/patch architecture is unchanged. Historical validators were made successor-aware rather than preserving dead runtime code.

### Dirty range marking

`DirtyIndexSet2D.AddRange` now marks whole 64-bit words and uses `BitOperations.PopCount` for count deltas instead of invoking `Add` once per element. Large contiguous retained arena updates therefore scale with dirty words rather than dirty elements.

### Mipmap generation

`SpriteTextureRegistry2D` no longer scans every live texture every frame. Automatically mipmapped textures are tracked in a dense retained set and a dirty ring queue:

- base-level updates enqueue the texture once;
- steady-state `RecordPendingMipmaps` drains only K dirty textures;
- context-generation changes are a deliberate cold O(M) event that re-enqueues all mipmapped textures for GPU reconstruction;
- destroy/reuse may leave a harmless stale queue index, but generation/active/auto-mipmap checks prevent incorrect GPU work.

### Tilemap renderer lifecycle

`EngineComponentRegistry2D.CopyTilemapBindings` fills retained scratch storage instead of allocating a fresh binding array. `EngineRenderer2D.RefreshTilemapRenderers` now reuses existing `TilemapRenderer2D` instances by exact `(NodeHandle2D, Tilemap2D reference)` identity, creates only newly added renderers and disposes only removed renderers.

Adding/removing one tilemap no longer destroys/recreates every tilemap GPU renderer.

### Canonical Desktop + Browser showcase

The existing three-project demo is the canonical showcase rather than introducing a redundant fourth host:

- `Demo/Avalonia2D.Demo` — shared scenes/UI;
- `Demo/Avalonia2D.Demo.Desktop` — Desktop/OpenGL host;
- `Demo/Avalonia2D.Demo.Browser` — Browser/WebGL2 host.

`Stage101102UnifiedEngineDemo2D` replaces the old Stage 9.4 showcase scene. It mixes sprites, a retained tilemap, analytic shapes, vectors and SDF text, continuously performs value-only shape/vector mutations and changes one dynamic text block while keeping static text retained.

The HUD exposes unified layers, render packets, physical graphics passes, family packet/draw counts, retained GPU memory, dirty-tracking CPU memory and upload bytes. Structured logging emits `Performance.Stage10Unified`; a mismatch between render-view count and graphics-pass count emits `Rendering.UnifiedPass` as an error. Diagnostic export includes `stage10.unified`, `stage10.sprite`, `stage10.tilemap`, `stage10.text`, `stage10.shape` and `stage10.vector` sections.

Desktop JSONL log filename is `logs/avalonia2d-stage10.jsonl`.

## Stage 10.2 — True Unified Renderer

### Common retained render queue

`UnifiedRenderQueue2D` is the common built-in draw schedule. Sprite, Shape, Vector and Text expose already-sorted retained layer streams. Tilemaps maintain a retained layer-sorted index. The queue performs a linear k-way merge without a per-frame `HashSet<int>` or `Array.Sort`.

The deterministic same-layer family contract is:

1. Sprite
2. Tilemap (stable retained tilemap order)
3. Shape
4. Vector
5. Text

A `UnifiedRenderPacket2D` identifies `{Layer, Family, SourceIndex}`. `RenderPacketCount` is exposed in `UnifiedRenderStatistics2D`.

### One physical graphics pass per render view

`EngineRenderer2D` now owns the render-pass lifecycle for built-in scene rendering:

1. one immutable `SceneSnapshotLease2D` is acquired for the visual frame;
2. every producer synchronizes publications, patches retained CPU/GPU state and performs uploads before graphics-pass start;
3. each configured render view prepares camera/target state;
4. tilemaps build view-local visible batches before graphics-pass start;
5. one `RhiRenderPassDescriptor2D` is opened for that view;
6. the merged `UnifiedRenderQueue2D` records all families into that already-open pass;
7. the pass closes once, applying the view's requested load/store semantics.

Thus a mixed layer no longer causes Sprite → Tilemap → Shape → Vector → Text sequences of separate Load/Store passes. The engine has exactly one built-in `encoder.BeginRenderPass(...)` call site.

This is also why upload/generation work must remain outside `RecordPreparedLayer(RhiRenderPassEncoder2D, ...)`; the unified pass is draw-only.

### No layers × tilemaps traversal

Tilemaps are prepared once per view and represented once in the retained tilemap order. The global queue walks the sorted tilemap stream linearly. The previous structure where every global layer could probe every tilemap is removed from `EngineRenderer2D`.

### RenderGraph compatible-pass fusion

`RenderGraph2D` can now physically fuse adjacent compatible logical render passes. Fusion is deliberately opt-in through `RenderGraphPassBuilder2D.AllowPassFusion()` because custom callbacks may rely on logical pass state isolation.

Compatibility requires:

- both logical passes opt in and are render passes;
- exact same presentation/color target;
- exact same depth/stencil target;
- previous color store is `Store` and next color load is `Load`;
- when depth/stencil exists, previous depth store is `Store` and next depth load is `Load`.

The graph opens one physical RHI pass using the first logical pass load/clear semantics and the last logical pass store semantics. Each logical callback still calls `context.BeginRenderPass()`, but receives a borrowed stack-only pass facade. Before the next logical callback, RHI state tracking is reset via `ResetLogicalPassBindings`, preserving the old requirement that each logical pass establishes its required state. Transform feedback must be ended at a logical boundary.

`RenderGraphResourceStatistics2D` now reports:

- `LogicalRenderPasses`;
- `PhysicalRenderPasses`;
- `FusedRenderPasses`.

Passes that do not call `AllowPassFusion()` retain the previous physical-pass behavior.

## Regression coverage

`Stage101102RetainedUnifiedTests.cs` adds contracts for:

- deduplicated shape value publication without ordering-version churn;
- deduplicated vector value publication without ordering-version churn;
- retained journal partial-overwrite/gap detection;
- one changed text block rebuilding exactly one layout after warm-up;
- mixed built-in primitive families producing one physical graphics pass for one view;
- compatible opted-in RenderGraph logical passes fusing to one physical pass;
- compatible non-opted-in RenderGraph passes remaining physically separate;
- word-oriented contiguous dirty range marking.

`eng/validate-stage101102.mjs` is the new highest static gate. It chains the full historical successor-aware Stage 2→9.10/control-debug validation and then enforces Stage 10.1/10.2 source contracts. `build.sh`, `build.ps1` and CI invoke it.

## Validation status in the archive-generation environment

Available and required before packaging:

```text
node eng/validate-stage101102.mjs
node eng/test-webgl-module.mjs
node --check src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js
```

The environment used to produce this archive has no executable .NET SDK/Roslyn and no physical OpenGL/WebGL2 context. Therefore source/contract validation can be completed here, but the following are explicitly not claimed until run externally:

```text
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

After build/tests, run both demo hosts and confirm `unified.RenderPassCount == RenderViewCount`, dynamic text reports one rebuilt layout per value publication after warm-up, and no `Rendering.UnifiedPass` error appears.

## Next stage

The next canonical item is **Stage 10.3 — Texture/Atlas/Streaming 5.0**. Do not start Stage 10.4 text architecture before 10.3 because text glyph binding is intended to consume the texture-array/atlas-pool model introduced there.
