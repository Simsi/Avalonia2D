# Changelog

## 0.1.0-alpha.11.8.1 — Control/debug pass for Stages 11.1–11.8 — 2026-08-10

### Managed compilation hotfix #2

- Fixed `CS1503` in `SpriteVisualMotion2D.CreateProfile`: the GPU `Translation` vec4 is now packed explicitly as `(amplitude.x, amplitude.y, angularFrequency.x, angularFrequency.y)` instead of calling the nonexistent `Vector4(Vector2, Vector2)` constructor.
- Fixed `CS1503` in `MaterialBinding2D.Apply`: removed `ArgumentNullException.ThrowIfNull(pass)` because `RhiRenderPassEncoder2D` is a stack-only `ref struct` and cannot be boxed to `object`; a ref struct also cannot be `null`.
- Strengthened `eng/validate-stage118-control.mjs` so both compile regressions are rejected during future source packaging.
- Re-ran the complete Stage 2 → Stage 11.8.1 successor/source/API/WebGL validation chain after the fixes. Managed Roslyn compilation still requires an external .NET SDK in this packaging environment.

### Build compatibility hotfix

- Fixed `NETSDK1141` on developer machines that do not have SDK 8.0.100 installed but do have a newer SDK (confirmed scenario: SDK 9.0.306).
- `global.json` still declares 8.0.100 as the baseline, but now uses `rollForward: major`; the solution still targets `net8.0` and Avalonia remains 11.2.5.
- CI stays pinned to SDK 8.0.100 exactly, preserving reproducible validation while local Visual Studio/.NET installations may use a compatible newer major SDK.
- Updated the Stage 11.8.1 control gate and current handoff/validation documentation to enforce this portable SDK-resolution policy.

### Fixed

- Corrected `TextureAtlas2D.EstimateAdditionalResidentBytesForRegion`: when a final array pool is limited by remaining `MaximumPages`, budget admission now estimates that exact physical layer count instead of a full configured pool. This removes false LRU eviction/admission failures near logical capacity.
- Canonical GPU visual-animation state now collapses released tail high-water and hysteretically shrinks its CPU state arrays; state textures can shrink after large transient animation populations instead of remaining pinned to historical capacity.
- Replaced LIFO visual-animation state-slot recycling with a lowest-hole min-heap. Small populations recreated after a large detach no longer receive high state ids that immediately inflate the GPU state texture again.
- Context recovery marks only owned visual-animation state records dirty; unowned holes below high-water are not re-uploaded.
- Fixed `VisualAnimationPlayer2D` event delivery across multiple loop wraps between dispatches. Event tracking now uses an unwrapped cursor and preserves non-zero incoming crossfade start phases without moving visual sampling back to CPU.
- Hardened `Material2D` lease/disposal lifetime. Late lease disposal cannot make counters negative, and cache acquisition rechecks disposal under `_bindingGate` so it cannot create resources after teardown if `Dispose()` won the race.
- Corrected Stage 11.1 causal telemetry: `SimulationAverageMilliseconds` is now non-publication `Engine2D.Step` time, while publication is measured only by `PublicationAverageMilliseconds`; animation OFF/ON attribution no longer double-counts publication.
- Corrected stale documentation: observatory schema is `/2`, validation heading/checkpoint and visual-animation state known-issue text now match the implemented contracts.
- Enforced hard runtime texture-budget reductions: zero-reference LRU residency is reclaimed first, a target below still-referenced physical residency is rejected without falsifying `GpuBudgetBytes`, and future asset-atlas pool width is recomputed under the accepted budget instead of retaining the old larger allocation shape.
- Bounded visual-animation event catch-up at 4096 crossed loops, preserved chronological ordering across different events, and made callback-triggered Stop/Seek/Play/Speed/Destroy changes terminate/rebase the active dispatch safely.
- Made observatory causal buckets non-overlapping (simulation excludes publication and visual-animation event service) and made JSONL export safe when GPU timing is unavailable (`NaN`).
- Synchronized Demo/runtime evidence identity to `0.1.0-alpha.11.8.1` and kept CI pinned to SDK 8.0.100 while local `global.json` permits `rollForward: major` for compatible installed SDKs.
- Fixed late visual-animation event subscription semantics: first/re-subscription rebases to the current unwrapped playback instant instead of replaying events that occurred while no handler was attached.
- Fixed a GPU visual-animation resource leak edge case: every superseded clip/state texture is now retained for deferred destruction, so repeated resizes/recompiles before the renderer release point cannot orphan older handles.
- Reduced canonical animation vertex-shader cost: non-transform clips bypass transform remapping; transform clips reuse one pose/base trigonometry calculation per vertex; transformed origin is computed only for pixel snapping, including the procedural-motion path.

### Validation / coverage

- Added regressions for near-capacity atlas admission, animation GPU-state tail collapse, lowest-hole state reuse, multi-loop visual events with chronological ordering and late-subscription semantics, superseded animation texture lifetime, material lease-after-dispose, and exclusive simulation/publication observatory ratios.
- Added `eng/validate-stage118-control.mjs` as the highest source gate. In addition to the full Stage 2→11.8 successor cascade it explicitly protects Stage 11.8 retained/GPU-only Shape, Text, Tilemap and transform-feedback Particle convergence contracts.
- Build/publish scripts and CI now invoke the Stage 11.8.1 control gate.
- Source/static/WebGL/API gates are executable in the packaging environment. Managed build/xUnit, driver shader compilation and real Windows/OpenGL + Browser/WebGL2 performance/context-loss execution remain external because no .NET SDK/physical GPU is available here.

### Next

- Stage 11.9 remains the next roadmap stage: Public API 2.0 + Assets/Serialization/Editor redesign. Do not freeze the API until this checkpoint has passed the external Desktop/Browser runtime matrix.


## 0.1.0-alpha.11.8 — Stage 11.7 GPU Resource/Material/Texture Architecture 6.0 + Stage 11.8 subsystem convergence — 2026-08-10

### Stage 11.7 — GPU resources/materials/textures

- Reworked texture-atlas residency around **physical GPU allocation bytes**, not logical occupied pages. Array-pool layer count is bounded by hardware, configured page count and `MaximumArrayPoolBytes`; empty physical array pools are destroyed instead of remaining permanently resident. Atlas statistics now expose resident array layers and resident GPU bytes.
- Asset-atlas textures use `GpuMutable` residency so the RHI no longer retains a second byte-for-byte CPU mirror of large texture arrays. After GPU/context invalidation, authoritative asset sources repopulate the existing atlas regions on the GPU; there is no CPU/software rendering fallback.
- Added hard texture-residency admission. `TextureAssetManager2D` evicts eligible zero-reference residents until the next physical allocation fits the configured GPU budget, otherwise fails explicitly with `TextureResidencyBudgetException2D`. Statistics expose admission failures and GPU restores.
- Rebuilt `Material2D` parameter binding around structurally deduplicated parameter tables. Equal parameter blocks share one bind group and one packed uniform buffer; bindings are leases over the cached table rather than independent GPU allocations. Uniform slices honor the device's actual `UniformBufferOffsetAlignment`, and immutable packed bytes restore `GpuMutable` material buffers after context loss.
- Added material cache/lease/hit/miss/packed-byte/restore diagnostics. The cache remains material-local at this checkpoint; cross-material global table interning is intentionally deferred until Stage 11.9 API ownership is finalized.
- General GPU animation compilation now has an explicit precision policy: `Auto` retains compact normalized RGBA8 for color/opacity-only data and promotes transform/UV/pivot/user tracks to RGBA32F. Compiled animation textures are `GpuMutable` and restore from the authoritative compiled animation asset rather than a second RHI mirror.
- Fixed mixed-duration compiled animation layers: every clip now spans the full physical texture-row domain used by the portable shader, so a short clip no longer reaches its endpoint early merely because another clip in the same array is longer.

### Stage 11.8 — subsystem convergence

- Removed a hidden O(N²) vector-authoring path: `VectorPath2D` now maintains subpath count in O(1) instead of rescanning every command on each mutation. Flattened contours are retained by `(revision, tolerance)` and reused until the path changes, eliminating repeated contour allocation/tessellation preparation for unchanged paths.
- Compacted lighting submission into a dense retained GPU instance set. Sparse store slot high-water and disabled/zero-intensity holes no longer inflate instance-buffer ranges or draw instance count. Incremental removal swaps at most one dense tail entry and patches only the affected GPU slot; offscreen/camera visibility remains GPU-side.
- Added lighting compaction telemetry (`CompactedSlots`) so store fragmentation versus submitted GPU light count is visible during profiling.
- RenderGraph resource pooling now exposes retained bytes/reuse hits/misses/evictions and trims only the amount of free compatible cache necessary when a byte budget shrinks or a released resource must be admitted. Exact compatibility remains authoritative; no unsafe aliasing or software fallback was introduced.
- Existing Text, Shape, Tilemap and GPU Particle raster paths retain their GPU-only execution contracts. Stage 11.8 deliberately avoids replacing already-retained paths without profiling evidence; the new resource/RenderGraph metrics provide the evidence surface for subsequent hardware runs.

### Correctness / tests / API

- Fixed a duplicated local `mipWidth` declaration in the texture update validation path that could break a managed build despite passing earlier source-token gates.
- Added Stage 11.7/11.8 regressions for physical atlas-byte ceilings and release, aligned/deduplicated material tables, animation auto precision, retained vector flattening, dense lighting-hole compaction and targeted RenderGraph budget trimming.
- Added public diagnostic/resource types `MaterialStatistics2D`, `RenderGraphResourcePoolStatistics2D`, `GpuAnimationPrecision2D` and `TextureResidencyBudgetException2D`; regenerated the all-public inventory. Tier-1 application API identities remain unchanged at this checkpoint.
- Added successor gate `eng/validate-stage117118.mjs`; it invokes the full predecessor chain before checking the new resource/subsystem contracts.

### Breaking / checkpoint

- Package version advances to `0.1.0-alpha.11.8`.
- Texture-atlas statistics and texture-asset manager statistics gain physical-residency/recovery fields. Material bindings now participate in retained table leasing; code depending on one GPU bind group per binding instance must not rely on that implementation detail.
- Asset residency budget is now a hard admission contract: an impossible allocation fails instead of silently exceeding the configured budget.

### Validation limitation

- Static/source/API/JavaScript successor gates are executed in the packaging environment. Managed build/xUnit and real Windows/OpenGL + Browser/WebGL2 profiling remain mandatory external gates because this environment has no .NET SDK/Roslyn or physical GPU.

### Next

- Stage 11.9: Public API 2.0 + Assets/Serialization/Editor redesign, using the now-stabilized GPU resource ownership and subsystem performance contracts.

## 0.1.0-alpha.11.6 — Stage 11.5 RHI 4.0 + Stage 11.6 OpenGL/WebGL2 Executor 4.0 — 2026-08-10

### Changed / performance

- Added a lock-free immutable RHI recording view. Resource mutation/lifetime remains serialized, while command recording reads descriptors/compiled pipeline metadata through published slots instead of entering the registry monitor for every `Set*` and draw.
- Compiled render-pipeline recording metadata once: direct vertex-slot lookup, exact sorted bind signatures and vertex/instance step flags. Bound-slice capacities are recomputed only when vertex bindings change; `Draw`/`DrawIndexed` no longer rescan immutable layouts.
- Replaced linear command-buffer resource-reference deduplication with a retained epoch-mark table indexed by RHI id, making repeated references O(1).
- Added `RhiBufferUploadRange2D` and `RhiResourceRegistry2D.WriteBufferRanges(...)`. Sprite/Shape/Text/Vector sparse retained uploads now share one registry transaction per destination buffer while preserving individual K-sized upload ranges. Bulk ranges are fully prevalidated before any serial/journal mutation, so an invalid later range cannot leave a partial unnotified transaction.
- OpenGL/WebGL2 VAOs now enable attributes and configure divisors once at pipeline creation. Instance-slice changes only update required pointer offsets. OpenGL compiles vertex-format plans; both backends use direct indexed vertex/binding tables instead of hot-path dictionaries/maps. Pipeline creation validates vertex slots/attributes and binding indices against the actual device limits before allocating direct tables.
- Advanced WebGL packet ABI to **v6** with an eight-slot exact retained-command cache. Recurring command streams omit the command body entirely; JavaScript replays a predecoded `Float64Array` through `CachedValueReader`, eliminating repeated managed command serialization, WASM command-body transfer and `DataView` command parsing on cache hits.
- Context restore/loss, unconfirmed zero submissions, and JavaScript interop exceptions conservatively reset retained command caches. Interop faults also force the next WebGL submit through a full RHI snapshot, preventing managed/JavaScript resource/cache divergence without switching renderers. `RhiSubmissionStatistics2D` / Stage 11 observatory now expose `TransportCommandStreamReuseCount` so cache hits are visible in runtime diagnostics.

### Correctness / tests

- Recording-view handle checks remain generational and fail immediately for destroyed/stale resources; submission remains authoritative for concurrent lifetime races. No validation or raster fallback was substituted for the fast path.
- Added Stage 11.5/11.6 RHI regressions for sparse bulk uploads, atomic rejection of invalid bulk batches, stale recording handles, O(1) reference uniqueness and cached slice-capacity draw validation.
- Extended the WebGL module contract with a define→reuse packet test proving a cached draw executes when the second packet transmits no command bytes.
- Updated historical successor validators to accept the Stage 11.5/11.6 bulk/direct-index/ABI-v6 successors without weakening their behavioral contracts.

### Breaking / checkpoint

- Package version advances to `0.1.0-alpha.11.6`.
- WebGL binary RHI packet ABI advances from v5 to v6; managed and JavaScript backend files must be deployed together.
- `RhiBufferUploadRange2D` is added to the Tier-3/public RHI surface; `RhiSubmissionStatistics2D` and `PerformanceFrameSample2D` gain command-stream reuse telemetry. The all-public inventory is regenerated; Tier-1 application API identities remain unchanged.

### Validation limitation

- Static/source/API/JavaScript gates are executed in the packaging environment. Managed build/xUnit and real Windows/OpenGL + Browser/WebGL2 validation remain external because this environment has no .NET SDK/Roslyn or physical GPU.

### Next

- Stage 11.7: GPU Resource/Material/Texture Architecture 6.0 — hardware-bounded residency/material tables, bind reuse, streaming budgets and precision-aware compiled animation data.

## 0.1.0-alpha.11.4 — Stage 11.3 Sprite/Unified Renderer 4.0 + Stage 11.4 Visibility/Culling 4.0 — 2026-08-10

### Changed / performance

- Replaced repeated sprite layer→batch scans with planner-built direct `SpriteLayerBatchSpan2D` ranges. The canonical unified queue carries prepared sprite-layer ordinals and records via O(1) `RecordPreparedLayerAt` dispatch.
- Compiled visible sprite batches into prepared draw signatures (pipeline, bind group, instance offset/size) before pass recording. Consecutive sprite-only layer packets are recorded as one direct run; adjacent compatible cross-layer slices collapse into one instanced draw. Sprite pass state is preserved only when no other render family intervened.
- Added batch-density/fragmentation telemetry to renderer statistics, Stage 11 observatory samples, demo UI and structured logs.
- Replaced grow-only render-chunk bounds with flat retained per-chunk aggregate trees. Sparse moving sprites refit one leaf and logarithmic ancestors, allowing exact chunk-root shrink without O(chunk-size) rescans. Incremental inner/outer refits stop propagating as soon as an aggregate ancestor is unchanged.
- Added a separate retained `ViewVersion`: instance-only color/UV/interior-transform patches still advance GPU `PlanVersion` and upload K instances, but they do not invalidate cached camera chunk visibility when neither bounds roots nor batch topology changed.
- Preserved GPU-biased whole-chunk submission and allocation-stable camera traversal; no per-sprite CPU culling or raster fallback was introduced.

### Diagnostics / tests

- Added `PreparedLayerSpanCount`, `SingletonBatchCount`, `LargestBatchSize`, `AverageSpritesPerBatch`, `BatchFragmentationRatio`, `ChunkBoundsRefitLeaves`, and `ChunkBoundsRefitNodes`.
- Added regressions for direct layer spans, chunk-root shrink, logarithmic sparse refit, cached-view reuse with retained GPU patch delivery, texture-array layer-only mutations, and a 64-cycle moving-world soak proving historical positions do not accumulate in chunk visibility. The texture-layer regression also fixes the pre-existing bug where `SetTexture(..., textureLayer, ...)` could change the retained descriptor without patching the GPU instance word.
- Added successor gate `eng/validate-stage113114.mjs` and Stage 11.3/11.4 architecture notes.

### Breaking / checkpoint

- Package version advances to `0.1.0-alpha.11.4`.
- `PerformanceFrameSample2D`, `PerformanceScenarioSummary2D` and `AnimationPerformanceComparison2D` gain Stage 11.3/11.4 telemetry fields. Diagnostic JSON advances to schema `Avalonia2D.PerformanceObservatory/2`; this is a pre-1.0 diagnostic API break.

### Validation limitation

- Static/source/API/JavaScript gates are executed in the packaging environment. Managed build/xUnit and real Windows/OpenGL + Browser/WebGL2 validation remain external because this environment has no .NET SDK/Roslyn or physical GPU.

### Next

- Stage 11.5: RHI 4.0 — move immutable validation/descriptor lookup out of the draw hot path, O(1) resource-reference deduplication, and bulk frame uploads.

## 0.1.0-alpha.11.2 — Stage 11.1 Performance Observatory + Stage 11.2 GPU-first visual animation 4.0 — 2026-08-10

### Added

- Added `EngineStepPerformance2D` and bounded `PerformanceObservatory2D` with joined simulation/render/RHI/WebGL/GPU counters, OFF/ON animation scenarios, percentile summaries, JSON diagnostics and JSONL export.
- Added animation-specific telemetry: GPU playback-state uploaded bytes/ranges/high-water together with sprite publication/planning/upload counters.
- Expanded the canonical Desktop + Browser stress catalog to 10k/100k/1M retained sprites and up to 100k GPU-keyframe animated sprites at 60/120/240 simulation and 30/60/120/144/165/240 render rates.
- Added `SpriteVisualAnimationRegistry2D`, `VisualAnimationPlayer2D`, `AnimationPropertyMask2D`, compact retained playback state, player-free bulk `AttachBatch`/`DetachBatch`, event-subscriber-only dispatch and property-masked GPU crossfade.
- Added `RhiTextureFormat2D.Rgba32Float` sampled/data textures to the portable RHI, OpenGL backend and WebGL2 packet executor.
- Added retained GPU clip/state texture management, conservative animation culling envelopes and Stage 11.1/11.2 regression/source gates.

### Changed / performance

