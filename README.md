# Avalonia2D / 2DEngine

Cross-platform GPU-first 2D engine for C#/.NET 8 + Avalonia 11.2.5. Production raster targets are Desktop OpenGL and Browser WebGL2 through the same RHI contracts; visual GPU features do not fall back to CPU/Canvas/WebGL1 rendering.

## Current milestone: Stage 11.1–11.8 control-debug checkpoint

Package identity: **`0.1.0-alpha.11.8.1`**. Stages **11.1–11.8** are implemented in source: the previous **`0.1.0-alpha.11.6` Stage 11.5 / 11.6** RHI/executor checkpoint is retained in the successor chain, and this checkpoint adds physically budgeted texture-array residency, cached material parameter tables, precision-aware GPU animation data, retained vector flattening, dense light submission, and budget-aware RenderGraph pooling. Stage **11.9 Public API 2.0 + Assets/Serialization/Editor redesign** is next. The historical Stage 10.9 / Stage 10.10 API + production-hardening contracts remain regression gates.

The canonical high-level API remains `Engine2D` + lightweight `Entity2D` handles. `Entity2D.AddAnimation(...)` is now GPU-first for sprite visual properties: playback time is evaluated by the sprite vertex shader, while CPU state changes only on attach/detach/play/stop/seek/speed/crossfade and subscribed animation events. Explicit `AnimationPlayer2D` / `AnimationMixer2D` remain available for CPU-authoritative simulation/custom data and are never selected as a fallback.

```csharp
using var engine = Engine2D.CreateBuilder()
    .WithInitialCapacity(16_384)
    .Build();

var player = engine.Scene.CreateEntity("Player");
player.AddSprite(SpriteDescriptor2D.Default with { Size = new Vector2(64) });
var animation = player.AddAnimation(walkClip, play: true);
animation.CrossFade(runClip, 0.15f);
```

## Stage 11.1: causal performance observability

`PerformanceObservatory2D` correlates Engine step phases, sprite snapshot/planning/culling/upload planning, RHI registry/prepare/execute, WebGL transport, draw/bind/batch counts, uploads and GPU timestamps. The demo labels Animation OFF/ON samples and reports causal ratios instead of inferring bottlenecks from FPS alone.

Canonical stress controls now include 10k / 100k / 1M retained sprites, 0 / 100 / 1k / 10k / 50k / 100k GPU-animated sprites, simulation 60 / 120 / 240 Hz, and rendering 30 / 60 / 120 / 144 / 165 / 240 FPS. Diagnostic bundles include `stage11.animationComparison` and `stage11.performanceObservatory`.

Desktop structured log:

```text
logs/avalonia2d-stage11.jsonl
```

## Stage 11.2: GPU-first Animation 4.0

Visual Position/Size/Rotation/Pivot/UV/Tint/Opacity clips are compiled into retained `Rgba32Float Texture2DArray` data. A separate GPU-mutable state texture stores compact playback records. Steady elapsed time does not mutate `SpriteStore2D`, republish sprites, or upload animation state. Primary/secondary clip sampling and property-masked crossfade execute in the vertex shader.

`SpriteGpuInstance2D` is intentionally **60 bytes** at this checkpoint; the appended state index is a pre-1.0 ABI breaking change. Conservative animation envelopes keep CPU culling correct without per-frame CPU sampling. Parent/node transforms are preserved by mapping animated local geometry through the retained world transform.

`Rgba32Float` is a sampled/data-texture RHI format on OpenGL and WebGL2. Float render-target usage is rejected because optional float render-target extensions are not part of the portable contract. There is no CPU visual-animation fallback.

See `Docs/PERFORMANCE_OBSERVATORY_GPU_ANIMATION_11_1_11_2.md` and `HANDOFF.md` for the implementation contract and next-stage context.

## Demo / showcase

The canonical showcase remains the existing three-project host:

- `Demo/Avalonia2D.Demo` — shared scenes/UI;
- `Demo/Avalonia2D.Demo.Desktop` — Windows/Desktop OpenGL host;
- `Demo/Avalonia2D.Demo.Browser` — Browser/WebGL2 host.

The retained-sprite scene now tests the actual GPU keyframe animation path rather than a CPU mutation surrogate. Use identical workload/camera settings with animation OFF then ON, warm both states, and inspect the observatory/log bundle. The Stage 10.9 / Stage 10.10 showcase and hardware-evidence scenes remain available as regression coverage.

## Validation

Highest static/source gate:

```bash
node eng/validate-stage118-control.mjs
```

Historical predecessor gates: `node eng/validate-stage117118.mjs` → `node eng/validate-stage115116.mjs`. The control gate invokes the complete predecessor chain automatically.

Useful direct checks:

```bash
node eng/validate-public-api-tier1.mjs
node eng/validate-public-api.mjs
node eng/test-webgl-module.mjs
node --check src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js
```

With the pinned .NET 8 SDK installed:

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

