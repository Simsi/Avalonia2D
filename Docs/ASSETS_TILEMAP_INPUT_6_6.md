# Stage 6.6 — Production assets, massive tilemaps, streaming, input and picking

Version: `0.1.0-alpha.6.6`  
Avalonia: **11.2.5 exact pin**

Stage 6.6 implements revised roadmap points 5 and 6 on top of the Stage 6.4 RHI/render-graph/Sprite Renderer 2.0 foundation. The rendering contract is still GPU-only on Desktop OpenGL and Browser WebGL2; asset decoding, file/network I/O, map import and spatial bookkeeping are CPU preprocessing and never substitute CPU rasterization for a GPU path.

## 1. Asset architecture

`Avalonia2D.Resources.Assets` is the backend-neutral CPU asset layer.

- `AssetHandle2D<T>` is a typed manager/index/generation handle. Stale generations fail deterministically.
- `AssetContentId2D` is SHA-256-derived content identity used for cross-key deduplication.
- `AssetManager2D` owns provider order, importer registration, in-flight request coalescing, content cache, refcounts, pinning, CPU byte budget, LRU eviction and source invalidation.
- Concurrent loads for the same `(type,key)` share one in-flight operation.
- Distinct keys that resolve to identical content and type share one imported value.
- Provider change notifications invalidate key mappings without mutating an object currently held by a caller.
- CPU budgets are explicit and validated; only zero-reference, non-pinned entries are eligible for LRU eviction.

Built-in providers:

- `MemoryAssetProvider2D` — generated/runtime/test content and deterministic hot reload.
- `HttpAssetProvider2D` — asynchronous `http`/`https` loading suitable for browser and desktop.
- `EmbeddedAssetProvider2D` — assembly resources.
- `FileAssetProvider2D` — desktop-only root-scoped async file reads plus `FileSystemWatcher`; construction fails explicitly in browser builds.

No provider performs GPU work.

## 2. Texture decode and GPU residency

`TextureAssetImporter2D` is intentionally independent of Avalonia bitmap APIs. This prevents a platform-decoder fallback from silently changing behavior between Desktop and Browser.

Supported portable formats in this milestone:

- PNG: non-interlaced, 8-bit grayscale/RGB/indexed/grayscale-alpha/RGBA, all PNG row filters, palette alpha and `tRNS` for grayscale/RGB/indexed images; chunk CRCs are verified.
- QOI: RGB/RGBA with header/colorspace/end-marker validation.
- `A2DRGBA8`: a deterministic raw RGBA8 engine format used by generated content/tests.

Unsupported encoded formats fail explicitly. There is no hidden Avalonia/Skia/software bitmap fallback.

`TextureAssetManager2D` separates CPU decode completion from GPU residency:

1. `LoadAsync` resolves and decodes through `AssetManager2D`.
2. A decoded image enters a bounded `ConcurrentQueue<PendingUpload>`.
3. Only `ProcessGpuUploads` may commit decoded content into a `TextureAtlas2D`; renderers call it from the RHI-owner frame path.
4. GPU content is deduplicated by `(content-id, texture policy)`.
5. Dynamic atlases are separated by sRGB/sampling/mipmap policy.
6. GPU residency has its own validated byte budget and zero-reference LRU eviction.
7. Hot reload keeps the old GPU region alive while a replacement decodes; the swap occurs only after the replacement becomes resident.

Dynamic atlas region eviction no longer allocates/uploads a zero-filled dead region. An invalid region cannot legally be sampled, and a future allocation fully overwrites its padded/extruded allocation. Empty atlas pages are destroyed by the atlas.

The provider/importer/typed-handle model is deliberately generic so the later Stage 7 font/glyph pipeline can use the same ownership, async loading, content identity and residency infrastructure rather than introducing a second asset system.

## 3. Tilemap data model

`Tilemap2D` is not a collection of `Sprite2D` instances.

