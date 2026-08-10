# Stage 10.5–10.6 — RenderGraph/Materials + Massive Worlds/Tilemap 3.0

This document is the implementation handoff for the Stage 10.5 and 10.6 architecture checkpoint. The platform baseline remains .NET 8 / SDK 8.0.100 / Avalonia 11.2.5 with Desktop OpenGL and Browser WebGL2 as required production backends.

## Non-negotiable rendering invariants

- GPU-defined rendering features stay GPU-only. No Canvas2D, WebGL1, software rasterizer or CPU raster fallback is introduced.
- `EngineRenderer2D` remains a unified renderer. Custom draw producers prepare outside the graphics pass and record inside the already-open pass; they do not create a parallel renderer path.
- Stage 10.3 texture arrays remain the sampled-texture ABI for built-in sprite/tile/glyph rendering.
- RenderGraph resources are explicit. A transient resource must be declared as read/write by every pass that uses it; reading a transient texture/buffer before a defining writer is rejected.
- Tilemap world storage and streaming stay sparse. Runtime cost must scale with resident/changed chunks, not with the numeric size of world coordinates.

## Stage 10.5 — RenderGraph 2.x

### Transient buffers

`RenderGraphBuffer2D` and `RenderGraphBufferDescriptor2D` extend the graph lifetime model to RHI buffers. Passes declare `Read(RenderGraphBuffer2D)` / `Write(RenderGraphBuffer2D)` just like texture dependencies. Compilation derives writer/reader edges, rejects read-before-write, computes logical lifetimes and aliases non-overlapping compatible transient buffers.

Compatibility is exact by size, RHI usage and residency. Persistent logical buffers never alias another logical resource.

### Shared retained resource pool

`RenderGraphResourcePool2D` is a cross-frame/cross-graph pool over one `RhiResourceRegistry2D`. Compiled graphs lease physical textures/buffers and return them on resize/dispose. Compatibility keys deliberately exclude debug labels, so equivalent allocations from independently compiled graphs can reuse the same GPU handles.

The pool has a bounded `MaximumRetainedBytes` cache budget. `Trim()` destroys only currently unleased cached resources. Leased graph resources remain owned by their compiled graph until release.

This is a portable retained allocation pool rather than backend-specific heap suballocation; it works under the same OpenGL/WebGL2 RHI contract and avoids introducing a backend-only optimization path.

### Graph features

`IRenderGraphFeature2D` composes a group of logical resources/passes through `RenderGraphBuilder2D.AddFeature`. Existing `IRenderGraphPass2D` remains the custom logical-pass contract. Stage 10.2 explicit pass fusion remains available for compatible passes; Stage 10.5 does not make fusion implicit for existing custom passes.

## Materials and shader/pipeline assets

`ShaderAsset2D` owns the portable GLSL ES 300 vertex/fragment source contract. `MaterialPipelineAsset2D` describes immutable vertex layouts, bind-group layout, blending/depth state and target formats.

`Material2D` compiles retained shader modules and the RHI render pipeline once. `MaterialParameterBlock2D` is immutable CPU state. `MaterialBinding2D` creates retained uniform buffers/bind groups once and applies its own material pipeline plus bind group during a draw.

Portable material uniform blocks are required to be 16-byte aligned for the engine's std140 contract. Texture parameters use explicit retained texture/sampler handles; binding validation rejects missing, duplicate or kind-incompatible parameters instead of silently substituting defaults.

## Public GPU draw extensibility

`Engine2DBuilder.AddRenderFeature(Func<RenderFeature2D>)` registers a factory, not a singleton. Every `EngineRenderer2D` owns its own feature instances and their retained GPU resources.

`RenderFeature2D` exposes deterministic insertion points around the built-in primitive families. `OnPrepare` runs before the graphics pass. `OnRecord` receives the active `RhiRenderPassEncoder2D` and is invoked only inside the unified pass. Enabling/disabling a feature raises renderer invalidation.

The unified queue order for equal global layers is:

1. custom `BeforeSprites`;
2. sprites;
3. custom `AfterSprites`;
4. tilemaps;
5. custom `AfterTilemaps`;
6. shapes;
7. custom `AfterShapes`;
8. vectors;
9. custom `AfterVectors`;
10. text;
11. custom `AfterText`.

`UnifiedRenderStatistics2D` counts custom feature packets and draw calls. Encoder counters are readable before `Finish()`, so custom draw contribution is measured without adding a second command recorder.

## Stage 10.6 — retained sparse Tilemap 3.0

### K-sized chunk publication

`Tilemap2D` now queues chunks only when they transition clean -> dirty. `PublishChanges()` consumes that queue and publishes only K dirty chunks. Removal retirement uses the same queue and stale queue entries are skipped safely.

`QueryArea` traverses the layer's sorted sparse row/column chunk index. It no longer enumerates every numerical chunk coordinate in the requested rectangle.

The sparse index removal path was corrected so deleting a chunk also removes its row/column entries; otherwise massive-world queries could retain ghost coordinates.

### Incremental TileSet dependencies

`TileSet2D` publishes a bounded versioned change journal. `TilemapRenderer2D` keeps a reverse `tileId -> retained chunk keys` dependency index. A change to one tile definition marks only retained chunks that actually reference that tile ID as `DefinitionDirty`. A history gap intentionally falls back to a full definition capture, not to a different renderer.

### O(1) retained chunk LRU

