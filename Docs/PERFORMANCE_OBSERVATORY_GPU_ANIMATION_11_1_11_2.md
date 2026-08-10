# Stage 11.1 / 11.2 — Performance Observatory and GPU-first Animation 4.0

Checkpoint: **0.1.0-alpha.11.2**

This document is the implementation contract for the first two post-audit stages. The mandatory targets remain Windows/Desktop OpenGL and Browser/WebGL2. A GPU-defined visual feature must fail explicitly when its portable GPU contract cannot be satisfied; there is **no CPU fallback** for visual animation or rasterization.

## Stage 11.1 — Performance Observatory

`PerformanceObservatory2D` joins simulation, renderer, RHI, transport and GPU counters into one bounded causal timeline. It is deliberately separate from the renderer hot path: the engine exposes fixed-size timing/counter records and the demo chooses whether to retain them.

Each `Engine2D.Step` now produces `EngineStepPerformance2D` with total, command/lifetime, user-update, visual-animation-event, physics, scene and publication times. Render samples add frame record/submit/backend time, RHI registry delta, backend prepare/execute, WebGL transport build/execute/bytes, GPU time, draw/pipeline/bind counts, sprite visibility/submission/batches, retained sprite planning phases, ordinary instance uploads, GPU visual-animation state uploads and unified renderer counts.

`PerformanceScenario2D.AnimationOff` and `AnimationOn` are first-class labels. `CompareAnimation()` calculates OFF/ON CPU, GPU, simulation, publication, planning, upload, draw and batch ratios from the bounded sample window. This is intended to diagnose the original “animations halve FPS” report without guessing which phase regressed.

`ExportDiagnosticJson()` emits schema `Avalonia2D.PerformanceObservatory/2`; named floating-point values are enabled because GPU timestamp availability is a capability/runtime fact and may legitimately be unavailable before valid queries are returned. `ExportJsonLines()` is suitable for long captures. Desktop continues to write structured logs, now under `logs/avalonia2d-stage11.jsonl`.

The canonical Desktop + Browser showcase keeps the existing scene catalog and now exposes the stress matrix directly:

- retained sprites: 10,000 / 100,000 / 1,000,000;
- GPU-animated sprites: 0 / 100 / 1,000 / 10,000 / 50,000 / 100,000;
- simulation: 60 / 120 / 240 Hz;
- rendering: 30 / 60 / 120 / 144 / 165 / 240 FPS.

The sprite publication journal grows on demand from 65,536 to 262,144 entries, while publication/catch-up scratch arrays remain 65,536 initially and grow only when a larger incremental burst is actually observed. This keeps the 100k animation attach/detach stress case incremental without permanently paying the larger scratch allocation.

The diagnostic bundle contains `stage11.animationComparison` and `stage11.performanceObservatory`. Periodic `Performance.AnimationAblation` log records expose the ratio plus GPU-animation state upload counters. After a visual-animation attachment has reached the renderer, steady-state playback should report zero visual-animation state upload bytes/ranges until Play/Stop/Seek/Speed/CrossFade/attach/detach changes the retained playback state. Cold state-upload, snapshot-rebuild and publication-history-gap frames are retained as `Baseline` samples but excluded from OFF/ON ratios.

## Stage 11.2 — Animation 4.0

### Canonical API

`Entity2D.AddAnimation(AnimationClip2D)` is now GPU-first for sprite visual properties and returns `AnimationComponent2D` backed by `VisualAnimationPlayer2D`. The default high-level path no longer constructs `AnimationPlayer2D(new SpriteAnimationTarget2D(...))` and therefore does not sample every track on every simulation tick.

`VisualAnimationPlayer2D` intentionally has no `Update(delta)` method. `Play`, `Stop`, `Seek`, `Speed` and `CrossFade` mutate one compact retained playback record. Event processing is CPU-side only for players that actually have event subscribers. The general animated population is not traversed by `Engine2D.Step`.

`AttachBatch`/`DetachBatch` provide a player-free path for very large homogeneous populations: the clip is registered once and the monotonic clock is sampled once for the whole span. The original `AnimationPlayer2D`, `AnimationMixer2D` and `IAnimationTarget2D` remain public because CPU-authoritative simulation/custom-property animation is a valid separate use case. They are not a fallback path and the engine never silently selects them when GPU visual animation fails.

### GPU representation