- `Entity2D.AddAnimation` is now GPU-first. Visual Position/Size/Rotation/Pivot/UV/Tint/Opacity keyframes are compiled once and sampled in the sprite vertex shader; steady elapsed time no longer samples tracks or mutates sprite properties on the CPU.
- `Engine2D.Step` no longer loops over all high-level visual animations. CPU event work is limited to players with subscribers.
- `SpriteGpuInstance2D` grows from 56 to 60 bytes to carry a compact visual-animation state index.
- GPU animation state uploads are K-sized cold-path writes only when playback state changes, with row-local dirty range coalescing; each sprite uses five packed RGBA32F state texels.
- Clip compilation keeps the target 120 samples/s independently per clip (up to the 2048-sample portable cap), so one long clip no longer reduces temporal precision of unrelated short clips. The shader fetches clip metadata/sample coordinates once per pose and reuses them across animated properties. Compiled clip textures are GPU-mutable/recoverable and are rebuilt from immutable clips on context loss instead of retaining a second large CPU pixel mirror.
- A completed crossfade samples only the secondary clip; it does not permanently pay the two-clip sampling cost after transition weight reaches 1. Packed state addressing is decoded once per animated vertex and reused for all five contiguous state texel fetches.
- WebGL float upload packets are exposed to `texImage3D`/`texSubImage3D` as `Float32Array`; no alternate Canvas/CPU renderer exists.
- The sprite change journal now grows on demand from 65,536 to 262,144 retained changes and publication/catch-up scratch buffers grow only when needed. A 100k cold animation attach/detach therefore remains an incremental publication instead of tripping the former 65,536-entry full-rebuild threshold.
- OFF/ON ablation excludes cold state-upload, snapshot-rebuild and history-gap frames by classifying them as `Baseline`, so control-click setup cost cannot contaminate steady animation ratios.
- Desktop structured log filename advances to `avalonia2d-stage11.jsonl`.

### Correctness / portability

- Animated child sprites preserve retained parent/node transforms by mapping sampled local geometry through the retained combined world matrix.
- CPU culling uses retained extrema/radius envelopes, so animated sprites do not disappear outside their unanimated AABB and no per-frame CPU culling sampling is required.
- Rgba32Float render-target usage is explicitly rejected; Stage 11 relies only on WebGL2-core float data-texture sampling semantics, not optional float-render-target extensions.
- Visual-animation state uses the WebGL2-guaranteed array-texture path and is capped at 32 layers per renderer so the current Int32-addressed RHI texture byte contract cannot overflow; capacity failure never falls back to CPU animation.
- Empty/incomplete observatory captures serialize unavailable GPU timing values safely.

### Breaking changes

- Package version is `0.1.0-alpha.11.2`.
- High-level `AnimationComponent2D.Player` changes to `VisualAnimationPlayer2D`; callers requiring CPU-authoritative simulation animation must construct/use the legacy CPU animation APIs explicitly.
- Sprite GPU instance ABI is 60 bytes. No 56-byte compatibility shader path is retained.
- All-public API inventory regenerated; Tier-1 compatibility list remains unchanged.

### Validation limitation

- Static successor/source/API/JavaScript gates are executed in the packaging environment. The environment has no .NET SDK/Roslyn, GLSL driver compiler or physical GPU, so managed build/xUnit and real Windows/OpenGL + Browser/WebGL2 validation remain mandatory external gates.

### Next

- Stage 11.3: Sprite/Unified Renderer 4.0 — direct layer batch spans, compiled batch signatures and measured batch/state-transition reduction.

## Stage 10.10 animation-performance/runtime hotfix 3 — GPU visual motion + retained animation coalescing

- Replaced the showcase `Animate dirty sprites` hot loop with renderer-owned GPU visual motion. A sprite now receives one retained `VisualMotion` attachment containing an immutable motion-profile index and phase; translation/rotation/scale are evaluated from render time in the sprite vertex shader. Steady-state animation no longer emits per-frame `SpriteStore2D` transform mutations, publication traffic or instance uploads.
- Kept the sprite GPU instance ABI at 56 bytes: `TextureLayer` already occupies only the low 16 bits of its 32-bit vertex word, so the upper 16 bits now carry a compact motion profile + 12-bit phase. Added a retained `SpriteMotionProfiles` uniform block and conservative CPU culling envelopes without increasing per-sprite bandwidth. This is a hard GPU path, not a CPU animation fallback.
- Reworked hot render-chunk bounds maintenance: transform/node/visual-motion patches expand retained chunk bounds incrementally instead of rescanning every sprite in each touched chunk. Hierarchy-leaf updates are coalesced once per changed chunk. Structural rebuilds still produce exact bounds.
- Coalesced built-in CPU-authoritative animation. `AnimationPlayer2D` and `AnimationMixer2D` open one animation frame for `SpriteAnimationTarget2D`; all sampled Position/Size/Rotation/Opacity/Tint/UV/Pivot tracks commit through one `SpriteMutationWriter2D`, producing one journal record per sprite/update rather than one record per property.
- Fixed the Windows runtime crash reported in `GPU blend modes + sRGB target`: changing a sprite pipeline invalidates RHI bind-group state, so both standalone and unified/layered sprite recording now invalidate the renderer-side bind-group cache and rebind before the next draw.
- Changed the showcase label to `GPU animate dirty sprites` and added `Demo.Animation` logs that explicitly report cold GPU-motion attach/detach. Node hierarchy motion now respects the animation toggle.
- Added regressions for one-shot visual-motion publication, CPU clip-property journal coalescing, and pipeline-switch bind-group rebinding. Updated successor-aware historical validators and the all-public API exposure inventory for the three new visual-motion types.
- Static Stage 2→10.10 validation passes. The external Windows/Desktop and Browser/WebGL2 rebuild/run remains the authoritative performance and shader-compilation gate because this packaging environment has no .NET SDK/GPU.

## Stage 10.10 build-correctness/runtime hotfix 2 — second external Windows pass

- Fixed `TilemapProjectionParameters2D` default-struct semantics: common orthogonal/diamond paths no longer reject zeroed stagger enums, convenience overloads use an explicit `Default`, and `TilemapOptions2D` initializes projection parameters explicitly.
- Added tilemap projection metadata persistence (`staggerAxis`, `staggerIndex`, `hexSideLength`) so Stage 10.6 staggered/hex maps do not lose projection state through Stage 10.9 scene serialization. Missing required hex metadata now fails explicitly rather than guessing.
- Removed the invalid `Avalonia2D.Engine.Components` import, restored the demo statistics namespace import, and fixed the newly surfaced C# local-shadowing conflicts in `EngineRenderer2D`, `EngineSceneSerializer2D` and `OpenGlRhiDevice2D`.
- Replaced unavailable `GetVisualRoot()` calls with the Avalonia 11.2.5-compatible `TopLevel.GetTopLevel(this)` path already used by the animation-frame scheduler.
- Updated successor-aware validators and added a projection-default regression test. No rendering/CPU fallback or compatibility shim was introduced.
- Static Stage 2→10.10 validation passes. A full external Windows/Desktop + Browser managed build remains mandatory because this packaging environment has no .NET SDK/Roslyn.

## Stage 10.10 build-correctness hotfix — first external Windows/Roslyn pass

- Fixed the first real Windows build failures reported after Stage 10.10: `ParticleState` no longer collides between the particle-size field and byte-stride constant (`Stride` is now the ABI constant), and all particle buffer offsets use that single stride definition.
- Fixed value-type contour extraction in `VectorPath2D`, unsigned large-world rebase comparisons, and ambiguous array overload selection for polygon/chain collider deserialization.
- Fixed explicit readonly-reference arguments that targeted temporary struct properties in physics cached manifolds and tilemap world snapshots.
- Fixed `ProductionPerformanceBudget2D` named-argument casing, an OpenType contour-local name collision, and shaping-cache FIFO tuple removal.
- Updated the Stage 6.8 historical validator to accept the successor particle ABI name and added Stage 10.10 source regression guards for every externally reported primary compiler defect.
- The reported `CS0006` metadata errors were downstream failures caused by `Core`/`Physics`/`Render2D` not producing reference assemblies; no compatibility fallback or substitute assemblies were added.
- Static Stage 2→10.10 validation passes after the fixes. A new external `dotnet build` remains required because the archive-generation environment still has no executable .NET SDK/Roslyn.

## 0.1.0-alpha.10.10 — Stage 10.9 Public API 1.0 + Stage 10.10 Production Hardening

### Stage 10.9 — Public API / extensions / persistence / editor

- Replaced the old all-public compatibility assumption with an explicit three-tier API policy. `eng/public-api-tier1-1.0.txt` is the stable application-facing identity contract; the generated all-public inventory remains an exposure audit rather than a promise that RHI/renderer internals never change.
- Added engine-scoped construction-time registration for services, deterministic fixed-step systems, asset providers/importers, serializable struct components, scene migrations and versioned scene extensions. Factories are owned by one `Engine2D`; no global service/importer registry was introduced.
- Added deterministic system phases (`BeforeBuiltIns`, `AfterPhysics`, `AfterScene`, `AfterPublish`) and engine-lifetime service ownership/disposal. Construction failure rolls back already-created extension-owned resources.
- Upgraded high-level scene/prefab format to version 3 with a versioned `extensions` object. Extension payloads are parsed/validated before destructive scene replacement. Unknown/newer extension versions fail explicitly. Prefabs persist an extension only when its codec opts in.
- Added editor extension contracts for scene validation, inspector models and hierarchy annotations without making runtime assemblies depend on the editor.
- Kept raw RHI, renderer stores and render-graph internals public only as advanced/Tier-3 surfaces; persistence contracts continue to reject device-local identities. Compatibility wrappers were not added.

### Stage 10.10 — production instrumentation / pacing / acceptance

- Added strict production workload/rate/scenario evidence contracts. The mandatory steady-state matrix is 8 workloads × 60/120/144/165/240 Hz for each target device, with lifecycle evidence for resize, context loss/restore, hot reload, visibility suspend/resume, long soak and input stress. Desktop/OpenGL and Browser/WebGL2 evidence are both mandatory for RC.
- Added `ProductionFrameRecorder2D` and `ProductionAcceptanceSession2D` with CPU p50/p95/p99, full GPU-timer coverage requirements, managed allocations, simulation CPU, uploads, logical GPU/CPU residency, passes/draws/commands, actual post-dedup pipeline/bind-group switches, WebGL packet bytes/build/interop cost, context generations and presentation pacing/jitter.
- Changed the Avalonia continuous frame loop from `DispatcherTimer` wakeups to `TopLevel.RequestAnimationFrame`, while retaining deadline scheduling and bounded presentation-feedback phase correction. Hardware that cannot sustain a requested refresh rate now fails evidence instead of being hidden by a timer cadence.
- Added controlled GPU recovery tests: WebGL uses `WEBGL_lose_context`; Desktop OpenGL performs controlled presenter/context recreation. Missing recovery support fails the scenario; no software renderer is enabled.
- Hardened WebGL telemetry so rejected/backpressured submits preserve packet-build/interop/CPU/allocation costs and merge them into the next actually presented frame interval.
- Added bounded asynchronous JSONL file logging so verbose diagnostics do not synchronously flush the simulation/render producer thread.
- Added explicit Browser production publish settings (AOT, SIMD, trimming and optional WASM threads) and Desktop production settings (optimization, tiered PGO, ReadyToRun), plus reproducible publish scripts.
- Added `eng/evaluate-production-evidence.mjs`. Source archives intentionally contain no fabricated hardware evidence; the evaluator fails on missing/incomplete matrices.
- Expanded the shared Desktop/Browser demo with hardware-evidence controls and copied diagnostic bundles that include latest production evidence, frame pacing, device capabilities and existing Stage 10 subsystem diagnostics.
- Added `Stage109110ApiProductionTests` and `eng/validate-stage109110.mjs`; build scripts/CI now use the Stage 10.10 successor gate.

### RC status

The Stage 10 implementation roadmap is complete in source. This archive is **not declared RC solely from static validation**: the packaging environment has no executable .NET SDK/Roslyn and no physical GPU/browser hardware. `dotnet test/build/publish` plus the real Windows/OpenGL and Browser/WebGL2 evidence matrix remain mandatory external release gates.

## 0.1.0-alpha.10.8 — Stage 10.7 Physics 3.0 + Stage 10.8 GPU Effects 3.0

### Stage 10.7 — Physics 3.0 / simulation scaling

- Added clipped two-point polygon/box manifolds with stable per-point feature IDs, point-wise warm-start caches and a 2x2 block normal solver; friction remains point-wise.
- Replaced per-step candidate `HashSet`/full sort reconstruction with retained `PhysicsPairManager2D`; moved fixtures discover topology incrementally through the dynamic AABB tree and deterministic pair ordering is rebuilt only when topology changes. Touching state uses a step epoch and stale pairs are retired from the existing narrow-phase traversal rather than by a second full prune scan.
- Added contact/joint island construction and island-wide sleep propagation.
- Extended continuous collision detection to rotation using bounded sweep sampling plus TOI bisection; pure-rotation continuous bodies can now produce TOI events.
- Added explicit Browser dedicated-simulation capability contract. Explicit `DedicatedThread` requires thread-enabled WASM, cross-origin isolation and `SharedArrayBuffer`; unsupported hosts fail instead of silently falling back.

### Stage 10.8 — GPU effects / particles / animation / lighting

- Reworked transform-feedback particles so simulation substeps and instanced rendering record inside one caller-owned graphics pass. Added `GpuParticleRenderFeature2D` for the Stage 10.5 unified render-feature API and GPU-side inactive/dead particle rejection.
- Added RGBA8 `Texture2DArray` visual animation assets, GLSL sampling helper and retained per-instance playback-state buffers. Global GPU time advances visual animation without per-instance CPU sampling; deterministic gameplay animation remains CPU authoritative.
- Extended `MaterialPipelineAsset2D` with transform-feedback varying declarations for portable custom GPU effects.
- Replaced full light publication/camera-cull preparation with dirty-slot `LightStore2D` journals and three retained frames-in-flight instance buffers. K light mutations patch K slots; one instanced light-volume draw submits retained slot high-water and GPU clipping handles offscreen volumes.
- Hardened GPU context-loss recovery for Stage 10.8 GPU-mutable state: lighting invalidates its publication mirror and fully republishes from `LightStore2D`, GPU animation playback buffers republish their authoritative CPU state, and particles keep deterministic reseeding.
- Made `LightingSurfaceInputs2D` mandatory with albedo/normal/occlusion/emissive/shadow-mask GPU surfaces. Shadow-less compositor overloads were removed; no implicit white-mask fallback exists.
- Expanded the shared Desktop/Browser showcase with GPU particles, a resting Physics 3.0 stack, a pure-rotation CCD probe and a RenderGraph-produced shadow mask. Diagnostic bundle/logs now expose physics contact-point/island/pair-topology values, particle substeps/pass count and browser simulation capabilities.
- Added `Stage107108PhysicsGpuEffectsTests` and `eng/validate-stage107108.mjs`; build scripts and CI now target the Stage 10.8 successor gate.

### Breaking/API note

The public API snapshot is intentionally regenerated. New public physics/browser/GPU-animation/particle types are part of Stage 10.7/10.8, `PhysicsContactPoint2D`/statistics/options were extended, `MaterialPipelineAsset2D` gained transform-feedback declarations, and `LightingCompositor2D` now requires `LightingSurfaceInputs2D`. Compatibility wrappers were not added.

### Validation limitation

The archive-generation environment has no executable .NET SDK/Roslyn and no physical GPU. The complete static successor cascade is run here, but managed compilation/xUnit and real Windows/OpenGL + Browser/WebGL2 transform-feedback/lighting/physics validation remain mandatory external gates.

### Next

Stage 10.9 is the next active milestone: Public API 1.0 redesign plus Assets/Serialization/Editor contracts.

## 0.1.0-alpha.10.6 — Stage 10.5 RenderGraph/Materials + Stage 10.6 Massive Worlds

### Stage 10.5 — RenderGraph 2.x / Materials / GPU extensibility

- Added logical transient graph buffers with explicit read/write dependencies, read-before-write rejection, lifetime analysis and non-overlapping buffer aliasing.
- Added `RenderGraphResourcePool2D` for bounded cross-frame/cross-graph retained texture/buffer reuse; diagnostic labels are excluded from compatibility keys and `MaximumRetainedBytes` bounds free-resource retention. Pool accounting also drops invalidated cached handles correctly after device/context generation changes.
- Added `IRenderGraphFeature2D` composition and kept Stage 10.2 render-pass fusion explicit opt-in.
- Added `ShaderAsset2D`, `MaterialPipelineAsset2D`, immutable `MaterialParameterBlock2D`, retained `Material2D` and `MaterialBinding2D`. Portable uniform blocks use a 16-byte std140 alignment contract.
- Added `Engine2DBuilder.AddRenderFeature` / `RenderFeature2D`. Each renderer owns feature instances; prepare happens outside the pass and draw recording happens inside the same unified pass. Enable/disable invalidates rendering.
- Added custom feature packet/draw statistics and pre-Finish RHI encoder counters used to attribute custom draw calls without a parallel command path.

### Stage 10.6 — Massive Worlds / Tilemap 3.0 / Streaming

- Replaced full resident-world tile publication scans with a dirty-chunk queue. `PublishChanges()` is proportional to K dirty chunks; sparse index retirement was corrected.
- Replaced dense `QueryArea` chunk-coordinate walking with resident sparse row/column traversal.
- Added a bounded `TileSet2D` mutation journal plus a `tileId -> retained chunks` reverse dependency index; one tile-definition mutation rebuilds only chunks that use that tile ID unless journal history is genuinely lost.
- Replaced retained chunk oldest-scan eviction with O(1) linked-list LRU and streaming resident-budget scans with a lazy priority queue; stale-residency collection reuses retained scratch storage instead of allocating a temporary list per update.
- Added `TileAnimation2D` and a 72-byte tile instance ABI. Animation frame/UV/texture-array layer selection is computed in the GPU shader from frame elapsed time, avoiding per-frame animated-chunk CPU rebuilds.
- Added staggered-isometric and hexagonal projection parameters, generalized world/tile picking/bounds, projection-safe large-world rebasing and sparse billion-scale coordinate support.
- Added `A2DCHK3`, `ICompiledTileChunkSource2D` and `CompiledTileChunkProvider2D` for integrity-checked RLE compiled chunk streaming through a sparse manifest. The compiled provider implements two-phase `ITileChunkResidencyProvider2D`, so descriptor queries do not read payload bytes and only missing/changed chunks within `MaximumLoadsPerUpdate` perform I/O/decode.
- Expanded Tiled JSON tooling with staggered/hex map metadata, external tileset references and object/image layers. Unsupported per-tile 60/120-degree hex rotations fail explicitly; there is no approximate fallback.
- Extended the shared Desktop/Browser Stage 10 demo with a retained material render feature, GPU tile animation, sparse remote chunks and custom-feature/tile diagnostics.
- Added `Stage105106RenderGraphWorldTests` and `eng/validate-stage105106.mjs`; build scripts and CI now target the Stage 10.6 successor gate.

### Breaking/API note

The public API snapshot was intentionally regenerated because Stage 10.5/10.6 introduce new RenderGraph buffer/pool, material/render-feature, compiled-chunk and projection/tooling types. Pre-1.0 compatibility wrappers were not added.

### Validation limitation

The packaging environment has no executable .NET SDK/Roslyn and no physical GPU. The full static cascade is run here, but managed compilation/xUnit and real Windows/OpenGL + Browser/WebGL2 execution remain mandatory external gates.

### Next

Stage 10.7 is the next active milestone: Physics 3.0 and simulation scaling.

## Stage 10.3 + 10.4 — Texture/Atlas/Streaming 5.0 + Text 3.0 — 2026-08-09

### Added

