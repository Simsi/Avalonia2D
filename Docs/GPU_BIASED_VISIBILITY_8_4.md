# Stage 8.4 — GPU-biased visibility, persistent ordering and massive sprite rendering

Stage 8.4 removes camera movement from the O(N-visible + sort) sprite-planning path. The renderer now owns one camera-independent retained master order for every renderable sprite. Camera views select coarse ordered ranges from a persistent hierarchy and the GPU rasterizer clips individual sprites inside surviving ranges.

This stage intentionally prefers a little extra GPU overdraw to repeated CPU culling/sorting. The portable baseline remains instanced rasterization available on both desktop OpenGL and Browser WebGL2; there is no software/Canvas2D/WebGL1 or CPU rendering fallback.

## 1. Previous CPU path

Before Stage 8.4, a camera-version change rebuilt each view. `SpriteSpatialIndex2D` first produced candidate sprite slots, each candidate was tested against the camera bounds, and the visible set was radix-sorted by strict layer/order/stable-sequence semantics. Even after Stages 8.1–8.3 made simulation deltas, retained uploads and RHI work proportional to K dirty items, pan/zoom could still make the render planner proportional to the complete visible population.

That behavior is especially wasteful for retained scenes: camera movement changes neither world draw order nor sprite instance data.

## 2. Camera-independent master order

`SpriteRenderPlanner2D` now keeps `MasterOrderState` with a persistent global order:

- `Slots` maps each retained output to the source sprite slot;
- `OutputIndexBySlot` maps K dirty sprite slots directly back to retained GPU outputs;
- `Instances` is the camera-independent instance array uploaded to the retained frame-in-flight GPU mirror;
- texture/sampling/blend/shader arrays carry retained batch metadata;
- `PlanVersion` changes for K-sized instance/batch patches;
- `StructureVersion` changes only when the retained layout/order topology must be rebuilt.

A global strict radix sort is performed only when structure is actually invalidated: bootstrap, create/destroy, renderability topology changes, layer/order changes, or reorderable-group mutations that can change relative output positions. Camera changes never invoke that sort.

Transform, color, UV and compatible material mutations update the existing master output directly. The Stage 8.2 patch list therefore remains K-sized and uses the same output indices regardless of which camera is rendering.

## 3. Persistent ordered render chunks

The global order is partitioned into contiguous `RenderChunkState` ranges. A chunk never changes draw order: it is a slice of the retained master output array.

Chunk boundaries use two limits:

- `RenderChunkTargetSize` caps the nominal number of sprites in one range;
- `RenderChunkMaximumExtent` prevents a range from growing across an excessively large world-space area while it is initially partitioned.

The defaults are 256 sprites and 1024 world units. The 100k showcase uses 1024 sprites / 8192 world units deliberately to bias camera motion farther toward GPU clipping and fewer CPU chunk operations. These values are policy, not backend fallback switches.

Each chunk stores:

- one coarse world-space union bound;
- its contiguous master `Start`/`Count` range;
- retained batch spans for texture/sampling/blend/shader transitions.

Transform/node mutations rebuild only the bounds of chunks touched by K changed outputs. Texture/material mutations rebuild only the touched chunks' batch metadata when they do not require a structural reorder.

## 4. Retained chunk hierarchy

Chunks are indexed by a balanced binary hierarchy whose leaves preserve master-order chunk indices. Internal nodes store union bounds. Camera culling traverses this hierarchy and rejects complete ordered subtrees when their bounds do not intersect the camera world bounds.

Traversal is allocation-free after high-water capacity is reached. Right children are pushed before left children so surviving leaves are emitted in exact master order.

The hierarchy is not a replacement for the existing fine/coarse sprite spatial index. The sprite spatial index remains useful for point picking and mutation-local spatial metadata. The render camera path no longer performs a per-sprite spatial query.

## 5. GPU-biased clipping

If a chunk intersects the camera, Stage 8.4 submits the whole chunk's retained instance ranges. Sprites in that chunk that are individually off-screen are rejected by the normal GPU viewport/clip/rasterization pipeline.

Consequences:

- CPU cost follows hierarchy-node tests + surviving chunk/batch spans, not every visible sprite;
- a camera move does not rewrite the instance buffer;
- strict draw order remains exact because chunks are contiguous master ranges;
- `SubmittedSprites`/`VisibleSprites` in the current statistics contract represent coarse GPU candidates, not an exact per-sprite CPU-visible set;
- `CulledSprites` is the number rejected at chunk granularity. Additional individual candidates can still be clipped by the GPU.

This semantic distinction is displayed explicitly in the Stage 8.4 demo as `retained logical / GPU candidates` and `chunks hit/total/tests`.

## 6. Multiple cameras share one retained instance mirror