Visual clips support Position, Size, Rotation, Pivot, UV rect, Tint and Opacity. The clip bank is compiled on registration revision into a `Rgba32Float Texture2DArray`; each clip is a layer and each property occupies a row. Each clip independently targets 120 samples/s up to a maximum portable width of 2048 samples, so one long clip cannot reduce the temporal precision of unrelated short clips. The GPU texture uses recoverable `GpuMutable` residency: immutable `AnimationClip2D` objects remain authoritative and the texture is rebuilt after context loss instead of retaining a duplicate large CPU pixel mirror. Sampling uses `texelFetch` plus manual interpolation, so float filtering capability is not required.

Playback state lives in a separate GPU-mutable `Rgba32Float Texture2DArray`, five packed texels per animated sprite. State records contain retained base pose, primary clip clock/local time/speed, optional secondary clip, transition clock/duration and property mask; playback flags and transition metadata are bit/float packed so the shader needs fewer state fetches. Dirty state slots are sorted and coalesced into row-local `WriteTextureRegion` uploads. State-texture capacity grows in powers of two rather than recreating the texture at every new row, and the shader decodes one packed state address per animated vertex before fetching the five contiguous texels. There is no per-frame state rewrite simply because time advanced.

`Rgba32Float` is now a portable sampled/data texture format in the RHI. OpenGL maps it to `GL_RGBA32F/GL_RGBA/GL_FLOAT`; WebGL2 maps it to `RGBA32F/RGBA/FLOAT` and converts packet byte views to `Float32Array` without introducing a second rendering path. The portable contract explicitly rejects using this new format as a render target instead of assuming optional float render-target extensions.

The visual-animation state texture uses the WebGL2-guaranteed array-texture path and is capped at 32 layers per renderer so the current Int32-addressed RHI texture byte contract remains valid. Exceeding that one-renderer capacity throws with an instruction to partition content across renderers/stores. It does not switch to CPU animation.

### Shader evaluation and parent transforms

`SpriteGpuInstance2D` grows from 56 to 60 bytes by adding a compact one-based visual-animation state index. The vertex shader fetches retained base pose/state, samples primary and optional secondary clips, applies property-masked crossfade, reconstructs the animated local sprite point and maps it through the already retained combined world transform. This preserves node/parent transforms rather than approximating animation in world space.

Procedural `SpriteVisualMotionRegistry2D` remains available and composes after keyframe animation. It is now an optional procedural effect, not the canonical animation implementation.

### Retained culling

GPU movement cannot rely on the old static CPU AABB. Attach/crossfade publications therefore compute a conservative local envelope from position/size/pivot keyframe extrema. Rotation uses a radius envelope that covers interpolated angles without CPU sampling. Node-attached sprites transform that retained envelope by the published node world matrix. No animation-frame culling refit is required.

### Crossfade

`VisualAnimationPlayer2D.CrossFade` keeps a primary and secondary clip in the compact state record and blends only properties selected by `AnimationPropertyMask2D`. Completion is evaluated from the shared monotonic render clock. A subsequent explicit playback mutation normalizes the state; steady-state completion itself requires no CPU publication.

## Acceptance expectations

On Windows/OpenGL and Browser/WebGL2, compare the same scene and camera with Animation OFF and ON after warm-up. A healthy Stage 11.2 steady state has:

- no SpriteStore transform/tint/opacity mutations caused by visual playback;
- no sprite publication growth caused only by elapsed animation time;
- zero `VisualAnimationStateUploadedBytes` after playback state has settled;
- unchanged draw/batch count unless content/material state itself changes;
- animation cost attributed primarily to vertex GPU time rather than simulation/publication CPU time;
- no Canvas2D, WebGL1, Skia/software raster or CPU animation fallback.

The exact FPS/GPU ratio is hardware-dependent. The Stage 11.1 observatory exists so any remaining regression can be attributed to simulation, publication, planning, RHI/backend, WebGL transport or GPU rather than inferred from FPS alone.

## Validation in the packaging environment

The source package provides `eng/validate-stage111112.mjs`, and `build.sh` / `build.ps1` / CI now use that successor gate. The gate verifies the historical chain plus the new performance/animation contracts and WebGL JavaScript syntax is checked separately.

The archive-generation container does not contain a .NET SDK/Roslyn or a physical OpenGL/WebGL GPU. Therefore `dotnet build`, xUnit execution, GLSL driver compilation and real hardware performance evidence remain mandatory external gates on Windows and in the browser. This is a verification limitation, not a runtime fallback.

## Next stage

**Stage 11.3 — Sprite/Unified Renderer 4.0:** remove repeated layer→batch searches, compile batch/pipeline/bind signatures, reduce state transitions and use the Stage 11.1 counters to attack batch fragmentation and animation/static shader cost with measured evidence.