- Stage 10.4 Text 3.0 is complete; Stage 10.5 RenderGraph/material extensibility is the next active milestone.
- Added one portable `Texture2DArray` sampled-texture contract for sprites, tiles and glyphs. Standalone sprite textures are one-layer arrays; atlas pages use retained multi-layer pools and carry `TextureLayer` in instance data.
- Added backend capability publication through `RhiResourceRegistry2D.DeviceCapabilities`; atlas pools auto-size to the active `MaximumTextureArrayLayers` limit and split into additional arrays when required.
- Added pooled/direct premultiplication/extrusion staging for atlas, glyph and non-tight sprite uploads.
- Added compiled production texture containers: `A2DTEX3` for explicit array-layer/mip payloads and `A2DATL3` for deterministic atlas pool/layer/UV mappings.
- Added `TextEffect2D`, retained `TextShapingCache2D`/`TextLayoutCache2D`, semantic text revisions, shaping-capability contracts and `ExternalTextShaper2D`.
- Added automatic complex-text capability detection: Indic/Thai/Lao/related complex scripts require `IndicComplexShaping`; mixed strong LTR/RTL requires full `UnicodeBidi`; unsupported portable cases fail explicitly.
- Hardened compiled-atlas validation so every region must remain inside the referenced texture-array pool dimensions; malformed shipping metadata fails at asset construction/import instead of reaching GPU sampling.
- Added `A2DFONT3`, full Unicode→glyph mapping persistence, `IFontCompiler2D`/`FontCompilerRouter2D`, explicit CFF/CFF2 production compiler routing and no software font-raster fallback.
- Added Stage 10.3/10.4 regression tests, `eng/validate-stage103104.mjs` and expanded canonical Desktop+Browser demo coverage for shared array layers and dynamic style/transform-only text mutations.

### Changed / performance

- Sprite GPU instance ABI is 56 bytes and tile/text instances carry a texture-array layer. Sprite/tile/text fragment shaders now use `sampler2DArray`; atlas logical pages sharing a physical array no longer force texture transitions.
- Empty dynamic atlas pages release only their layer; the GPU array remains retained until atlas disposal, eliminating texture-per-page destruction/recreation churn.
- Text content/style/transform/order revisions are independent. Position, node-world, span-color, outline and shadow mutations patch retained GPU instances without re-shaping/re-layout.
- Text layout is cached in local coordinates; shaping/layout cache keys intentionally exclude style, transform and ordering.
- Glyph RGBA expansion and texture premultiplication use pooled staging instead of transient full-size conversion arrays.
- Canonical Stage 10 demo uses one array pool across multiple logical atlas pages for sprites and tiles, plus multi-span text with GPU outline/shadow and cache telemetry.

### Breaking / contract notes

- `SpriteDescriptor2D` / snapshots add `TextureLayer`; serialized sprite data persists `textureLayer`. `TileDefinition2D` also exposes `TextureLayer`. No legacy `sampler2D` compatibility renderer is retained.
- `TextureAtlasOptions2D.ArrayLayersPerPool = 0` means auto-size from the active hardware limit. Atlas region/page/statistics contracts now expose array pool/layer information.
- Complex text may now throw when the portable shaper cannot guarantee correctness; register a production shaper rather than relying on approximate output.
- Direct built-in runtime sfnt compilation is explicitly `glyf/loca` only. CFF/CFF2 require a production compiler/offline `A2DFONT3` asset.

### Validation / handoff

- Highest static gate: `node eng/validate-stage103104.mjs`; build scripts and CI use it.
- This environment still has no .NET SDK/Roslyn or physical GPU. Managed compile/xUnit and Windows/OpenGL + Browser/WebGL2 runtime validation remain mandatory external gates.
- Detailed architecture and next-stage prerequisites: `Docs/TEXTURE_ARRAY_TEXT_3_0_10_3_10_4.md`.

## Stage 10.1 + 10.2 — Retained Core 2.0 + True Unified Renderer — 2026-08-09

### Added

- Added bounded `RetainedSceneChangeJournal2D<THandle>` and retained per-slot publication contracts for Text/Shape/Vector. Value mutations are deduplicated and consumed as K-sized changes; ordering/topology has an independent publication revision.
- Added `UnifiedRenderQueue2D`, an allocation-stable linear merge of retained Sprite/Tilemap/Shape/Vector/Text layer streams with deterministic same-layer family order.
- Added shared-pass recording APIs for all built-in primitive renderers. `EngineRenderer2D` now opens one physical graphics pass per render view and records the complete built-in scene through the unified queue.
- Added opt-in compatible logical-pass fusion to `RenderGraph2D` via `AllowPassFusion()`, borrowed logical pass scopes and logical/physical/fused pass statistics.
- Added Stage 10.1/10.2 regression tests and `eng/validate-stage101102.mjs`; build scripts and CI use the new gate.
- Added `Stage101102UnifiedEngineDemo2D` to the existing canonical Desktop + Browser showcase with Sprite/Tilemap/Shape/Vector/Text coverage, continuous retained mutations, one-pass telemetry and Stage 10 diagnostic-bundle sections.

### Changed / performance

- `TextRenderer2D` retains per-block layout/glyph/batch state. A value-only change to one block no longer relayouts all visible text. Hidden content changes invalidate cached layout before a later show.
- `ShapeRenderer2D` and `VectorMeshRenderer2D` patch changed retained slots and node-linked World changes instead of rebuilding complete value publications. Ordering changes remain explicit cold synchronization points.
- Removed dead Stage 6-era private Sprite planner view-patch code (`CanPatchView`, `TryPatchView`, `RebuildView`, `ApplyIncremental`) and made historical validators successor-aware.
- `DirtyIndexSet2D.AddRange` marks 64-bit words and uses `PopCount` instead of inserting one dirty element at a time.
- Automatic sprite mipmaps use a retained dirty queue; steady-state generation is O(K dirty mipmapped textures), with an intentional O(M) requeue only on GPU context-generation change.
- Tilemap binding capture reuses scratch storage. Tilemap topology refresh reuses unchanged renderer/GPU objects and creates/disposes only changed bindings.
- Removed the per-frame HashSet/sort global-layer scheduler and the global-layer × tilemap traversal from `EngineRenderer2D`.
- Desktop structured log moved to `logs/avalonia2d-stage10.jsonl`; the showcase reports Stage 10 render packets/passes and retained subsystem diagnostics.

### Breaking / contract notes

- `UnifiedRenderStatistics2D` adds `RenderPacketCount`. `RenderGraphResourceStatistics2D` adds logical/physical/fused render-pass counters. The project is pre-1.0; no compatibility wrapper is retained for the superseded scheduler.
- RenderGraph fusion is opt-in so existing custom passes preserve previous physical-pass behavior unless they explicitly declare fusion safety.
- Package identity intentionally remains `0.1.0-alpha.9.10`; Stage 10.x is the active architectural roadmap, not a release-version compatibility claim. .NET 8 / SDK 8.0.100 and Avalonia 11.2.5 remain pinned.

### Validation / handoff

- Highest static gate: `node eng/validate-stage101102.mjs`. It chains the complete Stage 2→9.10/control-debug cascade and adds Stage 10.1/10.2 successor contracts.
- The archive environment still has no executable .NET SDK/Roslyn and no physical GPU context. Managed compile/xUnit plus Windows/OpenGL and Browser/WebGL2 runtime acceptance remain mandatory after unpacking.
- Full architecture notes and next-stage prerequisites: `Docs/RETAINED_CORE_UNIFIED_RENDERER_10_1_10_2.md`.

## 0.1.0-alpha.9.10 — control debug pass after roadmap completion

### Fixed

- Hardened `EngineSceneSerializer2D` preflight so malformed stable entity IDs, duplicate migration sources, conflicting live runtime asset bindings and malformed prefab template IDs fail before destructive scene replacement or prefab mutation.
- Hardened editor asset identity: aliases that own a live texture/font/tileset binding can no longer have only their persisted `StableAssetReference2D` changed behind the runtime object. Rebinding must go through `EngineAssetBindings2D`; identical references remain a no-op.
- Fixed asset hot-reload races where an import finishing after source/dependency invalidation could republish stale content, and where invalidation or budget trimming could evict a just-published cache slot before pending waiters acquired their handles. Dependency-invalidated content can no longer resurrect through the content-dedupe index.
- Rejected default/invalid `StableAssetReference2D` values at the scene asset table boundary and made scene/engine migration registration reject duplicate source versions instead of silently replacing an existing migration.
- Added owner-thread validation to lazy stable-entity ID allocation.
- Replaced per-query physics `ArrayPool<int>` traversal rental with a retained owner-thread stack. Ray/shape query tie-breaking is stable by fixture slot; `ShapeCast` now includes exact endpoint (`fraction == 1`) hits.
- Corrected capsule moment of inertia when capsule geometry is authored away from the body origin by applying the parallel-axis contribution.
- Made animation-controller state/transition registration validate layer indices before mutating controller tables.
- Made `RenderSurfaceScheduler2D` reject clocks with non-positive frequency at construction instead of failing later through invalid interval/statistics arithmetic.

### Regression / release hardening

- Added targeted regressions for in-flight hot reload invalidation, runtime/persisted asset identity, malformed scene/prefab IDs, invalid stable asset defaults, stale prefab parents, scheduler clock validity, deterministic physics ray ties, endpoint shape casts, offset-capsule inertia and transactional animation registration.
- Added `eng/validate-control-debug.mjs`. It executes the complete Stage 2→9.10 cascade and then enforces the post-roadmap debug invariants. `build.sh`, `build.ps1` and CI now use this gate.
- Updated the historical Stage 9.7 validator to accept the retained owner-thread traversal stack as the allocation-free successor to the original `ArrayPool<int>` implementation.
- SDK remains exactly 8.0.100 / .NET 8; Avalonia remains exactly 11.2.5.
- The packaging environment still has no executable .NET SDK/Roslyn or physical OpenGL/WebGL2 context. The full static/JavaScript cascade passes here, but managed compilation/xUnit and hardware Windows/WebGL2 acceptance remain mandatory external checks.

## 0.1.0-alpha.9.10 — Stage 9.9 assets/serialization/API + Stage 9.10 production RC readiness

### Added

- Added `EngineAssetBindings2D` for stable persisted asset aliases mapped to runtime texture/font/tileset objects without serializing device-local handles.
- Added importer-declared asset dependencies, reverse dependency tracking and transitive invalidation in `AssetManager2D`.
- Added `StableEntityId2D` and `EngineSceneSerializer2D` format v2 covering built-in Sprite/Text/Shape/Vector/Tilemap/Camera/Animation state together with registered custom/physics codecs.
- Added high-level `EnginePrefab2D` / `EnginePrefabVariant2D`; prefab template IDs are remapped to fresh runtime stable entity IDs per instance.
- Added tilemap layer/chunk capture APIs required for deterministic scene persistence.
- Added named production workloads and CPU/GPU percentile, allocation, draw/command, memory and frame-pacing release budgets. `ProductionReadinessReport2D` writes target/backend/device results as machine-readable JSON without hiding unavailable GPU samples.
- Added pre-RC public API type snapshot and validation tooling.

### Changed

- `Engine2D.Save/Load/CapturePrefab` now use the high-level engine serializer instead of the hierarchy-only legacy path.
- `EditorSession2D` now operates on `Engine2D` and shares the application's complete save/load/prefab path.
- Render scheduling now accumulates intended deadlines and reports skipped deadlines/lateness across 60–240 Hz target rates.
- CI, `build.sh` and `build.ps1` now use the complete Stage 9.10 gate.

### Removed / breaking changes

- Renamed low-level `Avalonia2D.Scene.Composition.Entity2D` to `ComponentEntity2D`; application code should use `Avalonia2D.Engine.Entity2D`. No compatibility alias is retained.
- High-level prefab capture returns `EnginePrefab2D`; persistence of raw runtime GPU/node handles is not supported.

### Fixed

- Animation registration now preserves the selected clip even when initially stopped, so playback state can round-trip.
- High-level load restores stable runtime asset bindings after the lower scene table is rebuilt. Missing required bindings fail in preflight before destructive replacement.
- Prefab instances no longer reuse serialized stable IDs as runtime identity.
- Stable entity GUIDs are now allocated lazily on first persistence/identity use instead of on every runtime entity creation; destroyed subtree identities are retired incrementally from the World2D change journal.
- Append loading now accepts an existing asset alias only when its complete `StableAssetReference2D` is identical; conflicting references fail during preflight.
- Prefab capture limits built-in serialization to the selected subtree and releases its snapshot lease before the serializer takes another publication lease. Unrelated scene bindings cannot block prefab authoring.
- Prefab instantiation no longer merges unrelated authoring-time asset aliases into the target low-level asset table; actual prefab built-ins are still fully preflighted through `EngineAssetBindings2D`.
- Dependency invalidation removes the invalidated entry's owned content-dedupe mapping so unchanged source bytes cannot resurrect a stale derived import. Existing acquired handles remain valid until release.
- Retiring a stale asset slot cannot remove a newer replacement's content index, and content dedupe now requires equal dependency sets rather than content bytes alone.

### Performance / hardening

- Asset hot reload invalidation propagates through dependency graphs instead of requiring broad cache invalidation; stale unaddressable cache entries retire immediately once their final handle is released.
- Production GPU workloads fail readiness when GPU timing is unavailable rather than reporting a false pass.
- Frame pacing tracks deadline misses without shifting the entire cadence to each late wakeup.

### Validation

- Highest static gate: `node eng/validate-stage910.mjs`; it chains Stage 2→9.10, WebGL2 ABI v5 and the pre-RC public API snapshot.
- SDK remains 8.0.100 / .NET 8 and every Avalonia package remains 11.2.5.
- The archive-generation environment has no executable .NET SDK/Roslyn or physical GPU context, so compilation/xUnit and real Windows/OpenGL + Browser/WebGL2 performance acceptance are explicitly external. Do not tag 1.0 RC until those gates are green.

### Next-stage prerequisite

- The numbered audit roadmap is complete. Run the hardware/CI matrix from `VALIDATION.md`, fix measured regressions, then intentionally choose the RC package version and regenerate/freeze release artifacts.

## 0.1.0-alpha.9.8 — Stage 9.7 Physics2D 2.0 + Stage 9.8 GPU effects / RenderGraph 2.0

### Stage 9.7 — Physics2D 2.0

- Replaced the single-shape internal body model with generational fixtures and retained fixture proxies. Compound bodies can combine Circle, Box, Capsule, convex Polygon, Segment, Edge and Chain geometry with per-fixture material, density, sensor and collision filter state.
- Added flat-array `PhysicsBroadPhaseTree2D` with fat AABBs, predictive proxy movement and balancing. Overlap/ray/shape queries now query retained proxies before narrowphase instead of scanning all bodies.
- Added persistent fixture-pair contacts with cached warm-start impulses, sleeping/fixed-rotation controls and distance/revolute/weld joints.
- Added bounded continuous-collision/TOI processing and shape-cast API. Continuous collision is conservative and explicitly bounded; there is no silent opt-out when `Continuous` is requested.
- Added one bulk `World2D.SetTransforms(ReadOnlySpan<WorldTransformUpdate2D>)` publication per physics step and extended physics diagnostics/benchmarks.
- Upgraded physics component serialization to schema v2 with fixture arrays and v1 migration.
- Added `Stage97Physics2Tests` and a 4,000-static + 256-dynamic broadphase/solver benchmark.

### Stage 9.8 — GPU lighting/effects/animation/RenderGraph 2.0

- Replaced the fixed fullscreen all-lights loop with camera-culling plus one instanced additive light-volume draw for visible point lights. Lighting now consumes albedo, normal, occlusion and emissive channels and reports visible-light/upload/draw statistics.
- Kept particle simulation GPU-only through transform feedback, added drag/radial/tangential forces, bounded simulation substeps and persistent pending-time backlog instead of dropping excess simulation time or falling back to CPU.
- Added layered animation mixing with override/additive blending, masks, events and cross-fades, plus a typed parameter/trigger animation controller.
- Added RenderGraph transient/persistent lifetimes, first/last-use analysis, descriptor-compatible transient texture aliasing, reusable canvases and declared-access custom passes.
- Added real multisampled render targets and dedicated `ResolveTexture` RHI command. OpenGL and WebGL2 resolve with framebuffer blits and persistent resolve FBOs; multisampled resources are GPU-only render targets and cannot be sampled directly.
- Advanced the WebGL packet ABI to v5 for hardware resolve; added feature/sample-count capability reporting. Unsupported MSAA fails explicitly, with no CPU/shader-copy fallback.
- Updated Stage 6.8 demo paths for emissive lighting and 4× MSAA → hardware resolve. Added Stage 9.8 regression tests and Stage 9.7/9.8 static validation gates.

### Baseline / validation

- Platform baseline remains exactly SDK 8.0.100 / .NET 8 / Avalonia 11.2.5.
- Highest static gate is `node eng/validate-stage98.mjs`; build scripts and CI use it.
- Packaging environment still has no .NET SDK/compiler or physical GPU context; Roslyn/xUnit and real Windows OpenGL / Browser WebGL2 acceptance are required externally.

Detailed design: `Docs/PHYSICS_2_0_9_7.md` and `Docs/GPU_EFFECTS_RENDERGRAPH_2_0_9_8.md`.

## 0.1.0-alpha.9.6 — Stage 9.5 production text/vector/clipping + Stage 9.6 massive worlds/spatial

### Stage 9.5 — production text, vector graphics, masks and clipping

- Added a pluggable `ITextShaper2D` pipeline. The built-in `OpenTypeTextShaper2D` performs Unicode scalar normalization, grapheme-style clustering, script classification, directional runs, cluster-level font fallback, Arabic joining substitutions, ligatures, pair positioning and combining-mark attachment without calling Avalonia/Skia/platform text rendering.
- Font assets are now glyph-ID based and support both SDF and three-channel MSDF fields. `GlyphAtlas2D` uploads one RGBA atlas representation and the GPU shader evaluates the median distance with derivative AA.
- Added runtime TrueType-outline (`glyf`) compiler/import support with cmap/metrics/kern plus a portable GSUB/GPOS subset. CFF/CFF2 is explicitly rejected instead of silently rasterizing through a CPU/platform fallback; production CFF fonts can be supplied in precompiled A2DFONT2 form.
- Reworked `VectorPath2D`/tessellation with multiple contours, adaptive quadratic/cubic flattening, NonZero/EvenOdd fill, miter/bevel/round joins, butt/square/round caps, dash patterns and optional coverage fringe AA.
- Added GPU solid/linear/radial vector paints. Paint evaluation and final rasterization remain GPU-only.
- Promoted vector meshes into a first-class retained `VectorScene2D`, high-level `Entity2D.AddVector` component, `EngineAdvanced2D.Vectors`, `Engine2D.Step` publication, shared immutable frame snapshot, camera stack and global layer coordinator.
- Vector world-transform changes patch only vertex ranges associated with changed Node slots; dirty-entry range fan-out is bounded and collapses to one contiguous retained upload when heavily fragmented.
- Added stencil-tested pipeline variants for Sprite/Tilemap/Shape/Vector/Text. `RenderCanvasTarget2D` requires an explicit `Depth24Stencil8` target for non-zero stencil references; there is no presentation-surface or CPU fallback.
- Added camera-aligned `ClipMaskRenderer2D.PrepareView` for explicit GPU stencil mask composition.
- Hardened shaping around Arabic transparent marks/ZWJ and ZWNJ barriers; zero-width format controls no longer produce visible replacement quads. OpenType parsing now bounds glyph-local reads and GSUB/GPOS/cmap relative references, rejects duplicate/out-of-range table/glyph references, and fails malformed fonts explicitly.
- Corrected vector fill-fringe orientation and stroke outer-join construction; dashed/round-cap strokes and miter/round/bevel joins now share an explicit GPU coverage fringe path.

