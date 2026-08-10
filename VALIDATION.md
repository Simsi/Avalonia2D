# Validation report — Stage 11.1 through 11.8.1 control/debug

Current checkpoint: **0.1.0-alpha.11.8.1**. Previous validated source checkpoint: **0.1.0-alpha.11.8**. Platform baseline remains **.NET 8 / SDK 8.0.100 baseline / Avalonia 11.2.5**. `global.json` allows major-version SDK roll-forward for local developer machines; CI remains pinned to SDK 8.0.100. Historical Stage 10.9 and Stage 10.10 contracts remain in the successor cascade.
Historical Stage 11.5/11.6 checkpoint identity retained for successor validation: `0.1.0-alpha.11.6`.

## Highest source gate

```bash
node eng/validate-stage118-control.mjs
```

This executes `validate-stage117118.mjs` and therefore the complete historical Stage 2 → Stage 11.8 successor cascade, then validates the Stage 11.8.1 corrective contracts: exact near-capacity atlas admission, compact GPU-animation state lifecycle, multi-loop event delivery, material teardown safety, exclusive observatory attribution, and explicit Shape/Text/Tilemap/Particle convergence coverage.

Direct checks:

```bash
node eng/validate-source.mjs
node eng/validate-public-api-tier1.mjs
node eng/validate-public-api.mjs
node eng/test-webgl-module.mjs
node --check src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js
node --check eng/validate-stage118-control.mjs
node --check eng/validate-stage117118.mjs
node --check eng/validate-stage115116.mjs
node --check eng/evaluate-production-evidence.mjs
```

## Stage 11.1 acceptance

The implementation must expose and retain:

- `EngineStepPerformance2D` phase timings: command/lifetime, user update, visual-animation event service, physics, scene, publication and total;
- `PerformanceObservatory2D` joined frame samples containing RHI registry/prepare/execute, WebGL transport, GPU timing, sprite planning/culling/upload planning, uploads, draws/binds/batches and GPU-animation state uploads;
- explicit `AnimationOff` / `AnimationOn` scenarios and `CompareAnimation()` ratios;
- JSON diagnostic schema `Avalonia2D.PerformanceObservatory/2`, including safe serialization when GPU timestamps are unavailable;
- demo stress points 10k/100k/1M sprites and up to 100k GPU-animated sprites;
- `Performance.AnimationAblation` logs plus copied `stage11.*` diagnostic sections.

## Stage 11.2 acceptance

Source-level invariants:

- `Entity2D.AddAnimation` routes to `SpriteStore2D.VisualAnimations` / `VisualAnimationPlayer2D`, not `SpriteAnimationTarget2D`;
- `VisualAnimationPlayer2D` has no per-frame `Update(delta)` loop;
- elapsed playback time alone does not change `SpriteStore2D.ChangeVersion` or publication version;
- GPU state uploads occur only when compact playback/base-pose state changes or GPU reconstruction requires reseeding;
- clip data and state use sampled `Rgba32Float` textures on OpenGL/WebGL2;
- float render-target usage is rejected instead of relying on an optional capability/fallback;
- `SpriteGpuInstance2D` ABI is 60 bytes and carries the visual-animation state index;
- vertex shader samples primary/secondary clips, performs property-masked crossfade and preserves node/world transforms;
- retained conservative bounds cover GPU transform animation without per-frame CPU sampling;
- legacy CPU animation remains explicit simulation/custom-data functionality only.

Steady-state runtime signature after warm-up: `VisualAnimationStateUploadedBytes == 0`, `VisualAnimationStateUploadRanges == 0`, no animation-caused sprite publication churn, and unchanged draw/batch counts solely due to elapsed animation time. Remaining performance differences must be attributable through observatory CPU/GPU phases.


## Stage 11.3 acceptance

Source-level invariants:

- each prepared sprite view builds a compact contiguous `SpriteLayerBatchSpan2D` table once;
- `UnifiedRenderQueue2D` carries the prepared sprite-layer ordinal and `EngineRenderer2D` dispatches consecutive sprite-only ordinals through `RecordPreparedLayerRun` (`RecordPreparedLayerAt` for one layer) without a layer→batch linear scan;
- visible batch pipeline/bind/instance-slice signatures are resolved before shared-pass recording, and compatible contiguous slices inside a sprite-only run may collapse into one instanced draw;
- consecutive sprite packets may preserve sprite pass state only when no other render family packet occurred between them;
- diagnostics expose prepared layer spans, singleton batches, largest batch size, average sprites/batch and fragmentation ratio.