- Global tile and chunk coordinates use signed `Int64` values.
- A layer stores only existing chunks.
- Valid chunk sizes are 16/32/64/128.
- Each existing chunk stores a dense cell array, which is appropriate inside a chunk and avoids object-per-tile overhead.
- `SetTiles` batches arbitrary mutations under one lock.
- `SetChunk` replaces a complete chunk under one lock for import/streaming paths.
- `ClearChunk` retires a complete chunk after the next publication.
- Static and dynamic chunk modes map to retained versus dynamic GPU-buffer usage.

### Publication

Every chunk owns three preallocated `TileCell2D[]` buffers. Simulation/import/streaming writes the working buffer. `PublishChanges()` switches only dirty chunks to a new immutable published buffer and copies into a non-leased next working buffer. Render snapshots acquire/release per-buffer leases.

Therefore:

- rendering never reads a concurrently-mutated cell array;
- a normal tile edit does not copy every chunk in the map;
- a removed chunk remains valid for an already-acquired render lease;
- publication fails explicitly if all three buffers are simultaneously leased instead of reusing mutable memory unsafely.

### Sparse visible lookup

Each layer maintains a sorted sparse row/column chunk index (`Y -> sorted X`). Camera capture performs binary lower-bound lookup into occupied rows/columns and enumerates only existing chunks intersecting the camera range. A zoomed-out camera therefore does not require walking every coordinate in a huge rectangular Int64 world.

### Large-world origin

`RenderOrigin` is an Int64 tile coordinate. GPU instance positions are generated relative to it. `RebaseRenderOrigin` returns the local-world delta that callers should apply to floating-point entities/camera state when rebasing. This keeps GPU/local float transforms close to the origin while preserving global tile identity at very large coordinates.

## 4. GPU tile renderer

`TilemapRenderer2D` implements `IRhiFrameSource2D` and uses the common RHI.

- One retained GPU instance buffer is owned per resident chunk cache entry; there is no sprite object per tile.
- A chunk rebuild occurs only if its published version, tile-set version or render origin changed.
- CPU instance scratch arrays and batch arrays grow geometrically and are retained.
- Tiles in a chunk are grouped by GPU texture/sampling state and drawn with instancing from one unit quad.
- GPU chunk cache is bounded by both `MaximumResidentChunks` and `MaximumRetainedChunkBytes` with cold-chunk eviction.
- `StaticRetained` and `DynamicInstanced` select appropriate buffer usage.
- Texture asset GPU uploads are processed before tile recording on the same RHI-owner path.

This milestone intentionally does not generate a giant world-wide GPU buffer. Per-chunk retention makes streaming, dirty rebuilds and residency eviction independent.

## 5. Sparse chunk streaming

`ITileChunkProvider2D` receives a `TileChunkRange2D` and a hard `maximumResults` budget. It returns only existing chunks plus a `Truncated` flag. The engine therefore does not require a dense `(minX..maxX)*(minY..maxY)` coordinate walk to discover sparse content.

`TilemapChunkStreamer2D` owns the streamed content of one layer and provides:

- `MaximumProviderResults`;
- `MaximumLoadsPerUpdate`;
- `MaximumResidentChunks`;
- `KeepAliveUpdates`;
- version-token-based reload avoidance;
- complete-query stale chunk eviction;
- hard resident-budget eviction;
- one `PublishChanges()` after a batch of chunk loads/removals.

When a provider marks a query truncated, omitted chunks are **not** interpreted as absent. This avoids destructive eviction caused by an incomplete desired set. The hard resident budget still applies.

`MemoryTileChunkProvider2D` is a deterministic sparse provider for generated worlds/tests. It maintains the same sorted row/column index pattern rather than scanning every stored chunk for a range query. File/database/network world providers can implement `ITileChunkProvider2D` without changing the renderer.

## 6. Spatial queries and picking

Tile queries read `PublishedCells`, not the mutable working buffer, so physics/picking and rendering reason about the same published world.