### Stage 9.6 — massive worlds, tilemaps, spatial queries and picking

- Added a shared Orthogonal / IsometricDiamond affine tile projection model used by rendering, visibility, streaming and queries.
- Large tile origins remain `long`; relative world↔tile conversion uses double precision and GPU vertices remain rebased floats. Critical paths no longer fold huge absolute tile coordinates into float values.
- Added `TilemapLargeWorldController2D` aligned origin rebasing with an explicit caller-applied local-world delta.
- Tile point/area queries, UV lookup and raycast now use the projection model. Raycast performs DDA in tile-coordinate space instead of scanning cells.
- Hardened large-world boundaries: tile-origin subtraction is checked, GPU-facing projection rejects non-finite/out-of-float-range coordinates and tells the caller to rebase, DDA transforms direction directly to avoid large-value cancellation, and traversal stops at `long.MinValue`/`long.MaxValue` rather than wrapping.
- Extended Tiled JSON import with isometric maps, infinite chunks, array/base64 data, zlib/gzip bounded decompression and Tiled transform flags. zstd remains an explicit offline/plugin concern rather than a hidden native/browser dependency.
- Added flat-array generational `DynamicAabbTree2D<T>` with insert/remove/update, point/area query and raycast; traversal scratch is pooled.
- Added `RenderPickingIndex2D<T>` on top of the dynamic tree, resolving topmost candidates by global layer, order-in-layer and stable sequence while leaving precise alpha/path tests to the returned K candidates.
- Updated the canonical text/vector demo with GPU gradients/AA paths and the massive tilemap demo with diamond-isometric projection.

### Validation / baseline

- Added `eng/validate-stage95.mjs` and `eng/validate-stage96.mjs`; Stage 9.6 is the highest static gate and still executes the complete successor-aware Stage 2→9.4 cascade plus the WebGL2 ABI contract.
- Added Stage 9.5/9.6 regression tests for shaping/ligatures/pair positioning/MSDF/vector coverage/stencil/high-level vector publication, >2^53 tile-origin precision, origin rebasing, generational spatial proxies, render-order picking, isometric base64+zlib Tiled import, Arabic joining controls, outer stroke joins, finite GPU-coordinate rejection and long-boundary DDA/rebase overflow behavior.
- **No platform migration:** SDK remains `8.0.100`, target framework remains .NET 8, and Avalonia-family packages remain exactly `11.2.5`.
- This archive environment still has no executable .NET SDK/compiler or physical GPU context. Managed compilation/xUnit and Windows/OpenGL + Browser/WebGL2 runtime acceptance are external required gates; static contracts do not substitute for them.

Detailed design: `Docs/PRODUCTION_TEXT_VECTOR_CLIPPING_9_5.md` and `Docs/MASSIVE_WORLDS_SPATIAL_9_6.md`.

## 0.1.0-alpha.9.4 — Stage 9.3 unified rendering + Stage 9.4 retained pipeline/batching 4.0

### Stage 9.3 — unified rendering architecture

- Replaced high-level fixed `Sprite → Tilemap → Shape → Text` composition with one globally sorted render-layer coordinator. Cross-family order is expressed by the shared integer `Layer`; same-layer family ties are deterministic.
- Added `RenderCanvasTarget2D` and `EngineRenderView2D` for bounded camera stacks, GPU render targets, viewport/scissor and explicit load/store semantics. All views reuse retained geometry.
- One `SceneSnapshotLease2D` is now captured per engine visual frame and shared by Sprite/Shape/Text/Tilemap/camera resolution, preventing mixed World publication versions inside one frame.
- Added structural Node2D binding for Text, Shape, Tilemap and Camera. Text/Shape transform-only World publications patch only instances associated with changed node slots; no relayout/retessellation on ordinary transform changes. Tilemap culling/render matrices inherit the owning node.
- Added ordering-publication versions to Sprite/Text/Shape and render-layer versions to tilemaps for retained invalidation/diagnostics. The high-level global layer schedule itself is derived from the exact prepared retained state for each view, avoiding both an O(scene-size) ordering pre-scan and a publication/schedule race.
- Added a canonical Stage 9.4 `Unified engine layers` demo scene exercising negative/positive cross-family layers and Node-bound camera/shape transforms on the high-level `Engine2D` API.

### Stage 9.4 — retained GPU pipeline and batching 4.0

- Replaced retained dirty `bool[] + int[] + Array.Sort(K)` bookkeeping with `DirtyIndexSet2D`, a two-level bitset that enumerates dirty indices monotonically and builds upload ranges without K-sized sorting. Sprite/Text/Shape retained paths use it.
- Added global layer to `SpriteBatch2D`; chunk building, visible-batch merging and explicit reorderable groups cannot cross a layer boundary even when material state matches.
- Engine camera-stack sprite views explicitly reuse one camera-independent retained master instance mirror. Shape/Text retain one instance buffer with per-view frame uniforms; tilemaps reuse retained chunk caches and per-view uniforms.
- Shape/Text Node-to-instance patch lookup now uses flat retained head/next arrays instead of `Dictionary<int,List<int>>`, avoiding object-per-node containers in the transform-only hot path.
- Sparse Shape/Text upload fan-out is bounded to 256 ranges; beyond that threshold the retained GPU buffer is refreshed contiguously rather than issuing an unbounded number of RHI writes.
- Global layer discovery consumes already-prepared retained batch/layer runs and tilemap layers, so ordinary frames do not rescan all renderable objects merely to build the cross-family schedule.
- Added retained-memory compaction through `EngineRenderer2D.TrimRetainedMemory()` and `UnifiedRenderStatistics2D` counters for retained GPU bytes, dirty-tracking CPU bytes, uploads, draw/batch counts and sprite pipeline/texture transitions.
- Removed the Stage 7 demo's explicit O(N) physics→shape transform-copy loop; Node-bound shape rendering consumes World publication deltas instead.
- Added Stage 9.4 regression tests for ordered dirty ranges, cross-layer sprite batching, ordering-publication invalidation and GPU canvas-target handle validation.

### Validation / baseline

- Added `eng/validate-stage94.mjs` and promoted build scripts/CI to it. The gate retains the full historical Stage 2→9.2 cascade and adds Stage 9.3/9.4 contracts.
- **No platform migration:** SDK stays `8.0.100`, target framework stays .NET 8, and all Avalonia-family packages stay exactly `11.2.5`.
- No CPU/software raster fallback was added. Production rendering remains OpenGL/WebGL2.
- Packaging environment has no .NET SDK or physical GPU context; managed compilation/xUnit and Windows/browser GPU acceptance remain external required gates.

Detailed design: `Docs/UNIFIED_RENDERING_9_3.md` and `Docs/RETAINED_PIPELINE_9_4.md`.

## 0.1.0-alpha.9.2 — Stage 9.1 diagnostics/showcase + Stage 9.2 RHI residency/streaming

### Fixed platform baseline

- **Project constraint:** keep **.NET 8** (`global.json` SDK 8.0.100) and **Avalonia 11.2.5**. Stage 9.1 does not migrate either dependency. Future stages must preserve this unless the project owner explicitly changes the requirement.

### Stage 9.1 — diagnostics and canonical showcase

- Added `EngineDiagnostics2D` with Production / Development / Profiling modes. Expensive per-frame managed allocation accounting and GPU timing are disabled in Production; the canonical demo selects Profiling intentionally.
- Extended `Performance.Frame` JSONL telemetry with logical GPU bytes, retained CPU bytes, bootstrap bytes, pending upload bytes, staging high-water allocation, residency counts and registry ACK/serial state.
- Added a one-click structured `EngineDiagnosticBundle2D` JSON export to the demo. Desktop log is now `logs/avalonia2d-stage92.jsonl`.
- Promoted the existing Desktop + Browser demo to the canonical Stage 9.2 showcase. Sprite stress profiles are 10k / 100k / 1M. The 1M population is created lazily on the simulation-owner thread; default remains 100k. Existing text/vector/tilemap/lighting/particles/physics/post-FX scenes remain available.

### Stage 9.2 — RHI 4.0 residency and upload lifetime

- Added explicit `RhiResourceResidency2D`: `Retained`, `Streaming`, `GpuOnly`, `GpuMutable`, plus `Automatic` policy resolution. Dynamic/copy-destination buffers default to Streaming; transform-feedback buffers default to GpuMutable; ordinary immutable/reconstructible resources remain Retained.
- Removed the mandatory full managed `byte[]` mirror from Streaming/GpuMutable buffers. Uploads now live in reusable ref-counted `RhiUploadArena2D` pages only until the registry journal and backend submission scratch release them.
- Replaced the long-lived `RhiRegistrySubmissionLease2D`/Monitor submission lock with backend-owned immutable delta records. `CaptureSubmissionDelta` holds the registry lock only while validating/copying metadata and retaining staging slices; GPU upload/draw execution occurs unlocked.
- Added explicit backend acknowledgement (`AcknowledgeSubmission`). Unacknowledged Streaming/GpuMutable upload payloads may never be evicted from the bounded journal. Overflow fails before mutation instead of silently corrupting GPU state. Retained history may still coalesce/reconstruct from authoritative CPU state.
- Added reverse RHI dependency tracking so resource destruction validation no longer scans every resource.
- Added context-generation invalidation. Retained sprite buffers, tilemaps, text and shape/vector renderers explicitly republish retained owner state. GPU transform-feedback particle state is marked GpuMutable and deterministically reseeded after context loss rather than restored from a stale CPU mirror.
- Full reconstruction now refuses a silent history-gap recovery when non-retained authoritative GPU state cannot be reconstructed; callers must use the explicit context invalidation/republication path.
- OpenGL no longer creates `glFenceSync` + `glFlush` on every ordinary frame. A retirement fence is inserted only when GPU resources are pending deletion. GPU timer queries run only in Profiling mode.
- WebGL packet ABI advanced to v4. Header flags independently request GPU timing and a retirement fence. Normal frames do not unconditionally execute `fenceSync`, `flush`, or timer-query work.
- WebGL/OpenGL ACK only after successful backend submission. Backend delta scratch is released immediately after synchronous consumption, so a large staging page can be reused by the next frame instead of remaining pinned until the next capture.
- Streaming bootstrap release is tracked in creation-serial order; successful ACK no longer scans every live RHI resource each frame.
- A fresh OpenGL device/context now forces the first full registry reconstruction explicitly. This is required after the old context already ACKed/trimmed streaming history; resource-owner context invalidation runs before that reconstruction.

### Regression/validation changes

- Replaced Stage 8.3 tests that asserted full retained mirrors/submission locking with Stage 9.2 tests for streaming residency, non-blocking capture, ACK lifetime, GPU-mutable semantics, context invalidation and bounded-journal safety.
- Historical static gates were made successor-aware where Stage 9.2 intentionally replaces Stage 8.3/8.5.1 RHI implementation details; their unrelated architecture guards remain active.
- Added `eng/validate-stage92.mjs`; build scripts and CI use it as the highest static gate.
- Static Stage 2→8.5.1 successor checks, C# source guards and WebGL2 module/packet checks pass in the packaging environment.
- This packaging environment has no .NET SDK or physical OpenGL/WebGL2 context; Roslyn/xUnit and actual Windows/browser GPU acceptance remain external required gates.

Detailed implementation/handoff: `Docs/STAGE_9_1_9_2.md`.

## 0.1.0-alpha.8.5.1 — Stage 8.5 debug/correctness hardening

### Audit scope

- Rechecked the completed Stage 8.1–8.5 roadmap against the actual runtime paths instead of relying only on the stage validators.
- Preserved the GPU-only OpenGL/WebGL2 rendering contract, K-sized sprite mutation/upload architecture, retained chunk visibility and Avalonia 11.2.5 pin.

### Correctness fixes

- Added `Scene2D.CapturePublishedCamera()` and moved scene-bound Shape/Text/ClipMask/VectorMesh/GPU-particle/tilemap rendering to immutable published camera state. VectorMesh no longer invalidates at fixed-step rate; particles now react to `CameraPublished`.
- `SceneSnapshotLease2D` now carries the primary `CameraSource` identity captured with the immutable camera snapshot. Custom sprite views that reference the primary camera no longer read unpublished mutable state, and camera subscriptions are reconciled correctly when the primary camera object is replaced without allocating on ordinary camera publications.
- Scene-bound tilemaps now follow `Scene2D` directly. Replacing the primary camera no longer recreates retained tilemap renderer objects.
- Fixed generational sparse-component cleanup so delayed `NodeDestroyed` records for generation N cannot remove Stage 8.5 bindings from generation N+1 after World2D slot reuse.
- Fixed Stage 8.4 shared retained-master patch delivery: a fresh/invalid view can no longer suppress K-sized GPU patches for the one camera-independent master mirror.
- Added allocation-free RHI submission leases. OpenGL/WebGL2 now keep borrowed journal entries and retained buffer/texture mirrors immutable through backend consumption; cross-thread writes block and re-entrant same-thread writes fail explicitly.
- Made RHI render-pipeline/bind-group/render-target validation + creation atomic under the registry lock, closing dependency-destroy races.
- Fixed frame-transaction notification suppression so it applies only to mutations made by the scope owner thread. A concurrent resource mutation can no longer lose the surface invalidation merely because the render thread is recording a frame.
- Hardened RHI buffer/attribute/bind-group/draw range validation against signed-integer overflow. Adversarial `offset + size` values can no longer wrap and pass managed validation before reaching OpenGL/WebGL2.
- Made both `ReleaseSimulationOwnership()` and `ClaimSimulationOwnership()` transactional at the Engine2D ownership-unit boundary. Failed rollback is surfaced instead of silently swallowed; World2D is claimed last to avoid rollback through its queued-command release precondition.
- Hardened `GpuSurfaceControl2D.BindEngine`: existing frame sources/running hosts fail fast, ownership is transferred before callbacks/frame-source exposure, partial construction is rolled back, and rollback failures are aggregated instead of masking the original bind failure.
- Hardened `EngineRenderer2D` lifetime: tilemap topology rebuild now has strong replacement semantics, constructor failure cleans already-created renderer state, and disposal continues through all child renderers while aggregating cleanup errors.
- Binding disposal now attempts simulation-ownership reclamation even if GPU renderer disposal fails, preventing a cleanup exception from stranding the mutable engine stores in the released owner=0 state.
- Updated Stage 6.8 lighting demo camera capture to the same published-camera contract.

### Regression coverage / validation

- Added regressions for unpublished camera isolation, primary-camera-backed custom sprite views across camera replacement, borrowed RHI state lifetime/re-entrant mutation, foreign-thread invalidation during a frame transaction, integer-overflow range rejection, fresh-view retained-master patches, ownership release rollback, competing ownership claims and reused generational slots.
- Added `eng/validate-stage85-debug.mjs`; build scripts/CI now use it as the highest static gate.
- Static Stage 2→8.5.1 validation and WebGL module checks pass in the packaging environment.
- The packaging environment still has no .NET SDK or real GPU context, so Roslyn/xUnit and Windows/OpenGL + Browser/WebGL2 runtime acceptance remain required external gates.

Detailed audit: `Docs/DEBUG_AUDIT_8_5_1.md`.

## 0.1.0-alpha.8.5 — Public API 2.0 and unified entity/component model

### Breaking API redesign

- Removed the transitional `EngineWorld2D` implementation without a compatibility wrapper. New applications construct the runtime through `Engine2D.CreateBuilder().Build()`.
- Added `EngineScene2D` and lightweight generational `Avalonia2D.Engine.Entity2D` handles for hierarchy, transform, enabled state, parenting and child creation.
- Added one entity-oriented built-in component surface for Sprite, Text, Shape, Tilemap, Camera, Physics and Animation plus generic struct components.
- Moved deliberate low-level access under `EngineAdvanced2D` instead of exposing store/RHI plumbing as the ordinary application API.

### Threading and lifecycle

- Made the single-writer simulation contract explicit at the public API boundary. Direct entity/component/writer mutation requires the simulation owner thread.
- Added capacity-bounded `EngineCommandQueue2D` for cross-thread UI/network/background authoring. `TryPost` reports saturation, `Post` fails fast, the fixed-step drain has its own budget, and pending count is maintained with atomics rather than traversing `ConcurrentQueue.Count`.
- Added `EngineWriters2D` with direct access to the Stage 8.2 stack-only `SpriteMutationWriter2D` and bulk transform path for high-throughput simulation code.
- Added `GpuSurfaceControl2D.BindEngine` / `EngineSurfaceBinding2D`, which transfers World/ComponentWorld/SpriteStore/Physics ownership as one unit to Desktop dedicated-thread or Browser cooperative simulation and releases it on `ExecutionEnding`. Bounded-shutdown timeouts now defer binding teardown instead of racing a still-live simulation callback.
- `Engine2D.Step` now owns bounded posted-command drain, animation, physics synchronization/step, scene publication and retained Sprite/Text/Shape/Tilemap publication. Physics synchronization statistics combine both pre/post-scene sync windows. `Engine2D.Dispose` reclaims an explicitly released ownership unit before destroying physics bindings and rejects disposal from a different live owner thread.
- Construction options are snapshotted; mutable `PhysicsWorldOptions2D` references supplied to the builder cannot mutate the built runtime through `Engine2D.Options`.

### Unified component storage

- Added sparse built-in component bindings keyed by generational `NodeHandle2D` slots. Animation and tilemap iteration use dense swap-remove arrays rather than scanning all entity slots.
- Entity destruction cleanup consumes the `World2D` change journal and is proportional to actual `NodeDestroyed` changes; a full binding sweep is reserved for a real journal history gap.
- Sprite components remain directly node-attached through `SpriteDescriptor2D.Node`, preserving Stage 8.1–8.4 retained transform/planner paths without per-frame wrapper synchronization.
- Physics remains a native typed `ComponentWorld2D` component synchronized by `PhysicsComponentSystem2D`.
- Text/Shape scenes now expose generational `IsAlive` checks so the high-level façade does not treat a merely syntactically valid handle as live.

### GPU integration and CPU scheduling

- Added `EngineRenderer2D`, a single `IRhiFrameSource2D` composing retained GPU Sprite, Tilemap, Shape and Text renderers. There is no Canvas2D/WebGL1/software/CPU raster fallback.
- Tilemap renderer topology is rebuilt only when entity tilemap topology or primary camera identity changes; ordinary tile edits and unrelated Sprite/Text/Shape/Physics/Animation component topology no longer recreate tilemap GPU renderers.
- `Scene2D` now supports a replaceable primary `Camera2D` via `SetPrimaryCamera` without rebuilding world topology.
- Text and Shape renderers now invalidate on `CameraPublished` rather than every `FixedUpdated`, removing another unnecessary simulation-rate render-request source while retaining publication-driven redraws.
- Stage 8.4 100k sprite showcase/performance diagnostics remain active specifically to detect API-layer regressions in publication recovery, K-patching, retained ordering and GPU-biased chunk culling.

### Validation, demo and documentation

