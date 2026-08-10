# Developer handoff — Stage 11.8.1 control/debug checkpoint

Current package/checkpoint: **0.1.0-alpha.11.8.1**. Stages **11.7 GPU Resource/Material/Texture Architecture 6.0** and **11.8 renderer subsystem convergence** are implemented on top of the previous **0.1.0-alpha.11.6** Stage 11.5/11.6 checkpoint. Historical Stage 10.9 API and Stage 10.10 production-hardening contracts remain active regression gates. Stage **11.9 Public API 2.0 + Assets/Serialization/Editor redesign** is next.

## Stage 11.8.1 control/debug pass — mandatory inherited context

This checkpoint is a corrective pass over **all Stage 11.1–11.8 source contracts**, not a new roadmap stage. The following defects were found and fixed and must not be reintroduced:

- Atlas admission near `MaximumPages` now estimates only the physical layers that the next pool can actually allocate. The old full-pool estimate could spuriously evict/fail when only one final layer remained.
- Runtime `GpuBudgetBytes` reductions enforce the physical hard-budget contract: zero-ref LRU residency is reclaimed first; a target below still-referenced residency is rejected without changing the configured budget. Existing asset atlases also update their future array-pool allocation cap, so lowering the manager budget cannot leave subsequent pools shaped for the old larger budget.
- Canonical GPU visual-animation state collapses released tail high-water, hysteretically shrinks CPU backing arrays, reuses the **lowest** free state slot through a min-heap, and does not mark unowned holes dirty during context reconstruction. This prevents transient large populations from pinning or immediately recreating oversized state textures.
- `VisualAnimationPlayer2D` event tracking uses an unwrapped playback cursor. A delayed event service reports every crossed loop in chronological order up to a 4096-loop safety bound; callback-triggered Stop/Seek/Play/Speed/Destroy mutations version the cursor so stale dispatch state cannot overwrite the rebase. First subscription/re-subscription rebases to the current playback instant, so unobserved history is never replayed. Incoming crossfade event accounting begins at authored `startTime`; visual property sampling remains GPU-only.
- `SpriteVisualAnimationGpuResources2D` queues **all** superseded clip/state texture handles until the renderer release point or disposal; repeated resizes/recompiles before release cannot orphan an older GPU allocation.
- The canonical sprite animation shader skips transform remapping for non-transform clips, shares precomputed pose/base trigonometry across corner mappings, and computes animated origin only for pixel snapping. Do not reintroduce unconditional duplicate `sin/cos`/origin work.
- `Material2D` tolerates leases that outlive disposal. `CreateBinding` and `Dispose` linearize on the same lifetime lock through lease construction/disposed publication, so no new GPU binding resources or lease can escape after teardown wins the race.
- `PerformanceObservatory2D.SimulationAverageMilliseconds` is now **exclusive non-publication/non-animation-event Engine.Step time**. Publication and visual-animation event service retain their own buckets. JSONL diagnostics allow named floating-point literals, so unavailable GPU timestamps cannot break logging.
- Stage 11.8 acceptance now explicitly protects retained/GPU-only Shape, Text, Tilemap and Particle paths instead of relying only on handoff prose.

Highest static gate: `node eng/validate-stage118-control.mjs`. It invokes `validate-stage117118.mjs` and the complete historical successor cascade.
Toolchain baseline remains SDK **8.0.100**, but `global.json` now uses `rollForward: major` so a developer machine with only a newer installed SDK (for example 9.0.306) can still build the `net8.0` solution. CI continues to install 8.0.100 explicitly for reproducibility. This fixes local `NETSDK1141` without changing the target framework or Avalonia version.


The previous RHI contract remains important context: sparse retained uploads use `WriteBufferRanges`, and the WebGL packet ABI is now **v6** with retained/predecoded command streams. Do not undo those paths while changing resource ownership.

Inherited checkpoint context remains authoritative: **Stage 11.1** added the performance observatory, **Stage 11.2** made canonical visual animation GPU-first, and **Stage 11.3** / Stage 11.4 removed repeated layer scans and introduced exact retained culling refits (`ChunkBoundsRefitNodes` remains the diagnostic contract). Stage 11.5/11.6 then removed RHI draw-path registry locks and added retained WebGL command reuse.

## Stage 11.7 implemented

### Physical texture-array residency