The retained instance layout no longer depends on camera visibility. `SpriteRenderer2D` therefore configures `RetainedSpriteInstanceBuffer2D` for one logical view mirror and all render views use that same camera-independent frame-in-flight storage.

Per-camera state now consists of camera uniforms plus selected chunk/batch ranges. Two or more cameras do not multiply retained sprite GPU storage by the number of views.

A structural master rebuild invalidates the shared frame-in-flight mirrors. A K-sized data mutation is broadcast once to those mirrors. After the relevant frames-in-flight have been warmed, camera-only pan/zoom requires zero sprite-instance upload bytes.

## 7. Command recording reduction

Sprite batches already merge adjacent identical states across selected chunks. Stage 8.4 also avoids emitting a redundant `SetBindGroup` command when consecutive draw batches resolve to the same texture/sampling/uniform bind group. Pipeline state remains independently cached.

## 8. Correctness invariants

The following invariants are required:

1. Camera motion cannot change `StructureVersion` or emit sprite instance patches.
2. Camera-only motion reports zero ordering time after the master order has been built.
3. A transform/color K mutation patches the same K retained output indices unless a true topology mutation occurs.
4. Layer/order/create/destroy/renderability topology changes use the explicit structural path and preserve strict order exactly.
5. Reorderable batch groups retain their established group/layer ordering semantics.
6. Chunk hierarchy traversal emits leaves in master order.
7. A chunk bound must contain every member sprite bound; false positives are allowed, false negatives are not.
8. Multi-view rendering shares retained instance storage but retains independent viewport/camera uniforms.
9. Stage 8.1 skipped-publication history, Stage 8.2 direct patches and Stage 8.3 typed RHI streaming remain active.
10. OpenGL and WebGL2 execute the same retained/chunk semantics without CPU rendering substitutes.

## 9. Tests and benchmarks

`Stage84GpuBiasedVisibilityTests` covers:

- camera movement without ordering rebuild or instance patches;
- transform mutation as a direct master-instance patch;
- explicit structural reorder semantics;
- spatially distant ordered sprites splitting into independent GPU-clip chunks;
- allocation-free camera planning after hierarchy warm-up;
- shared retained frame-in-flight storage across multiple cameras;
- zero sprite-instance uploads on camera-only movement after frame-mirror warm-up.

`RunMassiveCameraChunkCulling()` measures camera-only planning at 100,000, 250,000 and 1,000,000 logical sprites. It reports elapsed time, managed allocation, hierarchy tests, submitted chunks, GPU candidates and ordering time. Camera-only iterations fail immediately if they unexpectedly change retained structure or produce patch indices.

## 10. Runtime diagnostics

The Desktop structured log is:

`logs/avalonia2d-stage84.jsonl`

`Performance.Frame` now includes:

- `spriteRetained` — global retained logical sprites;
- `spriteChunks` — persistent render chunk count;
- `spriteChunkHits` — chunks submitted across views;
- `spriteChunkTests` — hierarchy bounds tested across views;
- `gpuCandidates` — coarse sprite candidates sent to GPU rasterization;
- `chunkCullMs` — time attributed to camera chunk selection;
- `orderingMs` — expected to remain zero on camera-only frames.

Existing publication, upload, RHI delta/prepare/execute and allocation counters remain in the same log so a runtime regression can be localized without a new instrumentation build.

## 11. Acceptance targets

On the 100k primary showcase after bootstrap/frame-mirror warm-up:

- continuously panning/zooming must not cause a master order rebuild;
- `orderingMs` should stay at or extremely near zero on camera-only frames;
- `UploadedInstanceBytes` should remain zero when only the camera changes;
- managed record allocation should remain at steady-state zero/high-water noise rather than scale with sprite count;
- chunk tests should be substantially smaller than logical sprite count for spatially coherent scenes;
- GPU candidates may exceed the exact on-screen sprite count by design;
- no `SpriteHistoryGap`/`SpriteFullRebuild` may appear under normal 120/240 Hz simulation vs 30/60 Hz rendering.

The 250k/1M cases are benchmark/acceptance workloads rather than the default interactive demo population to avoid forcing a large startup allocation on every demo launch.

## 12. Known trade-offs and next stage boundary

Order-preserving chunks optimize the common spatially coherent scene. Pathological strict order that alternates very distant world regions can produce many small chunks or broad hierarchy nodes. This is still correct and never falls back to per-sprite CPU rendering; it can reduce culling efficiency. Long-running extreme transform migration can similarly make a stable chunk bound conservative until a future structural repartition policy is introduced.

Stage 8.5 may redesign the public scene/entity API only after real Windows/OpenGL and Browser/WebGL2 measurements confirm this retained scene-scale CPU architecture. It must not reintroduce camera-dependent instance layouts or hidden O(N) convenience paths.