- Added `Stage85PublicApiTests` covering builder/entity composition, recursive lifetime cleanup, hot-writer change coalescing, posted authoring, ownership transfer/disposal, animation and primary-camera replacement.
- Added `Demo/Avalonia2D.Demo/Scenes/Stage85EngineApiExample2D.cs` as the canonical application-facing API sample while preserving the existing massive-sprite runtime showcase.
- Added `Docs/PUBLIC_API_2_0_8_5.md`, Stage 8.5 handoff/known-issues/validation updates and `eng/validate-stage85.mjs`.
- Updated historical Stage 7.0/debug/Stage 8.4 validators to accept intentional successor API/invalidation changes while preserving their original architectural guards.
- Build scripts and CI now enter through the complete Stage 2→8.5 validation cascade.
- Desktop structured log is now `logs/avalonia2d-stage85.jsonl`.
- Engine version is now `0.1.0-alpha.8.5`; Avalonia remains pinned exactly to **11.2.5**.

## 0.1.0-alpha.8.4 — GPU-biased visibility, persistent ordering and massive sprite rendering

- Replaced camera-dependent visible-set rebuilds with one camera-independent retained `MasterOrderState`. Strict layer/order/stable-sequence sorting now runs only on bootstrap or real structural topology/order changes, not on pan/zoom.
- Added persistent ordered `RenderChunkState` ranges with configurable target size/world extent and retained per-chunk batch metadata.
- Added a balanced order-preserving chunk hierarchy. Camera views cull coarse hierarchy nodes/chunks on CPU, submit surviving contiguous retained ranges, and let OpenGL/WebGL2 naturally clip individual off-screen sprites on the GPU.
- Transform/node K-mutations now update only affected retained instances, chunk bounds and hierarchy ancestors. Compatible texture/material mutations rebuild only affected chunk batch metadata. Layer/order/create/destroy/renderability/reorderable-topology changes remain explicit structural rebuilds.
- Multiple cameras now share one camera-independent frame-in-flight retained sprite instance mirror. Per-camera state is reduced to uniforms plus selected chunk/batch ranges; camera-only movement produces no sprite-instance uploads after mirror warm-up.
- Added bind-group command suppression for consecutive sprite batches resolving to the same bind group.
- Extended `SpriteRendererStatistics2D` with retained logical sprite count, total/submitted render chunks and hierarchy test count. Stage 8.4 HUD/logs expose GPU candidates and chunk-cull timings rather than implying exact per-sprite CPU visibility.
- Added `Stage84GpuBiasedVisibilityTests`: camera-motion no-sort/no-patch behavior, K transform patches, hierarchy-bound updates, strict structural reorder, distant chunk rejection, zero-allocation camera planning, shared multi-camera mirror and zero camera-only instance upload after warm-up.
- Added `RunMassiveCameraChunkCulling()` benchmark cases for 100k, 250k and 1M logical sprites. Camera-only benchmark frames reject unexpected structure/patch changes and report hierarchy tests, chunk hits, GPU candidates, ordering time and managed allocation.
- Updated the canonical Desktop/Browser showcase to Stage 8.4, added aggressive 100k render-chunk policy for the CPU regression scene and structured diagnostics `spriteRetained`, `spriteChunks`, `spriteChunkHits`, `spriteChunkTests`, `gpuCandidates`, `chunkCullMs`.
- Desktop structured log is now `logs/avalonia2d-stage84.jsonl`.
- Added `Docs/GPU_BIASED_VISIBILITY_8_4.md` and `eng/validate-stage84.mjs`; build scripts/CI now enter through Stage 8.4 while retaining the Stage 2→8.3 validation cascade. Stage 8.3 validation was made successor-aware without weakening its RHI architecture checks.
- Engine version is now `0.1.0-alpha.8.4`. Avalonia remains pinned exactly to **11.2.5**.

## 0.1.0-alpha.8.3 — RHI Streaming/Registry 3.0 and render scheduling

### Added

- Added a bounded typed `RhiRegistryChange2D` ring journal (`8192` entries), allocation-free wrapped `RhiRegistryChangeSequence2D` incremental views, and backend-owned reusable `RhiRegistryDeltaBuffer2D` scratch for full reconstruction.
- Added public stack-only `RhiResourceUpdateBatch2D` / `BeginUpdateBatch()` for coalescing external resource-change notifications without hiding resource mutations.
- Added buffer-range and compatible texture-row coalescing with cumulative raw/coalesced mutation counters.
- Added Stage 8.3 RHI regression tests, an RHI streaming benchmark, runtime RHI journal/coalescing diagnostics and `Docs/RHI_STREAMING_REGISTRY_8_3.md`.

### Changed

- `RhiRegistryChange2D` no longer carries a generic `object Payload`. Create, buffer-update and texture-update data are typed inline fields, eliminating value-type payload boxing on the streaming path.
- `RhiResourceRegistry2D.CaptureDelta` no longer builds LINQ/`ImmutableArray` results. Incremental capture finds the first newer serial with a binary search and returns a logical view over the fixed journal ring, including wrapped segments, without copying K large change structs into backend scratch. Its indexer and both backend consumers use `ref readonly` traversal to avoid a second per-item struct copy. Full reconstruction alone uses the reusable consumer buffer.
- Reconstructible buffer/texture state is now the transport source for resource updates and full snapshots. Journal records carry source array + offset/stride metadata rather than allocating payload byte arrays.
- `WriteTextureRegion` writes rows directly into the retained texture mirror. OpenGL consumes the retained stride through `GL_UNPACK_ROW_LENGTH`; WebGL2 copies those rows directly into its persistent high-water binary packet buffer.
- OpenGL resource-delta application caches streaming buffer/texture bindings for the duration of the delta and clears them once before render-command execution.
- `RenderSurface2D.RecordFrame` now opens a resource frame transaction, so dynamic resource writes used by the frame being recorded do not recursively invalidate/schedule another frame.
- Registry notification state is evaluated while the mutation lock is already held, removing a second monitor enter/exit per hot `WriteBuffer`/`WriteTextureRegion` call.
- WebGL packet ABI remains version 3; only managed delta preparation changed.

### Removed

- Removed `Queue<RhiRegistryChange2D>` journal storage.
- Removed `object Payload` update transport and buffer/texture value-type boxing.
- Removed changed-registry LINQ/`ToImmutableArray()` materialization.
- Removed per-texture-update tightly packed temporary `byte[]` allocation.
- Removed full-snapshot retained-data cloning.
- Removed per-write recursive render invalidation while an `IRhiFrameSource2D` is recording the current frame.

### Fixed

- Preserved replay correctness when a journal tail is coalesced after a backend already consumed its previous serial: the replacement record carries the new serial and complete merged final range.
- Preserved bounded-history recovery: a backend that genuinely falls behind the journal floor receives a dependency-ordered full GPU resource snapshot.
- Preserved context-recreation semantics while removing transient update copies by retaining one reconstructible CPU mirror where the resource contract requires it.

### Performance

- Steady incremental RHI delta capture is allocation-free and does not copy the K journal records; full-reconstruction scratch is reusable after its high-water capacity is reached.
- Incremental registry work is `O(log J + K)` rather than scanning/filtering/materializing the full retained journal every submission.
- Adjacent dynamic-buffer writes can collapse to one driver/packet update range; compatible texture row writes can collapse vertically.
- OpenGL avoids bind/unbind churn per streaming update and avoids tight texture repacking on the managed CPU.
- Current-frame dynamic resource writes no longer generate one extra render request each, preventing scheduler amplification under high sprite/update counts.

### Validation

- Added `eng/validate-stage83.mjs`; build scripts and CI now enter through Stage 8.3 while retaining the complete Stage 2→8.2/debug-hardening/WebGL2 cascade.
- Stage 8.3 tests cover buffer coalescing, replay after serial advancement, mutation-order boundaries, retained strided texture transport, clone-free full snapshots, zero-allocation incremental delta capture, wrapped-ring traversal without growing full-snapshot scratch, notification batching, frame-transaction invalidation suppression and real history gaps.
- Added `RunRhiStreamingRegistry` benchmark for repeated 32×64-byte adjacent dynamic-buffer writes plus incremental delta capture.
- Shared Desktop/Browser showcase now identifies Stage 8.3 and Desktop structured logs use `logs/avalonia2d-stage83.jsonl`.
- Engine version is now `0.1.0-alpha.8.3`; Avalonia remains pinned exactly to **11.2.5**.

### Breaking changes

- Internal backend integration no longer consumes immutable registry deltas or generic `Payload`; custom/in-tree RHI backends consume the borrowed typed change sequence during submission and keep reusable `RhiRegistryDeltaBuffer2D` storage for full reconstruction.
- Full-snapshot/update payloads reference retained registry arrays rather than cloned arrays. Registry mutation during submission is explicitly invalid and detected by the backend serial race guard.
- Resource-change notification batching semantics are explicit: writes inside `RenderSurface2D.RecordFrame` are intentionally non-invalidating because they are submitted by that same frame.

### Next-stage prerequisites

- Stage 8.4 must preserve the typed/reusable RHI and current-frame scheduling contracts while reworking camera-motion visibility and ordering.
- The next target is persistent render chunks/islands, retained order buckets and coarse visibility so 100k–1M logical sprites do not rebuild/sort the full visible set when the camera moves.

### Validation status in the delivery environment

- Node/static source/architecture/WebGL2 contract validation is executable here and is run before packaging.
- This environment has no executable .NET SDK, C# compiler or physical OpenGL/WebGL2 runtime. Roslyn compilation, xUnit execution and real-device performance are not claimed locally; clean Windows `build.ps1` plus Browser build/run remain mandatory acceptance gates.

## 0.1.0-alpha.8.2 — Zero-allocation Sprite Pipeline 3.0

### Performance architecture

- Removed the per-visible-sprite `InstanceVersions` mirror and the O(visible-N) retained upload scan from incremental sprite frames. `SpriteRenderPlanner2D` now emits the exact visible output indices whose GPU instance bytes changed.
- Added a monotonic per-view `StructureVersion`. Structural/camera/order/visibility-set rebuilds invalidate every frame-in-flight GPU mirror explicitly; ordinary transform/color/UV/material changes preserve the retained layout.
- Reworked `RetainedSpriteInstanceBuffer2D` into a direct-patch fan-out model. Each frame-in-flight mirror accumulates only the K dirty output indices it has missed, coalesces duplicates, forms upload ranges from that K-sized set, and never compares all visible instance versions.
- Fixed an adjacent retained-mirror correctness hole discovered during the rewrite: a same-count structural reorder now invalidates all frame-in-flight mirrors instead of relying on the currently selected frame slot to receive a full upload.
- Replaced `SpriteSpatialIndex2D`'s `Dictionary<long, Cell>`/reference-cell grid with flat open-addressed `CellTable` arrays and intrusive struct memberships. Occupied cells no longer allocate managed `Cell` objects; backward-shift deletion avoids tombstone accumulation.
- Added a same-cell transform fast path to `SpriteSpatialIndex2D`. Animated sprites retain existing intrusive memberships when their selected tier and covered cell range do not change; only their bounds are refreshed.
- `Clear()` on the spatial index retains hash-table and membership capacity, so a legitimate full rebuild no longer recreates thousands of managed cell objects after warm-up.

### High-throughput mutation API

- Added public stack-only `SpriteMutationWriter2D`, created by `SpriteStore2D.BeginMutationBatch()`. It writes directly into dense sprite arrays while coalescing change masks per sprite slot.
- Multiple property changes to one sprite inside a mutation batch now produce one journal record on commit instead of one record per setter call. This is the intended simulation hot-loop API; the existing `Sprite2D`/individual setters remain the ergonomic façade.
- `SpriteStore2D.SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D>)` now uses the same coalescing machinery, so duplicate handles in a bulk transform span publish only their final transform with one change record.
- Direct store mutation, publication, command flushing and ownership release fail fast while a mutation writer is active. `GetDescriptor` remains readable on the owner thread.
- The 100k/1k canonical stress scene now exercises `SpriteMutationWriter2D` directly and no longer requires a persistent 100k-entry transform-update scratch array.

### Tests, benchmarks and validation

- Added Stage 8.2 tests for frame-in-flight direct-patch accumulation, structural mirror invalidation, exact planner patch indices, mutation-mask coalescing, duplicate bulk transforms, steady-state writer allocation, spatial clear/repopulate reuse and moving-grid allocation stability.
- Added a dedicated 100k/1k mutation-writer benchmark and moved the producer/render-rate mismatch benchmark onto the writer path.
- Added `eng/validate-stage82.mjs`; build scripts and CI now enter through Stage 8.2 while preserving the complete Stage 2→8.1/debug-hardening/WebGL2 cascade.
- Historical Stage 6.1/6.2 validators were made successor-aware: they accept the Stage 8.2 direct-patch and mutation-writer implementations instead of requiring the superseded version-array/dictionary/demo scratch details.
- Updated the shared Desktop/Browser showcase identity and structured desktop log to `logs/avalonia2d-stage82.jsonl`.
- Engine version is now `0.1.0-alpha.8.2`; Avalonia remains pinned exactly to **11.2.5**. No Canvas2D, WebGL1, software raster or CPU rendering fallback was introduced.

### Validation status in the delivery environment

- `node eng/validate-stage82.mjs` and the complete chained static/source/architecture/WebGL2 contract suite pass before packaging.
- This packaging environment still has no executable .NET SDK, C# compiler or physical OpenGL/WebGL2 runtime. Roslyn compilation, xUnit execution and real-device performance are therefore not claimed locally; clean Windows `build.ps1` and Browser builds remain mandatory acceptance gates.

## 0.1.0-alpha.8.1 — CPU hot-path recovery / asynchronous publication correctness

### Fixed

- Removed the Stage 7.0 `N+1` sprite-publication assumption that caused every renderer-skipped simulation publication to trigger a full 100k-sprite planner/spatial rebuild.
- Added a bounded render-visible sprite publication journal to `SpriteSnapshotPublisher2D`. Renderers now consume every change record between their last applied publication and the immutable snapshot currently being rendered.
- Coalesced repeated `(sprite slot, change mask)` records before cache mutation, so multiple 120/240 Hz simulation publications can collapse to one final cache update per dirty sprite.
- Restricted `FullRebuild` to bootstrap, publication rewind/reset and genuine bounded-history gaps.
- Removed unconditional `Scene2D.FixedUpdated` invalidation from `SpriteRenderer2D`; invalidation now follows actual sprite/world/camera/texture publication and custom render-view camera changes.
- Added `World2D.Published`, emitted only when the immutable world publication version advances.
- Decoupled Scene camera/input/step publication from world mutation publication so camera-only fixed updates remain render-visible.

### Profiling and diagnostics

- Split frame CPU time into recording and submit phases.
- Split RHI submit CPU time into registry-delta, backend-prepare and backend-execute phases on both OpenGL and WebGL2.
- Added simulation fixed-step callback timing.
- Added sprite timings for snapshot apply, view planning, spatial query, ordering and retained upload planning.
- Added sprite publication diagnostics: raw journal records, coalesced changed slots, skipped publications, history-gap and full-rebuild flags.
- Added `FrameCpuBreakdown2D` to bounded profiler samples.
- Extended the built-in GPU-surface HUD so the old aggregate `CPU` label is explicitly `frame CPU` and the new phase split is visible.
- Demo writes periodic structured `Performance.Frame` logs and warnings for unexpected post-bootstrap sprite history gaps/full rebuilds. Desktop persists the structured stream to `logs/avalonia2d-stage81.jsonl`; Desktop/Browser can copy the in-memory recent log from the showcase UI.

### Showcase, tests and validation

- Reworked the canonical shared Desktop/Browser demo's first scene into the 100k-sprite asynchronous-publication CPU stress test.
- Added simulation selectors for 60/120/240 Hz and render selectors for 30/60/120 FPS.
- Added Stage 8.1 regression tests for 1/2/5/12/120 skipped publications, change-mask aggregation, camera-only publication and world publication events.
- Added benchmark cases for 120/60, 120/30, 240/60 and 240/30 producer/render rates.
- Added `eng/validate-stage81.mjs`; `build.sh`, `build.ps1` and CI now enter through this gate while retaining the full Stage 2→7.0/debug-hardening cascade.
- Historical Stage 7.0 validation now accepts later engine versions rather than incorrectly pinning all future milestones to `alpha.7.0`.
- Avalonia remains pinned exactly to **11.2.5**. No Canvas2D, WebGL1, software raster or CPU rendering fallback was added.

### Validation status in the delivery environment

- Node/static source architecture and WebGL2 contract validation is available and is run before packaging.
- The delivery environment has no executable .NET SDK or real OpenGL/WebGL2 context. Roslyn compilation, xUnit execution and runtime performance acceptance are therefore not claimed locally; clean Windows `build.ps1` and Browser builds remain mandatory acceptance gates.


## Windows compile/runtime hotfix #3 — camera API + cross-thread render invalidation

### Fixed

- Fixed the real Windows `CS1061` in `Stage70SystemsDemo2D`: `Camera2D` has no `OrthographicHeight` member. The demo now expresses the intended 520-world-unit visible height through the existing `VirtualResolution.Y / Zoom` camera contract instead of inventing a second projection API.
- Fixed the Desktop runtime `InvalidOperationException: Call from invalid thread` reported by the dedicated simulation worker. Scene/camera/shape invalidation legitimately originates on the simulation owner thread, propagates through `IRhiFrameSource2D.Invalidated` and `RenderSurface2D.Changed`, and can therefore call `IRenderSurfacePresenter2D.RequestRender()` off the Avalonia UI thread. `OpenGlSurfacePresenter2D` now coalesces cross-thread requests and posts the actual `RequestNextFrameRendering()` call to `Dispatcher.UIThread`.
- Hardened `WebGlSurfacePresenter2D` to the same presenter contract. Cross-thread requests no longer inspect/initialize browser visual state directly; they only publish a pending-render flag and schedule one dispatcher invalidation. Scheduling uses an interlocked gate rather than a racy boolean.
- Documented `IRenderSurfacePresenter2D.RequestRender()` as a cross-thread-safe API so future backends cannot reintroduce this simulation→UI thread-affinity bug.
- Extended `eng/validate-debugpass.mjs` with regression guards for the actual `Camera2D` API and both presenter thread-marshalling paths.
- Avalonia remains pinned exactly to **11.2.5**.

### Validation status

- Full locally executable Stage 2→7.0 + debug-hardening + WebGL2 validation cascade passes after this hotfix.
- The packaging environment still has no executable .NET SDK, so the supplied Windows build remains the authoritative managed compiler/runtime gate.

## Windows compiler-log hotfix #2 — semantic/API compile blockers

### Confirmed compilation blockers fixed

- Fixed `CS0123` on `Scene2D.FixedUpdated` subscriptions in `ShapeRenderer2D`, `VectorMeshRenderer2D` and `TextRenderer2D` by adding exact `SceneFixedUpdateEventArgs2D` handler overloads while retaining the `EventHandler` overload used by retained scene publications.
- Fixed `CS8156` in `TextLayoutEngine2D`: `List<T>` indexers are value-returning, so logical glyphs are now read by value rather than through an invalid `ref readonly` alias.
- Fixed `CS1657` in render-graph post-processing and pre-emptively across lighting/clipping/custom post-FX helpers: the stack-only `RhiRenderPassEncoder2D` facade is passed by value instead of by `ref`. The facade only wraps the shared command encoder owner, so this preserves command semantics while allowing `using var pass` call sites to compile.
- Fixed `CS8852` in `TilemapChunkStreamer2D`: readonly `ResidentChunk` records are updated with a `with` expression rather than assigning an init-only positional property.
- Fixed the independent Demo `CS0246` for `NodeHandle2D` by importing `Avalonia2D.Scene.World` in `Stage6RetainedDemo2D`.
- Audited all remaining `CS0234/CS0246` entries from this compiler log. The Render2D feature namespaces/types (`Assets`, `Tilemaps`, `Text`, `Shapes`, `PostProcessing`, `Picking`, `Particles`, `Lighting`, `Clipping`, `Animation`) exist, are public, are included by the SDK project glob, and are already imported by the Demo. Those diagnostics are downstream from the Render2D project failing before it can emit a current reference assembly; duplicate compatibility types were not added.
- Extended `eng/validate-debugpass.mjs` with regression guards for the exact event signatures, List indexer rule, render-pass by-value contract, readonly streaming record update and Demo `Scene.World` import.
- Avalonia remains pinned exactly to **11.2.5**.

