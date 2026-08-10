# Stage 11.3 / 11.4 — Sprite/Unified Renderer 4.0 + Visibility/Culling 4.0

Checkpoint: **0.1.0-alpha.11.4**

## Stage 11.3 — direct prepared-layer dispatch

`SpriteRenderPlanner2D` now builds `SpriteLayerBatchSpan2D[]` once when a view's visible batch stream is rebuilt. Every span stores the layer plus its contiguous `[FirstBatch, BatchCount]` range. `UnifiedRenderQueue2D` carries the prepared sprite-layer ordinal in `UnifiedRenderPacket2D.SourceIndex`; `EngineRenderer2D` groups consecutive sprite-only ordinals and records them with `SpriteRenderer2D.RecordPreparedLayerRun(...)`. `RecordPreparedLayerAt(...)` is the one-layer wrapper. The canonical unified path therefore performs no layer→batch scan.

Compatibility layer-addressed recording remains internal and uses an allocation-free binary search rather than the previous full batch scan. It is not the canonical EngineRenderer path.

Before unified-pass recording, `SpriteRenderer2D` compiles each visible batch into `PreparedSpriteDraw2D`: resolved pipeline, bind group and retained instance-buffer byte slice. Inside one consecutive sprite-only run, adjacent prepared batches with the same pipeline/bind and contiguous instance slices are emitted as one instanced draw even when the logical layer changes. This is painter-order safe because there is no intervening producer and instance order is unchanged. Any Tilemap/Shape/Vector/Text/custom packet terminates the run and invalidates the preserved sprite state conservatively.

Fragmentation telemetry is exposed on `SpriteRendererStatistics2D`: prepared layer spans, singleton batches, largest batch, average sprites per batch and batch-fragmentation ratio. The Stage 11 observatory records these fields in every frame sample.

A static-vs-animated shader split was intentionally **not** added without hardware evidence. Stage 11.2 keeps one canonical shader so animation state does not create a new batch discriminator.

## Stage 11.4 — exact retained chunk bounds with logarithmic refit

The old moving-sprite policy only expanded `RenderChunkState.Bounds`. It was culling-correct but accumulated historical motion and could make a long-running chunk permanently visible.

Each render chunk now owns a range inside flat master arrays `ChunkItemBoundsTree` / `ChunkItemBoundsOccupied`. A structural repartition builds a local power-of-two aggregate tree. Moving one sprite calls `RefitChunkBoundsLeaf`: one leaf is replaced and only its ancestors are recomputed. Propagation stops early when an aggregate ancestor is unchanged. The chunk root therefore expands **and shrinks** in `O(log C)` worst case, where `C` is chunk population. The existing outer chunk hierarchy is refit once per dirty chunk and also stops propagating once its parent aggregate is unchanged.

The flat allocation avoids one bounds-tree object/array pair per chunk. Total retained tree memory scales with sprite population rather than object count.

Camera-only frames still traverse only the outer chunk hierarchy and submit whole retained chunks; there is no per-sprite CPU visibility scan and no CPU fallback. Exact local trees are used to maintain exact chunk roots, not to turn the renderer back into fine-grained CPU culling.

## Instance patches vs view-layout invalidation

`MasterOrderState.PlanVersion` remains the retained GPU-instance mutation version. Stage 11.4 adds `ViewVersion`, which advances only when chunk visibility roots or batch topology actually change (or on structural rebuild).

This matters for sparse updates. Color/UV changes, texture-array-layer-only changes, and transform changes that stay inside the same aggregate chunk root, still deliver K-sized GPU instance patches but reuse the cached camera visibility, layer spans and batches. They report `SpatialQueryMilliseconds == 0` on the reused view path. A transform that moves a chunk root refits the outer hierarchy and rebuilds only that view's chunk selection; it still does not reorder the retained master.

## Diagnostics

New `SpriteRendererStatistics2D` counters:

- `PreparedLayerSpanCount`
- `SingletonBatchCount`
- `LargestBatchSize`
- `AverageSpritesPerBatch`
- `BatchFragmentationRatio`
- `ChunkBoundsRefitLeaves`
- `ChunkBoundsRefitNodes`

These are copied into `PerformanceFrameSample2D`, exported in diagnostic schema `Avalonia2D.PerformanceObservatory/2` / JSONL, shown in the demo status panel and periodic `Performance.Frame` structured logs.

## Regression coverage

`Stage113114RendererCullingTests` covers direct contiguous layer spans, exact chunk-root shrink after a distant sprite returns, logarithmic sparse refit, reuse of cached view visibility while still delivering a GPU patch for an interior transform, the retained GPU patch required by a texture-array layer-only mutation, and a 64-cycle moving-world soak proving that historical distant positions do not accumulate in chunk visibility.

## External validation still required

This packaging environment has no executable .NET SDK/Roslyn or physical GPU. The source/Node/JS gates can be run here, but the owner/CI must run managed build/xUnit and Windows/OpenGL + Browser/WebGL2 captures. For runtime regressions, provide `logs/avalonia2d-stage11.jsonl` and the Stage 11 diagnostic bundle.
