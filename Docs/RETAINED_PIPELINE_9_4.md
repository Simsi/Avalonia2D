# Stage 9.4 — Retained GPU Pipeline & Material/Batching 4.0

Stage 9.4 optimizes the retained path built by Stages 8.2–9.3 without introducing object-per-sprite material state or a second rendering abstraction.

## Dirty tracking

The old retained `bool[] + int[] + Array.Sort(K)` dirty-index path is replaced by `DirtyIndexSet2D`, a two-level bitset. The first level stores one bit per retained instance; the second level identifies non-empty first-level words. Dirty indices are enumerated monotonically using trailing-zero scans, so upload ranges are emitted already sorted. Clearing touches only dirty words. Sprite, Text and Shape retained upload paths use this mechanism.

This removes `K log K` dirty-index sorting and substantially reduces dirty bookkeeping memory at large sprite counts. Adjacent/nearby dirty instances are coalesced into bounded buffer-update ranges.

## Global-layer-safe batching

`SpriteBatch2D` carries the global layer. Chunk batch construction and visible-batch merging split on layer even if texture/filter/blend/shader state is otherwise identical. Explicit reorderable sprite groups are still confined to the same global layer and authored batch group. Therefore state reduction cannot silently alter cross-layer compositing.

Existing persistent pipeline/bind-group caches remain the material state table. Stage 9.4 intentionally does not allocate a high-level material object per sprite: sprite material state stays compact in the retained SoA descriptors and is resolved to persistent GPU pipeline/bind keys.

## Multi-camera retained reuse

`EngineRenderer2D` prepares each retained family once and then records N views. Sprites explicitly use retained mirror slot 0 for every camera because the master instance data is camera-independent; only visibility spans and camera uniforms differ. Shape/Text share retained instance buffers and use view-specific uniform slots. Tilemaps reuse retained chunk GPU caches between views.

## Prepared-state layer scheduling

The high-level renderer does not scan all Sprite/Text/Shape scene records just to discover render layers. After each retained family prepares the exact state for the current view, it exposes its active layer runs/batches to `EngineRenderer2D`. The coordinator de-duplicates that compact set together with tilemap layers and sorts only the resulting unique global layers. This keeps ordinary schedule work proportional to active layer/batch structure rather than scene object count and prevents an ordering publication from being observed by the schedule before the corresponding retained renderer has prepared it.

## Node-to-instance patch indexing

Shape and Text transform patching use flat retained head/next arrays (`node slot -> first retained item -> next`) rather than `Dictionary<int,List<int>>`. Rebuilds therefore avoid object-per-node list allocation, while a World change journal entry walks only retained instances/blocks attached to the changed node slot. Transform-only publications remain K-sized and do not relayout text or retessellate analytic shapes.

## Memory controls and counters

`EngineRenderer2D.TrimRetainedMemory()` compacts Sprite/Shape/Text retained capacities to the current logical working set. `UnifiedRenderStatistics2D` reports retained GPU bytes, dirty-tracking CPU bytes, upload bytes, draw/batch counts and sprite pipeline/texture transitions. The canonical Stage 9.4 demo exposes these counters.

The intended steady-state contract is near-zero managed allocation for unchanged/camera-only frames after warm-up. Ordering/topology changes may rebuild retained metadata; transform-only changes should remain K-sized. Hardware acceptance for 10k/100k/1M workloads still must be measured on Windows/OpenGL and Browser/WebGL2 because the archive environment has no .NET SDK or real GPU context.

### Bounded sparse upload fan-out

Shape and text patching cap sparse dirty upload fan-out at 256 ranges. If fragmentation exceeds that bound the renderer performs one contiguous retained-buffer refresh instead of issuing an unbounded number of RHI writes. This is a bandwidth/driver-call tradeoff, not a CPU-rendering fallback.