- point query / topmost tile pick;
- bounded area query with `maximumTileVisits` and explicit `BudgetExceeded` result;
- grid-DDA raycast;
- collision metadata on tile definitions;
- optional bit-packed per-tile alpha masks;
- topmost result follows visible layer order.

`SpriteRenderPlanner2D.TryPickWorldPoint` queries the retained sprite spatial index and uses the planner's actual `OutputIndexBySlot`, so picking observes real post-ordering draw order. Optional `SpriteAlphaMask2D` masks provide alpha hit testing without reading GPU textures back to CPU.

## 7. Multi-pointer input

`InputState2D` publishes mouse/touch/pen state in a fixed-capacity eight-pointer value snapshot. It does not allocate a dictionary/list per fixed step.

- positions, deltas, pressed/released edges and wheel values accumulate between publications;
- mouse remains resident for hover;
- touch/pen contacts are published through their release edge and then retired even when the platform never emits a final pointer-exit event;
- Avalonia control integration captures on pointer press and releases capture when buttons are up;
- `SpritePointerRouter2D` supplies hover enter/leave, press, release, drag and sprite-level capture, and retires terminal touch/pen state so long-running sessions do not accumulate pointer IDs.

## 8. Tiled JSON importer

`TiledJsonTilemapImporter2D` imports orthogonal JSON tile layers:

- finite layer data;
- infinite-map `chunks` arrays;
- nested group layers;
- visibility;
- horizontal/vertical/diagonal Tiled GID transform flags.

The importer performs batched tile writes and optionally publishes once at the end. TileSet entries must already correspond to global Tiled GIDs. Encoded/compressed layer payloads, external tileset files, object layers and image layers deliberately fail/skip according to the documented contract and belong in dedicated importer extensions; there is no silent conversion fallback.

## 9. Demo acceptance scenes

The Desktop/Browser showcase retains all Stage 6.4 sprite stress modes and adds:

- `Asset streaming + hot reload` — asynchronously decodes a generated texture, commits GPU residency on a render frame, swaps a tile definition only after residency, and allows source invalidation/reload from the UI.
- `Massive tilemap + picking` — renders 65,536 populated ground tiles plus sparse detail chunks and contains tiles at global coordinates ±1,000,000,000 to exercise the Int64 world representation. Left mouse/touch picking uses the published tile state.

HUD exposes visible/rebuilt chunks, visible tiles/draws, retained chunk GPU bytes, asset resident/pending counts, GPU estimate, upload/dedupe/hot-reload counters, pointer/pick state and RHI recording allocations.

Desktop structured log path: `logs/avalonia2d-stage66.jsonl`.

## 10. Invariants for later stages

Do not regress these contracts while implementing Stage 7+:

- Avalonia remains exactly 11.2.5 unless the owner explicitly changes that decision.
- GPU rendering has no Canvas2D/WebGL1/software-raster fallback.
- Async asset I/O/decode never performs GPU work from its continuation.
- GPU texture commits occur on the RHI-owner/render path.
- Invalid/non-resident texture asset handles fail explicitly; do not substitute the white texture.
- Tilemaps remain chunk/data-oriented; never create a `Sprite2D`/`Node2D` for every tile.
- Camera capture and streaming discovery remain sparse/bounded for huge worlds.
- Render/query consumers read published tile buffers, not working buffers.
- Large-world global identity remains Int64; local GPU transforms remain rebased floats.
- Pointer publication remains fixed-capacity/allocation-bounded.

## 11. Validation limitation

The delivery environment has Node.js but no .NET SDK and no physical OpenGL/WebGL2 context. `eng/validate-stage66.mjs` performs the full Stage 2→6.6 static/JavaScript contract cascade. Managed compile/xUnit and real Windows/Browser GPU execution must be run externally with `build.ps1`/`build.sh` in an environment that contains .NET 8.