## Stage 11.4 acceptance

Source-level invariants:

- each render chunk owns an exact flat aggregate bounds tree; a sparse transform/node/visual-motion/visual-animation change refits one leaf plus O(log C) ancestors;
- chunk bounds can shrink after motion; the Stage 10.10 grow-only `Union(chunk.Bounds, cached.Bounds)` maintenance path is absent;
- the outer chunk hierarchy is refit once per dirty chunk, while camera traversal remains chunk-level and performs no per-sprite CPU visibility scan;
- `MasterOrderState.ViewVersion` changes only when visibility/batch topology changes, so color/UV and interior transform patches can reuse cached visibility while still delivering K-sized GPU instance patches;
- diagnostics expose chunk-bound refit leaf/node counts.


## Stage 11.5 acceptance

Source-level invariants:

- `RhiCommandEncoder2D` uses the registry recording view (`GetRecordingDescriptor` / `GetRecordingMetadata`) and does not call locked `GetDescriptor` / `IsAlive` on its draw-recording hot path;
- pipeline/bind signatures are compiled when resources are created; vertex/instance draw capacities are recomputed on binding changes and consumed in O(1) draw validation;
- referenced-resource deduplication uses an epoch/id mark table rather than a linear scan;
- `WriteBufferRanges` validates one destination buffer under one registry transaction while journaling sparse K-sized ranges;
- Sprite, Shape, Text and Vector retained multi-range uploads use the bulk path.

## Stage 11.6 acceptance

Source/runtime invariants:

- OpenGL/WebGL2 pipeline creation establishes invariant vertex attribute enable/divisor state once; changing an instance slice only changes pointer offsets;
- hot executor vertex/binding lookup is indexed rather than dictionary/Map based; OpenGL/JS vertex formats are precompiled per pipeline;
- WebGL packet ABI is v6 with command-cache slot + define/reuse flags;
- exact recurring command streams transmit no command body after definition; JavaScript replays captured decoded values through `CachedValueReader`;
- context loss/restore and unconfirmed zero submissions clear retained command-cache assumptions;
- `eng/test-webgl-module.mjs` exercises define→reuse and proves the cached draw executes.

## Stage 11.8.1 control/debug acceptance

The control checkpoint additionally requires:

- atlas budget admission must use the exact remaining physical array-layer allocation when `MaximumPages` truncates a new pool;
- runtime texture-budget reduction must evict zero-ref LRU residency first, reject a target below still-referenced physical residency rather than publishing a false hard budget, and resize the byte cap used by future asset-atlas pools to the new manager budget;
- visual-animation GPU state high-water must shrink after released tail slots, CPU backing arrays must shrink with hysteresis, and lowest free state ids must be reused first after population churn;
- context reconstruction must upload owned animation state only, never dead holes;
- subscribed visual-animation events must deliver every loop crossed between service calls in chronological order, must bound pathological catch-up at 4096 crossed loops, must preserve callback-triggered Stop/Seek/Play/Speed/Destroy rebases, must not replay unobserved history on first/re-subscription, and must not replay events before a non-zero incoming crossfade start phase;
- repeated visual-animation clip/state texture replacement before the renderer release point must not leak superseded RHI textures;
- visual-animation vertex shading must skip transform remapping for non-transform clips, reuse prepared trigonometry, and avoid transformed-origin work unless pixel snapping needs it;
- `Material2D` must be safe for late lease release and must linearize CreateBinding/Dispose on the binding lifetime lock through lease construction;
- `PerformanceObservatory2D` must keep simulation, visual-animation event service, and publication timing buckets exclusive, and JSONL logging must accept unavailable (`NaN`) GPU timestamps;
- Stage 11.8 source/tests must explicitly prove retained sparse Shape, retained Text rebuild, dirty Tilemap chunk rebuild, and transform-feedback GPU Particle paths in addition to Vector/Lighting/RenderGraph;
- no CPU/software raster, WebGL1, Canvas2D or CPU visual-animation fallback may appear.

The highest gate is `node eng/validate-stage118-control.mjs`.

## Stage 11.8.1 buildfix #2 compile-sanity guards