- `TextureAtlasOptions2D` adds `ArrayLayersPerPool`, `MaximumArrayPoolBytes` and `PageResidency`.
- Array-pool layer count is derived from hardware array-layer limits, the configured optional layer cap, actual page+mip byte size, remaining logical page capacity, and the hard byte ceiling.
- Validation rejects a pool budget that cannot hold even one configured page. The budget is therefore a real physical ceiling rather than an advisory value.
- `TextureAtlasStatistics2D` now reports `ResidentArrayLayers` and `ResidentGpuBytes`; capacity accounting no longer pretends that only used logical pages consume GPU array allocation.
- Empty physical array pools are destroyed as soon as their last logical page is released. Inactive pool slots are reused later without retaining stale GPU resources.
- `TextureAtlasPageAllocator2D.CanAllocate` provides non-mutating admission checks so the asset manager can know whether a new physical array is required before committing an upload.

### Asset GPU budget + restoration

- Asset-owned atlas arrays use `RhiResourceResidency2D.GpuMutable`. The asset pipeline is authoritative, so the RHI no longer keeps a second full byte-for-byte CPU texture mirror.
- `TextureAssetManager2D` performs hard physical admission with `EnsureBudgetForRegionLocked` before `AddRegion`. If additional physical array bytes do not fit, zero-reference resident assets are LRU-evicted until the request fits.
- If no legal eviction exists, `TextureResidencyBudgetException2D` is thrown. There is no CPU/software rendering fallback and no silent budget overcommit.
- `TextureAssetManagerStatistics2D` adds `BudgetAdmissionFailures` and `GpuRestores`.
- Context invalidation marks shared GPU content as needing restore and queues reloads from authoritative asset sources. Existing region handles are repopulated through `UpdateRegion`; this is GPU reconstruction, not fallback rendering.
- `EstimateGpuBytesLocked` now sums physical `ResidentGpuBytes`, so budget diagnostics and admission use the same quantity.

### Material parameter tables

- `MaterialParameterBlock2D` canonicalizes texture/uniform parameters by binding, computes a content signature, and can structurally compare equal blocks.
- `Material2D` caches structurally equal parameter blocks. `MaterialBinding2D` is a lightweight lease; identical bindings reuse one bind group and one packed uniform table instead of creating/destroying GPU resources per caller.
- Uniforms are packed into one buffer with every range aligned to `RhiDeviceLimits2D.UniformBufferOffsetAlignment`; before device capabilities are published, a conservative 256-byte alignment is used.
- Packed parameter buffers are `GpuMutable`. Canonical bytes already live in immutable `MaterialParameterBlock2D`, so context recovery repopulates the buffer rather than retaining a duplicate RHI mirror.
- Cache size is bounded; zero-lease tables are LRU-evicted when the cache exceeds the configured internal maximum.
- `MaterialStatistics2D` reports cached tables, leases, hits/misses, packed bytes and restore uploads.

### Precision-aware general GPU animation data

- Added `GpuAnimationPrecision2D { Auto, Normalized8, Float32 }`.
- `Auto` keeps Tint/Opacity-only clips in `Rgba8Unorm`; transform/general properties promote to normalized `Rgba32Float`, eliminating legacy eight-bit transform quantization.
- `GpuAnimationTextureAsset2D` exposes `Format` and `Precision`.
- `GpuAnimationTexture2D` is now `GpuMutable`; compiled asset bytes are authoritative and restore every array layer after context invalidation. The GLSL min/range reconstruction remains format-independent because both formats store normalized samples.
- Canonical Stage 11.2 sprite visual animation is still float-based and zero-steady-CPU; this change fixes the older/general GPU animation compiler rather than replacing Stage 11.2.

### Additional correctness fix

- Removed the duplicated `mipWidth` local declaration in `SpriteTextureRegistry2D.ValidateUpdate`, which was a latent managed compile failure in the inherited checkpoint.

## Stage 11.8 implemented

### Vector retained flattening

- `VectorPath2D` tracks a mutation `Revision` and caches flattened contours by exact tolerance bits + revision.
- `FlattenCacheHits` / `FlattenCacheMisses` expose reuse.
- Every mutating path command invalidates the cache.
- First-subpath compatibility bookkeeping uses `_subpathCount`; `HasSecondSubpath()` is now O(1) instead of rescanning the whole command stream after every line/curve command. Long path authoring no longer has this hidden O(N²) component.
- Tessellation remains CPU geometry preparation; rasterization remains GPU-only.

### Dense lighting submission

- `LightingCompositor2D` keeps `_storeToDense` and `_denseToStore` retained maps plus `_denseCount`.
- Published light handles/store slots remain stable. GPU submission is independently compacted.
- New/renderable light: append or update one dense slot. Removal/disable/zero-intensity: swap the final dense slot into the hole and patch at most one moved GPU instance.
- Light draw count is `pass.Draw(4, _denseCount)`, not store `SlotHighWater`; churn holes therefore do not consume vertex-instance work.
- `LightingStatistics2D.CompactedSlots` reports eliminated high-water slots. Camera/light-volume visibility stays GPU-biased.