Retained GPU chunk caches are tracked by a linked-list LRU. Touch/move is O(1), retained bytes are maintained incrementally, and eviction no longer scans the complete cache to locate an oldest chunk. The reverse tile dependency index is updated on rebuild/eviction.

`TilemapChunkStreamer2D` uses a lazy `PriorityQueue` for the hard resident-budget eviction path, replacing repeated oldest-chunk scans. Stale queue entries are discarded by comparing the recorded touch generation against current resident metadata.

### GPU tile animation

`TileAnimation2D` is part of `TileDefinition2D`. Tile instances now use a 72-byte ABI containing animation rate/UV step/frame metadata. Frame selection and texture-array layer offset are computed in the tile vertex shader from `RhiFrameContext2D.ElapsedSeconds`; animated tiles do not require per-frame CPU chunk rebuilds.

The renderer validates animated texture-layer ranges against the actual texture-array layer count. Invalid content fails rather than sampling an unrelated layer.

### Staggered and hexagonal projections

`TilemapProjectionKind2D` now includes `StaggeredIsometric` and `Hexagonal`, with `TilemapProjectionParameters2D` carrying stagger axis/index and hex side length. Projection, world->tile picking, bounds and large-world rebasing preserve global row/column parity.

Non-affine staggered/hex paths do not pretend that the old affine `WorldToTileOffset64` inverse is valid. `TilemapLargeWorldController2D` and render-origin rebasing use the generalized projection contract.

Tiled JSON import recognizes orthogonal/isometric/staggered/hexagonal maps, external tileset references, object-layer metadata and image-layer metadata. External tileset files are intentionally returned as references for offline/tooling resolution rather than fetched by the runtime importer.

Tiled per-tile 60/120-degree hex rotation is not representable by the current three-flag tile transform ABI. Hex GIDs carrying either rotation bit therefore fail explicitly. Outside hexagonal maps the reserved bit 29 is cleared/ignored as metadata, while the diagonal transform keeps its non-hex meaning.

## Compiled sparse-world streaming

`CompiledTileChunkAsset2D` defines the `A2DCHK3` shipping container. It stores one chunk as RLE `TileCell2D` runs with chunk-size/cell-count metadata and an FNV-1a payload integrity hash. Decode rejects malformed runs, invalid transform bits, mismatched chunk sizes and integrity failures.

`ICompiledTileChunkSource2D` abstracts package/HTTP/cache/file storage. `CompiledTileChunkProvider2D` implements the two-phase `ITileChunkResidencyProvider2D`: `QueryChunkDescriptorsAsync` returns only sparse coordinate/version metadata, and `LoadChunkAsync` performs I/O/decode only for missing or changed chunks selected by the streamer's `MaximumLoadsPerUpdate` budget. The provider keeps a sparse manifest index of `(layer, chunk coordinate) -> asset key/version`, so warm resident chunks do not reread A2DCHK3 bytes.

The runtime therefore does not parse Tiled JSON or source image/font authoring formats on the render path. Source-format import remains tooling/dev functionality; shipping worlds can use compiled chunks.

## Large-world origin management

`Tilemap2D.TryRebaseRenderOriginNear` rebases only when the focus exceeds a chunk threshold, always to a chunk-aligned tile coordinate. It returns the local delta so callers can shift companion world-space systems consistently. Coordinate arithmetic uses overflow-safe wide comparisons.

Sparse storage permits chunk coordinates far beyond what can be represented precisely as one global float position. Rendering still uses a local floating origin, so applications should rebase before the camera's local float precision becomes unacceptable.

## Demo/diagnostics

`Stage101102UnifiedEngineDemo2D` is now the Stage 10.1–10.6 shared Desktop/Browser scene. It exercises:

- one unified graphics pass per view;
- sprite/tile/glyph texture arrays;
- Text 3.0 retained cache invalidation;
- a `Material2D` rendered by a `RenderFeature2D` inside the unified pass;
- shader-selected tile animation;
- sparse remote tile chunks at billion-scale tile coordinates.

`MainView` logs custom feature draw counts and tilemap upload/chunk statistics to `logs/avalonia2d-stage10.jsonl`.

## Validation status

Highest static gate:

```bash
node eng/validate-stage105106.mjs
```

The archive-generation environment has no executable .NET SDK/Roslyn and no physical GPU. The static cascade cannot prove C# compilation, xUnit execution, OpenGL/WebGL2 shader/runtime correctness or hardware performance. On a machine with the pinned SDK, run the commands in `VALIDATION.md` and exercise the canonical demo on both required backends.

## Deliberate remaining limitations

- Tiled external tileset references are metadata only in the runtime importer; resolving/fetching source tileset files belongs to offline tooling/importer plugins.
- Per-tile hex 60/120-degree rotations are fail-fast until the tile transform/geometry ABI can represent them exactly on both OpenGL and WebGL2.
- RenderGraph pooling is portable retained handle reuse, not backend-specific buffer suballocation. Backend heap/suballocation work should only be added if it has an equivalent supported contract on required targets.
- Physics still has the Stage 9.7 one-point manifold/pair-rebuild limitations. The next implementation target is Stage 10.7.

## Next stage

Stage 10.7: Physics 3.0 and simulation scaling — persistent two-point manifolds with feature IDs, retained incremental broadphase pair management, islands/sleep propagation, fuller rotational CCD/TOI, data-layout/SIMD work and browser worker/thread simulation only where the host capability contract is satisfied.