### Validation status

- The complete locally executable Stage 2→7.0 + debug-hardening + WebGL2 validation cascade passes after the hotfix.
- The packaging environment still cannot execute the .NET SDK, so Roslyn/MSBuild compilation is not claimed locally. This hotfix is driven by the second real Windows compiler log; the next clean Windows `build.ps1` run remains the authoritative managed-build gate.

## Windows compiler-log hotfix — post control debug-hardening

### Confirmed compilation blockers fixed

- Fixed invalid multiline C# raw-string usage in GLSL sources for lighting, GPU particles, post-processing, custom post-processing and vector-mesh rendering. The same malformed shader literal pattern was also removed from the Stage 6.8 demo before it could surface as the next compilation failure. Shader source now uses valid verbatim multiline strings; GPU/RHI behavior is unchanged.
- Fixed `System.Math.Min` name resolution in `Avalonia2D.Scene.Composition.ComponentWorld2D` and `Avalonia2D.Scene.Input.InputState2D`. Because the assembly also contains the namespace `Avalonia2D.Scene.Math`, bare `Math.Min` bound to that namespace and produced `CS0234`; the calls are now explicitly qualified as `global::System.Math.Min`.
- The reported missing `Avalonia2D.Scene.Composition` / `ComponentWorld2D` / `ComponentCodec2D<T>` / `SerializedComponent2D` / `PointerDeviceKind2D`, missing Physics/Serialization metadata and Demo metadata errors were downstream failures caused by the Scene/Render2D projects not producing reference assemblies. Their source definitions/project references are present and retained; the primary blockers above were fixed instead of adding duplicate types or compatibility shims.
- Extended `eng/validate-debugpass.mjs` with compiler-regression guards that reject the malformed `"""#version ...` multiline shader form, reject unqualified `Math.Min` in the affected Scene files, and assert the cross-project composition/input public types required by Physics, Serialization and Avalonia integration.
- Avalonia remains pinned exactly to **11.2.5**. No Avalonia 12 dependency or API was introduced.

### Validation status

- Re-ran the complete Stage 2→7.0 source/architecture/WebGL2/debug-hardening cascade after the fixes: all available validators pass.
- The packaging environment still has no executable .NET SDK, so a local Roslyn/MSBuild rebuild cannot be truthfully claimed here. This hotfix is based on the real Windows compiler diagnostics supplied after the previous delivery; the next Windows `build.ps1` run is the authoritative confirmation that no later semantic errors were hidden behind the original parser failures.

## Control debug-hardening pass — post 0.1.0-alpha.7.0

### Compilation-risk and lifecycle hardening

- Kept every Avalonia package pinned exactly to `11.2.5`; no Avalonia 12 migration or API dependency was introduced.
- Added `eng/validate-debugpass.mjs` and wired it into `build.sh`, `build.ps1` and CI. It cascades Stage 2→7.0 contracts and adds regression guards for this control pass.
- Removed ref-like `.Span` materialization from the `async` tile-streaming state-machine method; span access now lives in a synchronous helper, avoiding C# 12 async/ref-struct compiler hazards.
- Hardened demo `async void` initialization so initialization failures are caught, logged as critical diagnostics and surfaced in the UI instead of escaping the Avalonia event loop.
- Added deterministic Desktop demo teardown: the application lifetime disposes `MainView`, which stops simulation/flushes ownership, detaches the frame source, destroys showcase GPU systems before the shared RHI surface, and finally disposes the scene/surface. A timed-out simulation worker intentionally defers destructive teardown instead of racing live callbacks.
- Verified project/XML/XAML/workflow structure and all available source/WebGL2 validators. The packaging container still cannot execute a managed build because no .NET SDK is installed and executable SDK archives are blocked by the environment; Windows/Linux CI remains the authoritative Roslyn/MSBuild gate.

### Physics and simulation correctness

- Fixed raycasts that started at a circle center or inside an oriented box so they return finite unit normals instead of a zero/NaN normal.
- Fixed iterative position correction so one retained contact manifold does not re-apply the original penetration depth on every position iteration.
- Destroying one physics body now removes/ends only contact pairs containing that body; unrelated persistent-contact history is preserved.
- Physics awake statistics are sampled after sleep-state updates. Live `Gravity`, component/body lookup and bound-body counts now consistently enforce simulation-thread ownership.
- `SimulationHost2D` now raises one `ExecutionEnding` notification per execution, prevents a second dedicated worker while a timed-out worker is still alive, and supports safe ownership release/reclaim across detach/reattach/restart. Cooperative/browser faults now mark execution stopped and raise `ExecutionEnding` before rethrowing to the host.
- The demo no longer reads Avalonia `Bounds` from the simulation worker; `GpuSurfaceControl2D.LogicalViewportSize` provides an atomic thread-safe viewport snapshot.

### Assets, serialization, editor and diagnostics

- Fixed a shared-load race where an oversized asset could be budget-evicted between producer completion and the first caller acquiring its reference. Added explicit waiter/producer accounting so all-cancelled shared loads are trimmed after completion without poisoning other callers.
- Imported disposable assets are now released if manager lifetime ends before cache commit; synchronous and asynchronous disposal failures are isolated/logged so cache teardown, eviction and shared-load completion cannot be stranded by user cleanup code.
- Desktop file-provider root containment now uses Windows-insensitive vs Unix-sensitive path comparison instead of unconditional `OrdinalIgnoreCase`.
- Scene loading now preflights transforms, stable asset aliases and component payloads before destructive replacement; Append cannot overwrite an existing stable alias.
- Scene save and prefab capture publish current owner-thread mutations first and explicitly fail instead of silently serializing a stale immutable snapshot when all snapshot buffers are leased. Physics component codecs validate authoring values before writing JSON.
- Editor undo/redo and authoring changes publish retained world state immediately.
- Frame profiling now excludes the `-1` unavailable-GPU-timer sentinel from GPU percentiles, reports `GpuSampleCount`, and fails finite GPU budgets when no valid GPU measurement exists.

### Regression coverage

- Added source/xUnit regression coverage for inside-collider raycasts, contact-history preservation, malformed scene preflight, asset alias collisions, latest-state scene/prefab serialization, invalid physics serialization, shared asset cancellation/eviction/disposal (including throwing disposers), simulation restart/fault ownership and unavailable GPU timers.

## 0.1.0-alpha.7.0 — revised roadmap points 9+10: Physics2D, composition/serialization + production tooling

### Native Physics2D

- Replaced the Physics placeholder with a native data-oriented 2D rigid-body world; no constrained 3D/external solver is used.
- Added circles and oriented boxes, retained sweep-and-prune broad phase, circle/circle + OBB SAT + circle/OBB narrow phase, sequential normal/friction impulses, restitution, positional correction, triggers and sleep; descriptor/component factories cover dynamic/static/kinematic boxes and circles.
- Added AABB overlap and rotated-shape raycasts plus contact begin/persist/end events.
- Added explicit physics owner-thread release/claim and incremental physics→`World2D` publication: only actually changed dynamic/kinematic transforms are written. Broad-phase membership/order is retained across fixed steps, so normal sorting cost follows temporal inversions rather than rebuilding the active-body array every frame. Live body queries/descriptors/raycast/overlap/count are owner-thread APIs; only seqlock-published statistics are cross-thread observer state. Construction options are copied so external mutable option objects cannot bypass ownership.

### Components / composition

- Added explicit `ComponentWorld2D` owner-thread release/claim so typed stores obey the same single-writer simulation contract as World/Sprites/Physics.
- Added typed dense+sparse `ComponentWorld2D` stores over `NodeHandle2D` with generation-safe swap removal and optional versioned codecs.
- Removed public ref-return mutation from component APIs so all writes participate in tracked mutation versions.
- Added bounded per-type component mutation journals in addition to store versions. `PhysicsComponentSystem2D` consumes only changed physics nodes in the normal path, does no authoring scan on unchanged fixed steps, and reports an explicit full-scan/history-gap recovery when the bounded journal is overrun.
- Added `World2D.StructureVersion` and structure-gated component lifetime cleanup, avoiding per-frame dead-component scans while safely handling destroyed nodes.
- Added optional high-level `Avalonia2D.Engine.EngineWorld2D` facade for common scene/components/sprites/assets/physics/serialization workflows, simulation ownership transfer, physics-entity creation and synchronized scene reloads.

### Serialization / prefabs

- Added stable serializable asset references that never persist runtime RHI/atlas/asset-manager handles.
- Added versioned `Avalonia2D.Scene` JSON, stable node IDs, component payload versions, sequential migration registry and explicit `ReplaceChildren`/`Append` loading. Load now preflights hierarchy, transforms, asset references and component payload decoding before live-scene mutation; `Append` preserves existing stable aliases while `ReplaceChildren` resets them intentionally.
- Added subtree prefab capture plus versioned `Avalonia2D.Prefab` Save/Load/Instantiate.
- Added serializable `PhysicsBodyComponent2D`; runtime physics handles remain transient.

### Editor / production tooling

- Replaced the Editor placeholder with desktop-only editor services: hierarchy/selection, undo/redo transform/name/enabled/reparent commands, prefab capture, validation and save/load, plus a functional Avalonia authoring panel for entity creation, live property/transform/parent editing and stable asset aliases. Added `EditorAssetImportService2D` to asynchronously import through `AssetManager2D` and bind content-addressed stable aliases without serializing runtime handles.
- Added stable-alias `EditorAssetBrowser2D` and GPU-shape `EditorDebugDraw2D`; no CPU bitmap overlay renderer was introduced.
- Added bounded `FrameProfiler2D` p50/p95/p99 summaries and `PerformanceBudget2D` gates for CPU/GPU p50+p95+p99, allocation, draw-call and RHI-command budgets.
- Added allocation-free steady-state `RuntimeHealthMonitor2D` context-generation/resize/budget-failure counters.
- Added live RHI resource statistics and removed a temporary counter-array allocation from that inspection path.
- Added portable structured `EngineDiagnosticBundle2D` output with runtime identity, recent structured logs and an explicit crash-exception payload.

### Demo / hardening / validation

- Added Stage 7.0 Physics2D showcase with 96 dynamic bodies, typed physics components, incremental world patches and live versioned scene serialization; all earlier GPU regression scenes remain available.
- Added Stage 7.0 HUD counters for physics CPU, contacts, world patches, component delta/full/history-gap synchronization, p95 CPU/GPU, average record allocation, RHI resources, context resets and resizes. Cross-thread physics/component statistics use allocation-free seqlock publication, and demo reset is queued to the simulation owner instead of teleporting bodies from the UI thread.
- Added regression tests for component lifetime/versioning, physics collision/raycast/publication, scene migrations, scene/prefab round trips, high-level API, editor undo/redo, profiler budgets, runtime health, RHI inspection and diagnostic bundles; added a repeated-contact/sleep physics soak test that checks finite state after 1,800 fixed steps.
- Added `eng/validate-stage70.mjs` and upgraded aggregate scripts/CI to the Stage 2→7.0 contract cascade.
- CI now runs Stage 2→7.0 static contracts separately, xUnit + Desktop builds on both Ubuntu and Windows, and an independent Linux Browser/WebAssembly build with the `wasm-tools` workload.
- Desktop structured log path is `logs/avalonia2d-stage70.jsonl`.
- Avalonia remains exactly pinned to `11.2.5`; Avalonia 12 is rejected by the validator.
- The delivery environment still has no .NET SDK/GPU context, so managed compile/xUnit and physical Windows/WebGL2 execution remain external acceptance steps.

## 0.1.0-alpha.6.8 — revised roadmap points 7+8: GPU text/vector/clipping + animation/GPU particles/lighting/post-FX

### GPU text / font assets

- Added deterministic `A2DFONT1` font assets with per-glyph metrics/SDF payloads and kerning pairs. Runtime does not depend on Avalonia/Skia/system-font rasterization and does not introduce a CPU bitmap fallback.
- Added retained `TextScene2D` publications. Layout and glyph-atlas mutation run only when text changes; steady render frames reuse retained GPU instances.
- Added portable Unicode-scalar layout with NFC normalization, fallback fonts, pair kerning, combining-mark attachment, word/character wrapping, alignment and LTR/RTL direction selection. This built-in path is intentionally not advertised as a complete OpenType GSUB/GPOS/Bidi implementation.
- Added dynamic SDF `GlyphAtlas2D` on top of the existing texture-atlas subsystem and a GPU-instanced SDF `TextRenderer2D` using premultiplied-alpha output.
- Added text upload/atlas statistics so retained-vs-rebuilt behavior is visible in diagnostics.

### Vector shapes / clipping

- Added retained analytic rectangle, rounded-rectangle, ellipse and capsule rendering through one instanced GPU path with fill/stroke SDF evaluation.
- Added `VectorPath2D` CPU preprocessing for line/quadratic/cubic flattening, simple-polygon fill tessellation and stroke mesh generation; final rendering uses retained GPU triangle lists only. Invalid/self-intersecting fill input fails explicitly instead of falling back to CPU rasterization.
- Added nested `ClipStack2D` with hardware scissor and stencil depth semantics. Rounded/ellipse/capsule and arbitrary polygon masks use stencil increment/decrement with color writes disabled; there is no bitmap-mask fallback.

### Animation

- Added typed animation values/tracks, step/linear/smooth-step interpolation, clips, deterministic looping events, property binding and sprite-sheet UV clips.
- Added animation state machines with typed parameters and explicit transitions. Sprite targets cover position, size, rotation, opacity, tint, UV and pivot without creating heavyweight per-frame animation objects.

### GPU particles / RHI transform feedback

- Added portable RHI transform-feedback support: transform-feedback buffer usage/capability, point-list topology, pipeline varying declarations and recorder commands for binding/begin/end capture.
- Added strict recorder validation preventing transform-feedback destinations from overlapping bound vertex-source ranges and preventing indexed/unsupported topology capture.
- Upgraded the WebGL binary packet ABI to v3 and added WebGL2 `transformFeedbackVaryings`, `bindBufferRange`, rasterizer-discard and begin/end transform-feedback execution with exception cleanup.
- Added the equivalent Desktop OpenGL transform-feedback execution and cleanup path.
- Added `GpuParticleSystem2D` with two GPU particle-state buffers and ping-pong transform-feedback simulation. CPU submits emitter/time parameters only; there is deliberately no CPU particle-simulation fallback when transform feedback is unavailable.

### 2D lighting / post-processing

- Added atomically published point-light state with a fixed portable light budget, albedo + normal + occlusion inputs and world-position reconstruction from camera transforms.
- Added RenderGraph bloom extract, separable Gaussian blur, bloom combine and premultiplied-alpha-safe color grading.
- Added reusable `CustomPostProcessPass2D` with an explicit GLSL GPU-only processing contract and retained bind groups/pipelines.
- Added `RenderGraph2D.ResourcesReleasing` so retained compositor bindings can release graph-owned attachments before resize/disposal, preserving strict RHI lifetime validation.
- Portable Stage 6.8 lighting remains RGBA8/sRGB oriented; unsupported HDR floating-point targets are not emulated in software.

### Stage 6.8 hardening

- Hardened retained text/shape publication boundaries: glyph SDF payloads are copied on asset construction and published text/shape arrays are exposed only through read-only views/spans.
- Hardened animation input validation and bounded event delivery across very large time jumps so malformed values or pathological loop counts fail explicitly instead of causing unbounded work.
- Fixed transform-feedback fault handling so OpenGL/WebGL2 rasterizer-discard/capture state is restored even when capture startup or command execution fails.
- Fixed delayed/warm-start GPU particles so the first lifetime begins with a deterministic GPU respawn instead of inheriting zero/default state.
- Preserved the engine-wide premultiplied-alpha invariant through high-intensity lighting, bloom combine and color grading by processing straight RGB where needed and re-premultiplying/clamping before output.
- Hardened composite frame-source replacement and render-target format validation so invalid replacement inputs or unsupported formats fail atomically and explicitly.

### Demo / validation

- Added Stage 6.8 showcase modes for GPU text/vector/clipping, animation + 80,000 transform-feedback particles, and lighting + bloom/color-grade/custom post-FX. Earlier sprite/assets/tilemap scenes remain available as regression workloads.
- Added Stage 6.8 regression tests covering kerning/fallback/wrapping, vector tessellation/stencil contracts, deterministic animation events/sprite sheets, transform-feedback command overlap rejection and atomic light publication.
- Added `eng/validate-stage68.mjs`; the complete Stage 2→6.8 static/JavaScript validation cascade passes in the delivery environment.
- Desktop structured log path is now `logs/avalonia2d-stage68.jsonl`.
- Avalonia remains exactly pinned to `11.2.5`; no Avalonia 12 packages or APIs were introduced.
- The delivery environment still has no .NET SDK/GPU context, so managed compile/xUnit and physical Windows/WebGL2 execution remain external acceptance steps.

## 0.1.0-alpha.6.6 — revised roadmap points 5+6: production assets + massive worlds/input/picking

### Production assets / texture residency

- Added generic typed `AssetHandle2D<T>` generation handles, SHA-256-derived content identity, provider/importer registration and deterministic stale-handle validation.
- Added async memory, HTTP(S), embedded and desktop-only file providers. File provider is root-scoped and uses `FileSystemWatcher` source invalidation; browser filesystem construction fails explicitly.
- Added in-flight load coalescing, cross-key/type content deduplication, reference counts, pinning, validated CPU byte budget and zero-reference LRU eviction.
- Hardened coalesced loads so caller cancellation only cancels that caller's wait; shared provider/import work is owned by the asset-manager lifetime, and references are acquired only when a handle is actually returned.
- Added portable PNG/QOI/A2DRGBA8 texture importer with no Avalonia/Skia/platform bitmap fallback. PNG supports non-interlaced 8-bit grayscale/RGB/indexed/grayscale-alpha/RGBA, row filters, transparency and chunk CRC validation; QOI validates header/colorspace/end marker.
- Added `TextureAssetManager2D`: async decode is separated from GPU residency through a bounded pending-upload queue; only `ProcessGpuUploads` on the renderer/RHI-owner path mutates atlas/GPU resources.
- Added GPU content deduplication, policy-specific dynamic atlases (sRGB/sampling/mips), validated GPU byte budget, zero-reference LRU eviction, residency state/diagnostics and source hot reload.
- Hot reload keeps the previous GPU atlas region alive until replacement residency commits. No white-texture or CPU-render fallback is used.
- Removed dead-region zero-fill allocation/upload from dynamic atlas eviction; invalid regions are unreachable and later allocations overwrite the entire padded/extruded block.