### RenderGraph pool convergence

- Added `RenderGraphResourcePoolStatistics2D` with texture/buffer reuse hits, misses and evictions.
- Lowering `MaximumRetainedBytes` calls targeted `TrimToBudgetLocked` instead of destroying the entire free cache.
- Releasing a resource can trim only enough free allocations to admit the returned compatible allocation under the hard byte ceiling.
- Exact compatibility remains mandatory; no incompatible texture/buffer substitution was introduced.

### Existing subsystems retained

- Text: shaping/layout caching + retained glyph instance uploads + SDF/MSDF GPU raster remain canonical.
- Shape: analytic/instanced GPU primitives and sparse retained updates remain canonical.
- Tilemap: dirty chunk publication, `MaximumResidentChunks`, `MaximumRetainedChunkBytes`, streaming/LRU controls remain canonical.
- Particles: transform-feedback GPU simulation/rendering remains canonical; no CPU particle fallback.
- Physics intentionally remains deterministic CPU gameplay simulation.

## Tests / validation added

- `tests/Avalonia2D.Tests/Stage117118ResourcesSubsystemTests.cs` covers physical atlas pool bytes/release, material bind/table dedupe and alignment, animation precision selection, vector flatten-cache invalidation, dense lighting holes, and RenderGraph reuse/targeted trim.
- `eng/validate-stage117118.mjs` is the new highest successor gate. It runs Stage 11.5/11.6, WebGL syntax/module checks, Stage 11.7/11.8 source contracts, and all-public/Tier-1 API validation.
- Historical Stage 9.8/10.8 lighting gates now accept the dense Stage 11.8 successor instead of requiring the removed `SlotHighWater` draw expression.
- Top-level public API inventory is intentionally regenerated for the new Stage 11.7/11.8 diagnostic/resource types. Tier-1 inventory is unchanged.

## Breaking changes

Pre-1.0 breaking changes are intentional and should not be wrapped in compatibility fallbacks.

- `TextureAtlasStatistics2D` positional shape gains `ResidentArrayLayers` / `ResidentGpuBytes`.
- `TextureAssetManagerStatistics2D` gains `BudgetAdmissionFailures` / `GpuRestores`.
- New public types: `MaterialStatistics2D`, `RenderGraphResourcePoolStatistics2D`, `GpuAnimationPrecision2D`, `TextureResidencyBudgetException2D`.
- `GpuAnimationTextureCompiler2D.Compile` gains an optional precision argument and `Auto` can change the physical texture format from the legacy unconditional RGBA8 behavior.
- `MaterialBinding2D` now leases cached shared GPU resources rather than owning per-binding resources.

## External validation still required

This packaging environment has **no executable `dotnet`/Roslyn, no GLSL driver compiler, and no physical GPU**. Source/static/Node gates are run here, but the following are mandatory before promotion:

1. `dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release`.
2. Release builds of Desktop and Browser demo hosts.
3. Windows/OpenGL run of atlas churn, material reuse, visual animation OFF/ON, lighting churn and vector scenes.
4. Browser/WebGL2 run of the same cases, including context-loss/restore.
5. Verify `TextureAssetManagerStatistics2D.EstimatedGpuBytes <= GpuBudgetBytes` under churn and that failed admission is explicit.
6. Verify material UBO ranges on real adapters with their actual alignment.
7. Confirm dense lighting lowers submitted slots after holes and does not change rendered output.
8. Capture Stage 11 observatory logs and hardware GPU timings; static validation is not performance evidence.

## Next stage

Next checkpoint: **Stage 11.9** Public API 2.0 + Assets/Serialization/Editor redesign. — 11.9

Implement Public API 2.0 + Assets/Serialization/Editor redesign only after the Stage 11.7/11.8 resource paths survive external runtime tests. Planned work:

- finalize `VisualAnimator2D` vs explicit simulation animation semantics;
- compile runtime string names/parameters to numeric IDs/tables;
- simplify scene/entity/component lifecycle and ownership;
- consolidate async asset authoring/runtime APIs around the new physical residency contracts;
- update prefab/serialization schema version and editor/tooling surfaces;
- remove obsolete compatibility facades rather than layering new API over them.

Primary architecture note: `Docs/GPU_RESOURCES_SUBSYSTEM_CONVERGENCE_11_7_11_8.md`.
