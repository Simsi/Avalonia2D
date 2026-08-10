# Stage 11.7 / 11.8 — GPU resources and subsystem convergence

Checkpoint: **0.1.0-alpha.11.8**.

## Stage 11.7 — GPU Resource / Material / Texture Architecture 6.0

### Texture-array residency is physical, not logical

`TextureAtlas2D` no longer lets the first logical page reserve the complete hardware array-layer limit. `TextureAtlasOptions2D.MaximumArrayPoolBytes` is a hard physical pool ceiling and `ArrayLayersPerPool` is an optional secondary cap. Pool layer count is derived from page dimensions, configured mip count, hardware array-layer limits and the byte ceiling.

`TextureAtlasStatistics2D` now exposes `ResidentArrayLayers` and `ResidentGpuBytes`. These values describe actual allocated array layers, rather than active logical pages. Empty array pools are destroyed immediately when their final logical page is released. This makes texture-budget admission and diagnostics correspond to physical GPU allocation.

The asset texture manager uses `GpuMutable` atlas arrays. The decoded/compiled asset is the authoritative CPU source, so RHI does not retain a second full texture-array mirror. On GPU context invalidation the manager marks shared GPU content dirty, asynchronously reloads authoritative assets, and repopulates the same retained atlas regions. This is GPU resource reconstruction, not a software renderer fallback.

`TextureAssetManager2D` performs hard admission before a new physical array pool is allocated. It evicts zero-reference resident assets by LRU stamp until `current physical bytes + required physical bytes <= GpuBudgetBytes`. If no legal eviction exists it throws `TextureResidencyBudgetException2D`; it never silently overcommits and never falls back to CPU rendering. Statistics include `BudgetAdmissionFailures` and `GpuRestores`.

### Material parameter tables

`Material2D` canonicalizes parameter blocks by binding and content. Structurally equal `MaterialParameterBlock2D` instances share a retained bind group and one GPU parameter table. Uniform blocks are packed into one `GpuMutable` buffer with offsets aligned to the active device `UniformBufferOffsetAlignment` (or a conservative 256-byte pre-device value). Texture/sampler bindings participate in the structural signature.

`MaterialBinding2D` is now a lightweight lease over cached immutable GPU resources. Disposing a lease does not destroy and recreate the bind group on the next identical use. Zero-lease parameter tables are retained with bounded LRU eviction. `MaterialStatistics2D` reports cache hits/misses, active leases, packed uniform bytes and GPU restore uploads.

Because the immutable `MaterialParameterBlock2D` already owns the canonical uniform bytes, the packed RHI buffer uses `GpuMutable` residency. On context invalidation `Material2D` repopulates it from the parameter block instead of retaining duplicate RHI bytes.

### Precision-aware compiled visual animation

The legacy/general `GpuAnimationTextureCompiler2D` now has explicit `GpuAnimationPrecision2D` policy. `Auto` keeps bounded Tint/Opacity-only clips in `Rgba8Unorm`, but promotes transform/general tracks to normalized `Rgba32Float`. The existing min/range reconstruction shader remains valid for both formats, while transform clips no longer lose sub-pixel or large-range precision to eight-bit quantization.

`GpuAnimationTexture2D` itself uses `GpuMutable` residency. Its compiled asset bytes are already authoritative, so context recovery rewrites GPU layers from that asset rather than keeping a second RHI retained copy. The canonical Stage 11.2 sprite visual-animation system remains float-based and unchanged in its zero-steady-CPU playback contract.

## Stage 11.8 — renderer subsystem convergence

### Vector geometry

`VectorPath2D` now has a retained flatten cache keyed by path revision and tolerance. Repeated fill/stroke preparation of an unchanged path reuses flattened contours instead of rebuilding `List<>`/array geometry. Path mutations invalidate the cache explicitly. `Revision`, `FlattenCacheHits` and `FlattenCacheMisses` expose the behavior for diagnostics/tests.

Path authoring also removes a hidden O(N²) scan: first-subpath compatibility bookkeeping now tracks subpath count incrementally instead of rescanning the entire command stream after each line/curve command.

Tessellation remains CPU geometry preparation; rasterization remains GPU-only. No bitmap/vector CPU raster fallback was added.

### Lighting dense retained submission

`LightingCompositor2D` no longer submits `LightStore2D.SlotHighWater` instances containing holes. It maintains retained store-slot ↔ dense-GPU-slot mappings. Add/update is an O(1) dense patch; removal swaps the final dense light into the hole and patches one GPU slot. The instanced draw uses `_denseCount`, while camera visibility remains GPU-biased in the light-volume shader.

`LightingStatistics2D.CompactedSlots` reports the source high-water slots eliminated from GPU submission. This reduces vertex work and instance bandwidth after light churn without changing public light handles or forcing store compaction.

### RenderGraph transient resource pool

`RenderGraphResourcePool2D` now reports texture/buffer reuse hits, misses and evictions through `RenderGraphResourcePoolStatistics2D`. Reducing `MaximumRetainedBytes` trims only enough free physical resources to satisfy the new ceiling instead of destroying the complete cache. Releasing a resource can similarly trim older free allocations to admit it without exceeding the hard retained-byte budget.

Within-graph lifetime aliasing and exact cross-graph compatibility remain unchanged. The pool still never substitutes an incompatible texture/buffer shape or residency.

### Existing converged GPU paths retained

- Shape primitives remain analytic/instanced GPU rendering with sparse retained uploads.
- Text keeps shaping/layout caches, retained glyph instances and GPU SDF/MSDF rasterization.
- Tilemaps keep dirty-chunk publication plus resident chunk count/byte budgets and streaming LRU controls.
- GPU particles remain transform-feedback simulation/rendering without CPU particle simulation fallback.
- RenderGraph still performs logical lifetime aliasing before the cross-frame physical pool is consulted.

Stage 11.8 deliberately optimizes confirmed hot paths instead of moving deterministic gameplay physics or raster work to CPU/GPU merely to change utilization percentages.

## Breaking/API notes

This is pre-1.0 and intentional breaking changes are allowed. New public diagnostic/resource types are `MaterialStatistics2D`, `RenderGraphResourcePoolStatistics2D`, `GpuAnimationPrecision2D`, and `TextureResidencyBudgetException2D`. Existing Tier-1 API freeze is unchanged; the all-public inventory is regenerated for the checkpoint.

`TextureAtlasStatistics2D` and `TextureAssetManagerStatistics2D` positional records gain physical-residency/recovery fields. `VectorPath2D` and `LightingStatistics2D` gain diagnostic members. Material binding ownership changes from per-binding GPU ownership to cached leases.

## Validation status

The packaging environment has no executable .NET SDK/Roslyn, GLSL driver compiler or physical GPU. `eng/validate-stage117118.mjs` therefore validates source architecture, successor contracts, public API inventory and JavaScript/WebGL syntax. Release builds, xUnit and real Windows/OpenGL + Browser/WebGL2 measurements remain mandatory external gates.