### Massive tilemaps / streaming

- Added data-oriented `Tilemap2D` with signed Int64 tile/chunk coordinates, 16/32/64/128 chunk sizes, bulk tile writes and whole-chunk replacement/clear APIs. No `Sprite2D` or `Node2D` is created per tile.
- Added triple-buffered per-chunk publication. Renderer/query leases read immutable published cell arrays while simulation/import/streaming writes a separate working buffer; only dirty chunks publish.
- Added sorted sparse row/column chunk indices per layer. Visible camera capture performs lower-bound queries and visits only existing chunks in range instead of enumerating a dense coordinate rectangle or the full map.
- Added explicit Int64 render-origin rebasing so global identity remains stable while local/GPU positions stay float-sized.
- Added `TilemapRenderer2D` with one retained instanced GPU buffer per resident chunk, dirty/version-only rebuilds, texture/sampling batches and count/byte-bounded cold chunk eviction.
- Added sparse bounded `ITileChunkProvider2D`, `TilemapChunkStreamer2D` and `MemoryTileChunkProvider2D`. Provider range queries return only existing chunks plus a truncation flag; streamer applies versioned chunks under load/result/resident budgets and publishes once after a batch.
- Added orthogonal Tiled JSON finite/infinite tile-layer importer with group layers and H/V/diagonal GID transforms.
- Added published-state point/area/ray tile queries, collision metadata, explicit query visit budgets and optional bit-packed tile alpha masks.

### Input / picking / demo

- Extended input publication to a fixed-capacity eight-pointer value snapshot covering mouse, touch and pen without per-step pointer collections.
- Touch/pen releases are published once and the contact is then retired even when a platform does not emit a final exit event.
- Avalonia surface captures pointers on press and releases capture when buttons are up.
- Added retained sprite picking using the planner's actual post-order `OutputIndexBySlot`, optional bit-packed sprite alpha masks, and hover/press/release/drag pointer routing with capture.
- Added top-layer tile picking against the exact published state used for rendering.
- Added Stage 6.6 asset/hot-reload and massive-tilemap/picking showcase modes; the tile workload includes 65,536 populated ground tiles plus sparse detail and ±1,000,000,000 global tile coordinates.
- Desktop structured log path is now `logs/avalonia2d-stage66.jsonl`.

### Validation / compatibility

- Added `Stage66AssetsTilemapsInputTests`, including deterministic PNG CRC/RGBA decode coverage, `eng/validate-stage66.mjs`, Stage 6.6 CI/build entry points and `Docs/ASSETS_TILEMAP_INPUT_6_6.md`.
- Avalonia remains exactly `11.2.5`; Stage 6.6 validation rejects Avalonia 12.
- Delivery-environment static/JavaScript validation is required to pass before packaging. The container has no .NET SDK or physical GL/WebGL2 context, so managed compilation/xUnit and real GPU execution are not claimed locally.

## 0.1.0-alpha.6.4 — revised roadmap points 3+4: RHI/render-graph + Sprite Renderer 2.0

### RHI / render graph

- Added compiled `RenderGraph2D` with retained graph-owned color/depth textures, surface-relative sizing, explicit dependencies and automatic read/write hazard ordering.
- Added fail-fast transient-content validation: no read-before-write, load-before-defined, read/load-after-discard, same-pass sampled attachment, or portable depth sampling.
- Enforced no-depth pass semantics as `Discard/Discard`; no hidden depth attachment or software emulation is created.
- Implemented backend Load/Store/Discard execution. WebGL2 uses `invalidateFramebuffer`; OpenGL uses `glInvalidateFramebuffer` / `glDiscardFramebufferEXT` when available. FBO depth/stencil attachments are invalidated separately (`DEPTH_ATTACHMENT` + `STENCIL_ATTACHMENT`) for correct API semantics.
- `RhiViewport2D.MinimumDepth/MaximumDepth` now execute through GL/WebGL depth range.
- Added explicit linear/sRGB texture color-space contract and sRGB render-target handling.
- Kept the portable texture-backed target profile single-sample: unsupported `sampleCount != 1` fails explicitly; no CPU/software MSAA fallback exists.
- Added RHI command-recorder redundant-state suppression for pipeline, bind group, vertex/index slices, viewport, scissor, blend constant and stencil reference.
- Added an allocation-free stable resource-registry delta fast path; backend post-submit mutation guards now compare the monotonic registry serial instead of materializing another empty delta.
- Hardened OpenGL state caching and retained per-pipeline vertex-buffer attribute configuration, VAO element-buffer bindings and compatible bind-group state across pass boundaries to reduce driver-side state churn.

### Sprite Renderer 2.0

- Added retained `SpriteBlendMode2D`: premultiplied alpha, opaque, cutout, additive, multiply and screen.
- Added dense compact `SpriteShaderVariant2D` material key (`Textured`, `Grayscale`) and propagated it through snapshots, cache, batching, radix grouping and pipeline selection without per-sprite material allocations.
- Extended the GPU instance ABI from 48 to 52 bytes with per-instance alpha cutoff. Cutout reconstructs straight RGB from premultiplied atlas storage before opaque output to avoid dark fringes.
- Removed planner `Array.Sort` / comparer-based ordering. Strict composition now uses reusable stable LSD radix ordering over layer/order/stable sequence; explicit reorderable groups use a second stable radix material key.
- Replaced the old cell→`List<int>` spatial grid with fine/coarse intrusive grids plus a separate large-object tier. Removal walks only a sprite's memberships and no longer performs `List.IndexOf`; zoomed-out queries iterate occupied cells instead of dense `QueryAll`.
- Bounds-preserving color/material/UV mutations no longer churn spatial memberships.
- Retained `viewSlot × framesInFlight + frameSlot` instance segments remain the explicit GPU upload ring: warmed segments receive only merged dirty-range writes and preserve in-flight storage.
- Added spatial and pipeline/blend/shader transition telemetry to the showcase HUD.

### WebGL2 hot path

- Advanced binary packet ABI to v2 and removed the `_interop` destination array plus unconditional managed `Buffer.BlockCopy`.
- Packet writer now reuses one geometrically growing high-water buffer and passes `packetLength` separately, so normal packet-size fluctuations below capacity do not allocate or make a second managed full-packet copy.
- JavaScript retains one `PacketReader`, execution-state object and command-handle scratch records per host; resource-free steady packets can preserve the bound program/VAO across submissions, while compatible bind-group and VAO element-buffer bindings survive pass boundaries. Resource mutations explicitly invalidate cached bindings.
- Resource lookup uses numeric ids; uniform-buffer offset alignment is cached once per host; unused pass labels are omitted from packet v2.
- Added WebGL module coverage proving a second stable resource-free packet does not re-bind the program.

### Demo / validation / documentation

- Added `GPU blend modes + sRGB target` showcase mode covering all blend modes and the grayscale shader variant; it renders the same workload to a real sRGB offscreen target and to the presentation surface.
- Desktop structured log path is `logs/avalonia2d-stage64.jsonl`.
- Added `Stage64RenderGraphSprite2Tests`, `eng/validate-stage64.mjs`, and wired Stage 6.4 validation into shell/PowerShell/CI entry points.
- Avalonia remains exactly `11.2.5`; Stage 6.4 validation rejects Avalonia 12.
- Updated handoff/RHI/sprite/WebGL/retained-rendering documentation for the new contracts.

### Validation status

- Delivery-environment static/JavaScript validation is required to pass before packaging.
- The delivery container has no .NET SDK and no physical GL/WebGL2 context, so managed compilation, xUnit execution and real GPU runtime validation are not claimed here; `build.ps1` on Windows and Browser demo smoke testing remain mandatory.

## 0.1.0-alpha.6.2 — revised roadmap points 1+2: core/RHI + simulation hardening

- Product constraint: Avalonia remains pinned to `11.2.5`; no Avalonia 12 migration. Stage 6.2 validation enforces this.
- Replaced boxed `RhiCommand2D(object Payload)` recording with typed value commands backed by reusable geometrically-growing arrays.
- Replaced heap `RhiRenderPassEncoder2D` with a stack-only `ref struct`; `Finish()` now returns a non-owning synchronous view instead of copying commands/references to immutable arrays.
- `RenderSurface2D` now reuses one encoder across frames and records command count/capacity plus `GC.GetAllocatedBytesForCurrentThread` deltas.
- Updated OpenGL/WebGL2 command execution/serialization to consume the typed command representation.
- Deleted the production legacy dense sprite-planner path; planner tests now execute the retained publication path.
- Added `SimulationExecutionMode2D`: desktop Automatic uses a dedicated worker; browser Automatic remains cooperative and explicit browser worker mode fails fast.
- Added bounded 1000 ms desktop worker shutdown, structured fault state/event and UI fault surfacing; stop requests issued from inside the worker callback now terminate cleanly after the current fixed update instead of rearming the worker loop.
- Removed the 4 ms Avalonia UI simulation wake loop; the render timer follows target FPS and calls `Advance` only for cooperative simulation.
- Added `SpriteStore2D` cross-thread command queue, explicit owner metadata/transfer and bulk `SetTransforms` updates.
- `World2D` now tracks dirty transform roots, collapses nested dirty roots to the highest changed ancestor, recalculates only affected subtrees, and skips immutable world publication when no world change exists.
- Immutable `World2D` publication is patch-only after bootstrap; triple buffers use slot→compact maps and leased buffers catch up through deduplicated pending slot patches instead of full-world copies.
- Added a bounded publication-slot change journal so production `SpriteRenderPlanner2D` consumes only changed world slots across skipped simulation publications; `WorldLookupSlots` / `WorldLookupFullScan` expose lookup work.
- `SpriteRenderPlanner2D` now maintains node-slot → sprite-slot reverse dependencies; world changes refresh only attached sprite instances/spatial bounds and can patch retained views without global cache rebuild.
- Added the `NodeAttachedIncremental` demo workload: 100k sprites distributed over 1024 nodes with only a handful of nodes moving per fixed step.
- Expanded HUD/runtime diagnostics with simulation mode/thread and RHI recording allocation/high-water data.
- Desktop structured log path changed to `logs/avalonia2d-stage62.jsonl`.
- Added Stage 6.2 tests, `eng/validate-stage62.mjs`, and GitHub Actions validation/build/test workflow.

## 0.1.0-alpha.6.1.1 — Stage 6.1 compile fix

### Fixed

- Resolved `Avalonia2D.Scene.Math` namespace shadowing of `System.Math` by explicitly binding camera/world calls to `global::System.Math`.
- Parenthesized the HSV sector modulo expression in the Stage 5 atlas demo so the switch expression is applied to the integer sector instead of participating in `%` binding.
- Fixed definite assignment in `SpriteSnapshotBuffer2D.TryGet` when an invalid handle short-circuits before `TryGetSlot`.
- Confirmed the Stage 6.1 renderer telemetry members (`PatchedInstances`, `SpatialCandidates`, `SnapshotApplyMilliseconds`, `ViewPlanningMilliseconds`, `UploadPlanningMilliseconds`) are declared on `SpriteRendererStatistics2D`; the prior Demo `CS1061` diagnostics were a cascade from the failed `Avalonia2D.Render2D` build.

### Validation

- Stage 6.1 validator now rejects unqualified `Math.*` calls inside `Avalonia2D.Scene`, verifies the corrected atlas switch expression and definite-assignment guard, and requires all Stage 6.1 telemetry members directly on `SpriteRendererStatistics2D`.
- Aggregate static validation passes after the compile-fix. Managed compilation still cannot be executed in the delivery container because no .NET SDK is installed.

### Breaking Changes

- None. This release is source-compatible with `0.1.0-alpha.6.1`.

### Next-Stage Prerequisites

- On Windows, delete `bin`, `obj` and the solution `artifacts` directory (or run a clean/rebuild) before compiling, so Visual Studio does not retain stale `Avalonia2D.Render2D` metadata from the failed build.

## 0.1.0-alpha.6.1 — Stage 6.1 performance hardening

### Added

- Persistent `SpriteSpatialIndex2D` uniform-grid culling index.
- Incremental immutable sprite publication deltas and catch-up logic across triple buffers.
- Retained CPU sprite cache, retained authored order ranks and per-view plan versioning.
- Dirty visible-plan patch path plus per-instance 64-bit versions for GPU retention.
- Renderer phase telemetry: snapshot apply, view planning, upload planning, patched instances and spatial candidates.
- `Camera2D.Pan`, `ZoomBy`, cursor-anchored `ZoomAtLogicalPoint` and `ResetView`.
- Flexible demo workload/dirty controls and interactive keyboard/mouse camera.
- `Stage61PerformanceHardeningTests`, incremental publication benchmark and `Docs/PERFORMANCE_HARDENING_6_1.md`.

### Changed

- Version advanced to `0.1.0-alpha.6.1`.
- `SpriteStore2D.PublishSnapshot()` now patches dirty slots after warm-up instead of rebuilding all active sprites on every publication.
- `SpriteRenderPlanner2D` now performs full cache/order construction only when required; stable views reuse retained plans and camera rebuilds query spatial candidates.
- `RetainedSpriteInstanceBuffer2D` tracks compact instance versions instead of comparing complete 48-byte records.
- RHI buffer update journal entries reference registry-owned data ranges rather than cloning each patch payload.
- Demo is a test bench: 10k–100k active sprites, 0–10k dirty sprites, animation toggle and three render modes.
- Desktop log filename is `avalonia2d-stage61.jsonl`.

### Removed

- Normal-frame O(all sprites × cameras) culling/instance reconstruction for retained stable scenes.
- Normal-frame global ordering sort when authored sprite order is unchanged.
- Per-`WriteBuffer` `ToArray()` payload clone in the RHI mutation journal.

### Fixed

- CPU planning cost that matched the reported ~64 ms render CPU time in the 100k-sprite three-view workload.
- Snapshot publication no longer copies the complete active sprite set for ordinary dirty-only updates after warm-up.
- Camera interaction can now pan and cursor-anchored zoom the 2D scene while preserving screen/world conversion semantics.
- Stage 6 retained-buffer tests updated to the version-based Stage 6.1 API.

### Performance

- Stable camera + stable scene: retained view plan is returned without rescanning the store.
- Dirty-only sequential updates: planner work scales primarily with changed slots; visible instances are patched in place when membership/order is unchanged.
- Camera moves: spatial cell candidates are queried before exact AABB culling instead of scanning every sprite.
- GPU dirty detection reads one `long` version per compact visible instance instead of comparing each 48-byte instance.
- Buffer mutations avoid a redundant managed copy per partial upload.

### Validation

- Added `eng/validate-stage61.mjs`; aggregate build now requires it.
- All Stage 1–6 static/backend contracts remain part of Stage 6.1 validation.
- Managed build/xUnit/GPU execution remain target-machine requirements because the delivery environment has no .NET SDK or GPU context.

### Breaking Changes

- `SpriteRendererStatistics2D` now includes Stage 6.1 planner telemetry fields.
- Internal retained-buffer `Prepare` contract now requires instance versions, plan version and structure-change state.

### Next-Stage Prerequisites

- Re-run the supplied 100k workloads on Windows OpenGL and Browser WebGL2 and retain before/after logs.
- Only after the CPU regression is verified fixed should original Stage 7 functionality begin.

## 0.1.0-alpha.6 — Stage 6

### Added

- Bounded versioned `SpriteChangeJournal2D` with explicit create/destroy/transform/color/UV/visibility/order/texture/node change categories and gap detection.
- `SpriteBatchMode2D` plus explicit non-zero `BatchGroup` authorization for order-independent state reordering.
- Per-view conservative camera-content culling before instance encoding and GPU upload.
- `RetainedSpriteInstanceBuffer2D` with frame/view segments, CPU mirrors, merged dirty ranges and configurable fragmentation threshold.
- View-aware geometric retained-buffer capacity, high-water view allocation, explicit `TrimRetainedMemory()` compaction and deferred retirement for buffers replaced while one command encoder can still reference the old handle.
- `SpriteRenderView2D` API for multiple cameras, presentation/offscreen targets, per-view viewport/scissor and color load/store/clear policy.
- Independent frame-uniform resources for every view/frame slot.
- Stage 6 demo workloads for 100,000 sprites with 1,000 live dirty transforms, explicit reorderable state grouping and three-camera/offscreen/scissor rendering.
- Stage 6 xUnit contracts covering journal categories, strict/reorderable ordering, culling, retained dirty uploads, deferred buffer lifetime and multi-view scissor recording.
- `Docs/RETAINED_RENDERING_CONTRACT.md` and `eng/validate-stage6.mjs`.

### Changed

- Version advanced to `0.1.0-alpha.6`.
- `SpriteRenderer2D` now uses retained instance storage instead of the Stage 4 full-frame dynamic instance ring.
- `SpriteRenderPlanner2D` now builds a compact visible plan per camera while preserving strict authored layer/order/sequence semantics.
- Retained GPU allocation grows to the active-view high-water mark instead of reserving all `MaximumViews`; decreasing view count avoids allocation churn and explicit compaction can reclaim it.
- Sprite renderer statistics now include culled/reordered sprites, upload ranges/bytes, retained GPU bytes and render-view count.
- Active demo, UI diagnostics and structured desktop logging now target Stage 6 (`logs/avalonia2d-stage6.jsonl`).

### Removed

- Full visible-instance-buffer rewrite as the normal stable-frame sprite path.
- Any implicit optimization that would globally sort ordinary transparent sprites by texture.

### Fixed

- A retained buffer that grows while later camera views are being planned can no longer invalidate handles already recorded by earlier views in the same command encoder; replaced buffers retire at the next frame boundary.
- Camera uniforms are no longer shared across passes in a way that could make earlier passes observe the last view's resource contents.
- Stage 5 demo source no longer contains a duplicate `Pivot` initializer that could block managed compilation.
- Stable warmed retained segments correctly produce zero instance-buffer writes when their compact visible data is unchanged.
- Culling uses transformed quad bounds and never relies on object origin alone.

### Performance

- Hidden, zero-opacity, stale-node and off-camera sprites are rejected before GPU instance upload.
- One changed compact instance can update one 48-byte retained range after the relevant frame slot has warmed.
- Nearby dirty instances are coalesced to reduce RHI mutation records; excessive fragmentation collapses to one compact-segment upload rather than thousands of tiny writes.
- Already base-ordered snapshots skip the general sort; only explicitly reorderable contiguous runs receive state sorting.
- One managed WebGL RHI submit remains one binary JavaScript packet regardless of sprite count or dirty-range count.
- Geometric capacity growth and reusable planner/mirror arrays avoid per-frame managed object creation in the retained render path after warm-up.

### Validation

- Stage 2–6 validators and aggregate `build.sh` static path are required for this delivery.
- Stage 6 validation checks retained/dirty/culling/multi-view contracts, deferred GPU buffer retirement and the one-packet WebGL submit invariant.
- Added target-runtime acceptance requirements for zero-upload warmed frames, 1,000/100,000 dirty workloads, multi-camera uniform correctness, scissor, capacity growth and WebGL context restoration.
- Managed compilation/xUnit and physical GPU execution remain unavailable in the delivery environment; see `VALIDATION.md`.

### Breaking Changes

- `SpriteDescriptor2D`/`SpriteSnapshot2D` now include `BatchGroup` and `BatchMode`; positional construction from prior stages must be updated.
- `SpriteRendererStatistics2D` has a Stage 6 retained/culling-oriented shape.
- Demo API is now `Stage6DemoMode2D` / `Stage6RetainedDemo2D`.
- Runtime log output changed from `avalonia2d-stage5.jsonl` to `avalonia2d-stage6.jsonl`.