The highest source gate additionally rejects the two managed compile failures reported by Windows/Visual Studio: invalid `Vector4(Vector2, Vector2)` packing in `SpriteVisualMotion2D` and boxing/null-checking the `RhiRenderPassEncoder2D` ref struct in `MaterialBinding2D.Apply`. These source guards are not a substitute for Roslyn; the managed commands below remain mandatory.

## Managed compile/test gates

On a machine with SDK **8.0.100** or a compatible newer installed major SDK (`global.json` uses `rollForward: major`):

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

`build.sh`, `build.ps1`, production publish scripts and CI invoke `eng/validate-stage118-control.mjs` first; that gate invokes the full predecessor chain. The packaging container does not have `dotnet`, Roslyn, `glslangValidator`, or a physical GPU, so source/static success here does **not** prove C# compilation, xUnit, driver shader compilation, context restore, GPU timestamps or performance.

## Windows/OpenGL + Browser/WebGL2 regression workflow

1. Retained sprite scene: 100,000 sprites / 1,000 animated; warm up OFF, then ON without changing camera.
2. Repeat 10k / 50k / 100k animated counts.
3. Repeat at 60/120/144/165/240 render rates and 60/120/240 simulation rates where hardware/compositor permits.
4. Inspect `Performance.AnimationAblation`, `Performance.Frame`, `VisualAnimationState*`, RHI backend phases and GPU time.
5. Exercise node hierarchy, multiple cameras/targets, blend+sRGB, context loss/restore and the unified Engine scene.
6. On failure, provide `logs/avalonia2d-stage11.jsonl` plus the copied diagnostic bundle.

## Historical production evidence

Stage 10.10 production evidence remains a release gate. Real evidence is not fabricated in the source archive. Capture supported hardware runs and evaluate them with:

```bash
node eng/evaluate-production-evidence.mjs evidence
```

The existing Stage 10.9 public API/extensibility and Stage 10.10 production-hardening matrix remain regression requirements while Stage 11 development continues.


## Stage 11.7 acceptance — GPU resources/material/texture architecture

Static/source acceptance requires all of the following:

- texture-array pool capacity is bounded by physical bytes (`MaximumArrayPoolBytes`) and active hardware array layers, not by logical pages alone;
- `TextureAtlasStatistics2D.ResidentGpuBytes` reflects allocated layers and empty array pools are destroyed;
- asset-owned page arrays use `GpuMutable`, hard budget admission occurs before allocating a new physical pool, and inability to evict fails with `TextureResidencyBudgetException2D` rather than CPU/software fallback;
- GPU context invalidation restores atlas content from authoritative assets and increments restore telemetry;
- structurally identical material blocks share one bind group/parameter table; packed uniform offsets obey `UniformBufferOffsetAlignment`;
- packed material buffers and compiled GPU-animation textures avoid redundant RHI retained mirrors and restore from their authoritative CPU objects;
- `GpuAnimationPrecision2D.Auto` uses float data for transform/general animation and permits compact RGBA8 for bounded color/opacity data.

Managed/runtime acceptance additionally requires xUnit plus Windows/OpenGL and Browser/WebGL2 context-loss tests. Physical GPU memory should be checked with platform tools; registry estimates are contractual accounting, not a driver memory profiler.

## Stage 11.8 acceptance — subsystem convergence

Static/source acceptance requires:

- unchanged `VectorPath2D` + same tolerance produces flatten-cache hits; mutation invalidates the cache; subpath bookkeeping is O(1);
- lighting draw submission uses dense retained GPU slots rather than `SlotHighWater`, while stable public light handles remain unchanged;
- light removal/disable may patch at most the moved dense replacement slot and `CompactedSlots` exposes removed high-water waste;
- RenderGraph pool budget reduction trims only enough free resources to satisfy the new ceiling and reuse hit/miss/eviction counters are observable;
- Text/Shape/Tilemap/Particles retain their GPU-only raster/simulation contracts, with no CPU raster fallback added.

### Highest source gate

```bash
node eng/validate-stage117118.mjs
```

This gate also runs the full successor chain, WebGL module/syntax checks, and the all-public/Tier-1 API inventories.

### Mandatory external managed/runtime gate

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

Then run the demo on Windows/OpenGL and Browser/WebGL2. Exercise atlas allocation/eviction, context recovery, repeated material bindings, animation OFF/ON, vector reuse, light hole churn and RenderGraph resize/pool churn. The packaging environment cannot execute this gate because `dotnet` and a physical GPU are unavailable.