`build.sh`, `build.ps1` and CI run the Stage 11.8.1 control-debug successor gate before managed work. The archive-generation environment for this checkpoint has no executable .NET SDK/Roslyn or physical GPU, so managed compilation/xUnit, GLSL driver compilation and real Windows/OpenGL + Browser/WebGL2 performance remain mandatory external gates.

## Stage 11.8.1: control/debug pass

A full source-level control pass was performed across Stages 11.1–11.8. It corrected physical atlas admission near `MaximumPages` and hard runtime budget changes, compacted canonical GPU-animation state after population churn, changed animation state-slot reuse to lowest-hole-first, stopped context recovery from uploading dead state holes, fixed chronological multi-loop/late-subscription visual-animation events, closed repeated animation-texture replacement leaks, reduced unnecessary transform/trigonometry work in the animation vertex shader, linearized material binding lifetime/disposal, and made Performance Observatory timing buckets mutually exclusive and JSONL-safe when GPU timestamps are unavailable. Stage 11.8 convergence coverage now explicitly gates Text, Shape, Tilemap and GPU Particles in addition to Vector/Lighting/RenderGraph.

See `Docs/CONTROL_DEBUG_PASS_11_8_1.md`. This checkpoint does not claim managed/runtime or hardware validation in the packaging environment; Windows/OpenGL and Browser/WebGL2 execution remain mandatory external gates before Stage 11.9 API freeze.

## Hard constraints

.NET target remains **net8.0** with SDK **8.0.100** as the reproducible baseline and Avalonia **11.2.5**. `global.json` permits major-version roll-forward when 8.0.100 is not installed, so machines with a newer SDK such as 9.0.306 do not fail with `NETSDK1141`. CI still installs 8.0.100 exactly. Desktop/OpenGL and Browser/WebGL2 are mandatory production targets. No Canvas2D, WebGL1, Skia/software rasterization, or implicit CPU animation fallback is acceptable for GPU visual features.

Current developer context: `HANDOFF.md`. Validation: `VALIDATION.md`. Known limitations: `KNOWN_ISSUES.md`. Active 10-step roadmap: `Docs/TECHNICAL_AUDIT_AND_PLAN.md`.


## Stage 11.3 / 11.4: Sprite/Unified Renderer 4.0 + Visibility/Culling 4.0

Prepared sprite layers now carry direct contiguous batch spans into the unified render queue; canonical recording is O(1) by prepared-layer ordinal, groups consecutive sprite-only layers, and compiles pipeline/bind/instance-slice draw signatures before pass recording. Compatible contiguous cross-layer slices collapse into one instanced draw when no other producer must be interleaved. Batch fragmentation and chunk-bounds refit counters are exposed through `SpriteRendererStatistics2D` and the performance observatory. Moving sprites update exact per-chunk aggregate bounds through a flat retained tree in O(log C), allowing bounds to shrink without full chunk scans; instance-only patches whose chunk root is unchanged reuse cached camera visibility. See `Docs/SPRITE_UNIFIED_VISIBILITY_11_3_11_4.md`.


## Stage 11.5 / 11.6: RHI 4.0 + Executor 4.0

Command recording now reads immutable RHI descriptors and compiled pipeline/bind metadata from a lock-free publication table; the global resource-registry monitor is no longer entered for ordinary `Set*`/`Draw` validation. Resource-reference deduplication is O(1), and sparse Sprite/Shape/Text/Vector instance uploads use `WriteBufferRanges(...)` to retain K-sized transfers under one registry transaction.

OpenGL/WebGL2 pipeline VAOs configure invariant attribute enable/divisor state once. OpenGL compiles vertex-format plans, and both executors use indexed slot/binding tables. WebGL packet ABI v6 adds an exact eight-slot retained command-stream cache: after a recurring command topology is defined, a reuse packet carries only the header/resource delta and JavaScript executes a predecoded cached stream instead of reparsing command bytes. Context recovery resets both sides of the cache. See `Docs/RHI_EXECUTOR_11_5_11_6.md`.


## Stage 11.7 / 11.8: GPU Resource Architecture 6.0 + subsystem convergence

Texture-atlas array pools are now bounded by actual bytes and hardware layers; asset atlases use `GpuMutable` residency and hard physical-budget admission, with context restoration from authoritative assets instead of duplicate RHI CPU mirrors. `Material2D` deduplicates structurally equal parameter blocks, shares bind groups, packs aligned uniform ranges into one recoverable GPU table, and exposes cache statistics. General compiled visual animation selects RGBA32F for transform/general tracks while keeping compact RGBA8 for color/opacity-only clips.

Vector paths cache flattened contours by revision/tolerance and no longer rescan the command stream while authoring. Lighting keeps dense GPU slots so churn holes do not inflate instanced draws. RenderGraph free-resource budget reductions preserve as much compatible cache as possible and expose reuse/miss/eviction telemetry. Existing Text/Shape/Tilemap/Particles GPU paths remain GPU-only and retain their resident/dirty-cache strategies. See `Docs/GPU_RESOURCES_SUBSYSTEM_CONVERGENCE_11_7_11_8.md`.