### Next-Stage Prerequisites

- Add chunked `Tilemap2D` without representing cells as sprite/node objects.
- Add dense/chunk spatial lookup, `UniformGrid2D`, point/area/ray queries and reverse-render-order picking.
- Preserve retained GPU placement, strict/reorderable semantics, multi-view rendering and context-safe RHI lifetime while adding Stage 7 input/spatial workloads.

## 0.1.0-alpha.5 — Stage 5

### Added

- `TextureAtlas2D` with generation-checked region handles, fixed page identities and fail-fast page-capacity limits.
- Deterministic best-area-fit page allocator with guillotine splitting, contained-rectangle pruning, adjacent free-rectangle merging and dynamic reuse.
- `TextureAtlasBuilder2D` for pre-publication static packing and sealing, plus `AtlasManager2D` for named atlas ownership and aggregate diagnostics.
- Static and dynamic atlas policies; live regions are never relocated and sealed static atlases reject all mutation.
- Transparent padding, copied edge/corner extrusion and configurable UV inset.
- Per-atlas sRGB/linear, nearest/linear and mip policies; unsafe mixed policies require separate atlases.
- Partial allocation-rectangle uploads for add, update and removal, with cumulative upload/page/fragmentation statistics.
- Mip-aware sprite textures, dirty mip tracking and context-generation-aware pre-pass GPU mip regeneration.
- Atlas-to-sprite descriptor/store binding helpers.
- Stage 5 demo modes for 20,000 sprites from 256 assets on one static page, live dynamic subregion updates and multi-page bleed validation.
- Atlas xUnit contracts, `Docs/TEXTURE_ATLAS_CONTRACT.md` and `eng/validate-stage5.mjs`.

### Changed

- Version advanced to `0.1.0-alpha.5`.
- `SpriteTextureRegistry2D` now supports empty page creation, multiple mip levels, auto-generation state and context-restoration regeneration.
- `SpriteRenderer2D` records pending mipmap work before the sprite render pass.
- Demo UI and runtime diagnostics now report atlas pages, regions and cumulative upload bytes/operations.
- Desktop structured logs now use `logs/avalonia2d-stage5.jsonl`.
- The active demo API now uses `Stage5DemoMode2D` and `Stage5TextureAtlasDemo2D`.

### Removed

- Stage 4 active demo scene classes.
- Any implicit standalone-texture fallback when atlas capacity is exhausted.
- Any possibility of silently relocating live atlas regions.

### Fixed

- Linear-filtered sprites receive transparent inter-allocation padding, edge/corner extrusion and inward UV coordinates to prevent neighboring-page color bleed.
- Straight sRGB content is premultiplied in linear light before page upload.
- Dynamic region removal clears the full allocation rectangle before returning it to the allocator.
- Freed atlas slots advance generation counters before reuse.
- Empty page textures are retired through the texture registry so dependent renderer bind groups are invalidated first.
- Context restoration regenerates mip chains even when base pixels have not changed since the previous context.
- Mip configurations with insufficient extrusion are rejected instead of producing cross-region downsample artifacts.
- Failed region creation rolls allocator/page state back transactionally.
- Failed manager registration disposes newly built/created atlases instead of leaking owned page textures.

### Performance

- Hundreds or thousands of source images can share one page texture and one adjacent sprite batch.
- Dynamic updates upload only affected allocation rectangles rather than complete atlas pages.
- The static builder sorts large assets before allocation to reduce page fragmentation deterministically.
- Page allocators and region slots reuse retained arrays/free lists; no per-sprite atlas object is introduced.
- GPU mip generation occurs only after base-level changes or graphics-context recreation.

### Validation

- Stage 2–5 Node validators and the aggregate `build.sh` static path pass.
- C# lexical/source validation covers the complete Stage 5 tree.
- Added tests for non-overlap, padding/extrusion pixels, static sealing, dynamic generation reuse and mip lifecycle.
- Managed compilation and physical GPU execution remain unavailable in the delivery environment; see `VALIDATION.md`.

### Breaking Changes

- Demo types changed from Stage 4 to Stage 5 names.
- `SpriteTextureInfo2D` now reports mip levels and automatic mip-generation policy.
- Atlas assets are resolved through page texture plus UV/sampling state; callers must not assume one texture per source image.
- Static atlas mutation after `Seal()` is an error rather than an implicit rebuild.
- Runtime log output changed from `avalonia2d-stage4.jsonl` to `avalonia2d-stage5.jsonl`.

### Next-Stage Prerequisites

- Add retained sprite GPU placement and dirty transform/color/UV/visibility journals.
- Merge partial instance ranges, add viewport culling and explicit strict/reorderable planner groups.
- Preserve atlas page/UV identity and context-safe mip lifecycle while minimizing WebAssembly interop.

## 0.1.0-alpha.4 — Stage 4

### Added

- New `Avalonia2D.Render2D` package targeting desktop and browser without backend or Avalonia-control dependencies.
- Data-oriented `SpriteStore2D` with SoA state, owner-thread mutation, O(1) amortized slot allocation, generation-checked handles and optional `Sprite2D` façade objects.
- Lease-protected triple-buffered immutable sprite publication and stable creation sequences.
- `SpriteTextureRegistry2D` with built-in white texture, retained RGBA8/sRGB textures, nearest/linear clamp samplers and partial region updates.
- Straight-to-premultiplied RGBA conversion at texture creation and update boundaries, including linear-light conversion for sRGB content through a retained lookup table.
- Deterministic `SpriteRenderPlanner2D` sorting by layer, order-in-layer and stable sequence, with adjacent-only texture/filter batching.
- Fixed 48-byte `SpriteGpuInstance2D` affine ABI and one immutable four-vertex unit quad.
- Dedicated GLSL ES 3.00 sprite shaders for desktop OpenGL and browser WebGL2 through the common RHI.
- Tint, opacity, pivot, rotation, optional scene-node composition, nearest/linear filtering, X/Y flip and shape-preserving physical-pixel translation snapping.
- Triple-buffered instance streaming, three offset-zero frame uniform buffers and bind-group caching by texture/sampler/frame slot.
- Stage 4 demo modes for 20,000 compatible sprites, deterministic translucent layer/order composition and nearest/linear transform/flag validation.
- Sprite store/renderer xUnit contracts, a 100,000-sprite planning benchmark, `Docs/SPRITE_RENDERER_CONTRACT.md` and `eng/validate-stage4.mjs`.

### Changed

- Version advanced to `0.1.0-alpha.4`.
- The active demo now renders production sprite snapshots instead of the temporary Stage 3 node-debug instance path.
- Demo projects, tests and benchmarks now reference `Avalonia2D.Render2D`.
- Runtime diagnostics report submitted sprites, batches/draws, texture/filter transitions, 48-byte instance stride and streamed instance bytes.
- Desktop structured log output is now `logs/avalonia2d-stage4.jsonl`.
- Architecture validation now permits `Avalonia2D.Render2D` to depend only on Core, Graphics and Scene.

### Removed

- Stage 3 active demo classes and their temporary scene-node debug renderer.
- Any requirement to represent a sprite as a `Node2D` or `Matrix4x4`-backed object.
- Uniform-buffer ring offsets from the sprite path; independent frame buffers avoid backend alignment assumptions.

### Fixed

- Destroyed sprite handles cannot alias reused slots because generations advance before reuse.
- Leased sprite publications cannot be overwritten by simulation.
- Equal layer/order values remain deterministic through stable creation sequence sorting.
- Transparent composition is not corrupted by global texture sorting; only adjacent compatible sprites batch.
- Straight-alpha source textures cannot enter the premultiplied blend pipeline unconverted; sRGB conversion is performed in linear light rather than multiplying encoded bytes.
- Texture destruction invalidates renderer bind groups before the underlying RHI texture is released.
- Optional node transforms are resolved against world id and generation, and disabled/stale node references are not rendered.
- Frame uniform resources no longer assume a fixed uniform-buffer offset alignment.
- Concurrent frame recording, renderer disposal and texture destruction cannot race the renderer resource cache.

### Performance

- One static quad replaces per-sprite geometry.
- Sprite instances use 48 bytes rather than a per-instance 4×4 matrix/material record.
- Sort, instance, batch and node-lookup arrays grow geometrically and are reused after warm-up; already ordered snapshot streams bypass `Array.Sort`.
- A compatible 20,000-sprite workload records one instanced draw and one render pass.
- Camera state is uploaded once per frame slot rather than duplicated per sprite.
- Texture/filter transitions are counted explicitly to expose strict-order batch fragmentation.
- Invalid/default and explicit built-in-white texture references normalize to the same batch key.
- Full instance streaming remains intentional in Stage 4; retained dirty uploads and culling are deferred to Stage 6.

### Validation

- `node eng/validate-stage2.mjs`, `node eng/validate-stage3.mjs` and `node eng/validate-stage4.mjs` pass.
- C# lexical/source policy validation covers 91 source files.
- Dependency architecture validation passes for 15 projects.
- Stage 2 WebGL2 packet/executor and Stage 3 scene/world contracts continue to pass.
- Managed compilation and physical GPU execution were unavailable in the delivery environment; see `VALIDATION.md`.

### Breaking Changes

- The active demo API now uses `Stage4DemoMode2D` and `Stage4SpriteDemo2D`; Stage 3 demo scene types were removed.
- Sprite texture content is defined as premultiplied internally. Callers must identify straight source pixels so the registry can convert them.
- Sprite order is an explicit `(Layer, OrderInLayer, StableSequence)` contract rather than hierarchy traversal order.
- Runtime log output changed from `avalonia2d-stage3.jsonl` to `avalonia2d-stage4.jsonl`.

### Next-Stage Prerequisites

- Build `TextureAtlas2D` and the asset pipeline over generation-safe atlas-region handles and partial RHI texture uploads.
- Add page packing, padding, edge extrusion, UV inset, immutable/dynamic page policies, premultiplied/sRGB validation and nearest/linear atlas separation.
- Preserve strict authored alpha order while reducing texture transitions through shared atlas pages.

## 0.1.0-alpha.3 — Stage 3

### Added

- New `Avalonia2D.Scene` package targeting desktop and browser.
- `World2D` dense slot storage with parent/child/sibling indices, reusable free slots and strict owner-thread mutation checks.
- Stable `NodeHandle2D` values containing world identity, slot index and generation counter.
- `Node2D` façade for ergonomic ordinary-scene authoring without making dense runtime state object-owned.
- Compact `Transform2D` using `Vector2`, scalar rotation, scale, pivot and `Matrix3x2` publication.
- Typed `WorldCommandQueue2D` commands for create, destroy, transform, parent, enabled and name changes.
- Reserved handles for cross-thread node creation, resolved deterministically at command-flush boundaries.
- Bounded versioned `WorldChangeJournal2D` with overflow-gap reporting.
- Lease-based three-buffer immutable world publication with explicit skipped-publication diagnostics when readers retain every buffer.
- `Scene2D` fixed-step boundary that flushes commands, invokes simulation, and atomically publishes world/camera/input state.
- `Camera2D`, immutable `CameraSnapshot2D` and `CameraView2D` with virtual resolution, rotation, zoom, origin policy, DPI-aware logical/pixel matrices and reversible coordinate conversion.
- Fit, Fill, Stretch and integer PixelPerfect camera scaling modes.
- Immutable pointer snapshots and 64-bit keyboard state/transition masks with no per-step key collection allocations.
- Value-type fixed-update payloads and a cached accumulator callback, removing per-step event/closure allocations from the cooperative simulation path.
- Avalonia pointer/keyboard capture integrated into `GpuSurfaceControl2D` and published before external fixed-update subscribers run.
- Stage 3 demo modes for hierarchy propagation, camera/input conversion and typed command-queue stress.
- One-pass, one-draw instanced GPU debug renderer over the published world snapshot.
- World, scene, camera, input and snapshot tests plus world publication/command benchmarks.
- `Docs/SCENE_WORLD_CONTRACT.md` and `eng/validate-stage3.mjs`.

### Changed

- Version advanced to `0.1.0-alpha.3`.
- `Avalonia2D.Avalonia`, demo, tests and benchmarks now reference `Avalonia2D.Scene`.
- Demo UI, title, diagnostics and JSONL filename now describe Stage 3.
- Scene-level publication now locks world snapshot, camera snapshot, input snapshot and step number as one coherent frame state.
- Snapshot leases are value types backed by pooled generation-checked tickets; keyboard snapshots use bitmasks to avoid stable-frame managed allocations.
- Architecture validation now enforces that `Avalonia2D.Scene` depends only on `Avalonia2D.Core`.

### Removed

- Stage 2-specific demo scene classes and the temporary texture-array showcase from the active demo.
- Per-fixed-step `ImmutableArray<InputKey2D>` construction.
- Heap-allocated snapshot lease objects.

### Fixed

- Stale handles cannot alias a reused slot because destruction advances the slot generation.
- Reparenting rejects self/descendant cycles before hierarchy links are changed.
- Parent transform and enabled-state versions propagate deterministically to descendants.
- Cross-thread command failure releases reserved creation slots and emits structured diagnostics.
- Render acquisition cannot observe a newly published world with an older camera/input publication.
- Camera pixel/world transforms are explicitly inverted and validated rather than approximated.
- Snapshot lease copies cannot double-decrement reader accounting or expose a recycled buffer after release.
- Failed world publication no longer advances the published camera, input or step independently.
- Pointer movement now accumulates across all events between fixed-step publications.
- Cross-thread enqueue/acquire/dispose checks no longer leave a race window around the world lifetime.
- Avalonia pointer identifiers use the native signed integer contract instead of an incompatible unsigned type.

### Performance

- World transform recomputation is version-driven and traverses reusable arrays rather than allocating recursion stacks.
- Initial node allocation uses a monotonic high-water index and released nodes use a free-list, avoiding quadratic scans during bulk scene construction.
- Snapshot acquisition reuses a preallocated lease-ticket pool and allocates only if concurrent readers exceed the warmed pool.
- Snapshot arrays, traversal stacks and demo instance arrays grow geometrically and are reused.
- Input publication is fixed-size and allocation-free.
- Simulation and scene fixed-update events pass readonly value payloads; the accumulator reuses one cached callback delegate.
- The Stage 3 debug scene submits all visible nodes in one instanced draw and one render pass.
- Mass entities are not introduced as `Node2D`; sprite/tile/glyph dense stores remain reserved for later specialized stages.

### Validation

- `node eng/validate-stage3.mjs` passes.
- C# lexical/source policy validation passes for 84 files.
- Dependency architecture validation passes for 14 projects.
- Stage 2 RHI and WebGL2 packet/executor conformance checks continue to pass.
- Managed compilation and physical GPU execution were unavailable in the delivery environment; see `VALIDATION.md`.

### Breaking Changes

- `FixedUpdateEventArgs2D` and `SceneFixedUpdateEventArgs2D` are now value types dispatched through dedicated delegates rather than `EventHandler<T>` classes.
- The active demo API now uses `Stage3DemoMode2D` and `Stage3WorldDemo2D`; Stage 2 demo mode types were removed.
- `GpuSurfaceControl2D` now references the scene package and exposes immutable input snapshots.
- Runtime log output changed from `avalonia2d-stage2.jsonl` to `avalonia2d-stage3.jsonl`.

### Next-Stage Prerequisites

- Implement the dedicated `SpriteStore2D` and `SpriteRenderer2D` over `World2D`/`CameraSnapshot2D` and the common RHI.
- Replace the temporary debug instance layout with the final compact sprite GPU layout, static unit quad, strict layer/order planning and premultiplied-alpha sprite shaders.

## 0.1.0-alpha.2 — Stage 2

### Added

- Executable backend-neutral raster-RHI and immutable command buffers.
- Retained GPU resource registry with change journal, deterministic full snapshots and stale-handle validation.
- Buffer, texture, `Texture2DArray`, sampler, shader, render-pipeline, bind-group and render-target descriptors.
- Blend, color-write, depth/stencil, cull, viewport, scissor, blend-constant and stencil-reference state.
- Vertex/index/instance binding, instanced draw, indexed draw, buffer copy and mip generation commands.
- Partial buffer updates and tightly packed texture-subregion uploads.
- Triple-buffered `RhiDynamicBuffer2D` with configurable frame alignment.
- Structural `RhiPipelineCache2D`.
- OpenGL 3.3/OpenGL ES 3 executor with shader-source normalization, VAOs, UBOs, texture arrays, FBOs, fences, deferred destruction and optional GPU timers.
- WebGL2 binary packet writer and JavaScript executor; one interop submission carries resource deltas and all frame commands.
- Full WebGL2 registry replay after context loss/restoration.
- Stage 2 demo: instanced texture-array quads → offscreen color/depth-stencil target → scissored composite pass.
- RHI descriptor, registry, command, dynamic-buffer and pipeline-cache tests.
- WebGL2 packet behavior test and Stage 2 source/architecture/backend contract validator.
- `Docs/RHI_CONTRACT.md` and `Docs/WEBGL_PACKET.md`.

### Changed

- `RenderSurface2D` now records an RHI command buffer through `IRhiFrameSource2D`.
- Desktop and browser presenters execute the same logical command stream.
- Frame diagnostics now report commands, passes, draws, resource changes, uploaded bytes, submitted/completed fences and GPU time when available.
- Demo names, UI and logs now describe Stage 2 workloads.
- Version advanced to `0.1.0-alpha.2`.

### Removed

- Direct backend clear-path interop.
- The Stage 1 validator from the delivery tree.
- Any backend-specific render-stage escape hatch.

### Fixed

- Premultiplied-alpha output now multiplies sampled RGB by sampled alpha and tint alpha.
- Indexed draws validate instance-buffer capacity.
- Bind groups reject textures without `Sampled` usage.
- Depth/stencil textures are constrained to the portable single-layer attachment contract.
- Render targets and depth attachments no longer retain unnecessary full CPU pixel mirrors.
- OpenGL and WebGL2 both fail fast when resources mutate concurrently with submission.

### Performance

- WebGL2 uses one binary interop packet per submitted frame rather than per-resource/per-draw calls.
- Resource journals transmit only changes after the last accepted registry serial.
- Mutable texture updates retain and upload only tight dirty regions.
- GPU objects survive across frames and are recreated only after context loss or explicit destruction.
- Destruction is fence-deferred on OpenGL; WebGL2 polls `WebGLSync` objects.

### Validation

- `node eng/validate-stage2.mjs` passes.
- C# source policy validation passes for 66 files.
- Dependency architecture validation passes for 13 projects.
- WebGL2 module syntax and packet execution tests pass under Node.js mocks.
- Managed compilation and physical GPU tests were not executable in the delivery environment; see `VALIDATION.md`.

### Breaking Changes

- Backend presenters no longer expose or use the Stage 1 direct-clear behavior.
- Frame sources implement `IRhiFrameSource2D` and record commands instead of publishing only clear state.
- Depth/stencil resources that violate the portable OpenGL/WebGL2 contract are rejected at descriptor construction.

### Next-Stage Prerequisites

- Build `World2D`, `Scene2D`, `Node2D`, compact transforms and `Camera2D` on top of the RHI.
- Add screen/world transforms, DPI/virtual-resolution policy and immutable world publication without introducing sprite rendering yet.
