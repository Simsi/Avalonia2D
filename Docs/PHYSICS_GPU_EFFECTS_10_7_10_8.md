# Stage 10.7 + 10.8 — Physics 3.0 and GPU Effects 3.0

Package identity remains `0.1.0-alpha.9.10`. The functional architecture checkpoint is Stage 10.8. The platform baseline remains .NET 8 / SDK 8.0.100 / Avalonia 11.2.5, with Desktop OpenGL and Browser WebGL2 as mandatory rendering targets.

## Stage 10.7 — Physics 3.0

### Persistent two-point manifolds

Polygon/box narrow phase now clips the incident edge against the reference face and can publish two contact points. Each point carries a stable `FeatureId`; the manifold cache restores normal/tangent impulses by feature identity instead of assuming one representative point for the whole fixture pair.

The solver keeps separate impulses per point. One-point contacts use the scalar normal constraint. Two-point non-sensor contacts use a 2x2 block normal solver and point-wise friction. Public `PhysicsContact2D` exposes both points and their feature IDs, so diagnostics and gameplay contact listeners see the same manifold topology the solver uses.

### Retained broad-phase pair topology

`PhysicsPairManager2D` retains potential fixture pairs across steps. Pair discovery runs only around fixtures whose tight AABB or rotation changed, using the existing dynamic AABB tree. The deterministic sorted key view is rebuilt only when pair topology changes; there is no mandatory candidate `HashSet` construction/sort every step.

Touching state uses a step epoch, so `BeginStep()` is O(1) rather than clearing every retained pair. During the single deterministic narrow-phase traversal, separated retained pairs are collected and removed only after `Ended` events have been published; there is no second full prune traversal.

The current narrow phase intentionally still evaluates all retained potential pairs each simulation step. That is the correct next optimization boundary for a future contact-persistence/SAP experiment; Stage 10.7 removes topology reconstruction cost without introducing a less deterministic broad-phase model.

### Islands and sleep propagation

Dynamic bodies are grouped by active non-sensor contacts and joints through retained scratch union-find arrays. Sleep eligibility is evaluated per island: connected bodies either remain awake together or enter sleep together. This avoids one resting body sleeping while a joint/contact neighbor is still active.

### Rotational CCD / TOI

Continuous bodies now sweep both translation and rotation. The CCD path estimates rotational sweep radius, samples the previous→current transform using `CcdSweepSamples`, brackets the first collision interval, then refines TOI with bounded bisection. Pure rotation can therefore generate a TOI event even when body translation is zero.

This is a bounded portable CCD algorithm, not an unbounded exact conservative-advancement solver. `CcdSweepSamples` and `CcdIterations` are explicit physics options and are preserved by `Engine2D` option snapshots.

### Browser simulation thread contract

Browser `Automatic` remains cooperative because that mode is universally valid under the pinned host baseline. Explicit `DedicatedThread` is accepted only after the host publishes a `BrowserSimulationThreadCapabilities2D` probe confirming all three requirements:

- thread-enabled WebAssembly runtime;
- cross-origin isolation;
- `SharedArrayBuffer` availability.

If any requirement is absent or the probe was never configured, `DedicatedThread` throws `PlatformNotSupportedException`. There is no silent cooperative fallback for an explicitly requested dedicated worker.

Physics remains deterministic CPU gameplay simulation. Moving the constraint solver to the GPU would weaken portability/determinism on WebGL2 and is not treated as a rendering fallback requirement.

## Stage 10.8 — GPU Effects / Particles / Animation / Lighting 3.0

### Transform-feedback particles in the unified pass

`GpuParticleSystem2D` keeps particle state entirely in ping-pong GPU buffers. Simulation substeps use transform feedback with rasterizer discard on OpenGL/WebGL2; inactive/dead particles are rejected by the render vertex shader rather than compacted on the CPU.

`PrepareFrame()` performs CPU-side uniform preparation before the pass. `RecordPrepared()` records transform-feedback substeps and the instanced particle draw into the caller-owned graphics pass. `GpuParticleRenderFeature2D` integrates this through the Stage 10.5 `RenderFeature2D` contract, preserving the Stage 10.2 invariant of one physical graphics pass per engine render view. The standalone compatibility `RecordFrame()` also emits exactly one physical pass.

### Texture-driven visual animation

`GpuAnimationTextureCompiler2D` samples visual animation clips offline/authoring-side into one RGBA8 `Texture2DArray`: clip = array layer, track = row, time sample = column. Per-track minimum/range metadata reconstructs values in GLSL ES 3.00. `GpuAnimationStateBuffer2D` stores retained per-instance start time, speed, clip layer and loop state; CPU writes happen only when playback state changes while frame time advances in the shader.

The RGBA8 path is explicitly quantized and visual. `AnimationPlayer2D` remains the deterministic gameplay-authoritative path for events/state machines/physics-relevant values. `MaterialPipelineAsset2D` now exposes transform-feedback varyings as part of the portable material pipeline contract, so custom GPU effects can use the same RHI feature without bypassing `Material2D`.

### Retained Lighting 3.0

`LightStore2D.PublishChanges()` now consumes a dirty-slot queue and appends a bounded `LightChange2D` journal. Mutating K lights patches K published slots; the hot compositor no longer materializes a new array of all lights.

`LightingCompositor2D` owns three frames-in-flight retained instance buffers. On a normal publication it reads only journal changes and writes changed instance slots into those mirrors. A full slot synchronization occurs only on first use, capacity growth or a genuine journal-history gap.
The instance mirrors use `GpuMutable` RHI residency because `LightStore2D` is authoritative. On GPU context-generation change the compositor invalidates its synchronization revision and performs a full republish on the next record. `GpuAnimationStateBuffer2D` likewise republishes its CPU-authoritative playback-state array immediately after context loss; particle buffers remain GPU-authoritative and are deterministically reseeded.

CPU camera culling has been removed from the light submission path. Dead/disabled slots are encoded as inactive GPU instances, offscreen light volumes are clipped by the GPU, and the compositor submits one additive instanced light-volume draw up to retained slot high-water plus one ambient/emissive fullscreen draw. Statistics distinguish logical published lights from submitted retained slots and report K-sized patches/upload bytes.

### Mandatory shadow/material surface integration

Lighting now takes one `LightingSurfaceInputs2D` value containing five valid GPU textures: albedo, normal, occlusion, emissive and shadow mask. `ShadowMask` is mandatory and is sampled by the light shader. Missing/stale/non-sampleable textures are errors. The old overloads that could omit a shadow surface were removed; no implicit all-white shadow fallback exists.

The canonical GPU-effects demo creates the shadow mask as a dedicated RenderGraph GPU pass before lighting. Applications can replace that producer with their own material/render feature/graph implementation without changing the compositor contract. Stage 10.8 does not claim a universal built-in geometry shadow-caster generator; it establishes the strict GPU surface contract that such a producer targets.

## Demo and diagnostics

`Stage101102UnifiedEngineDemo2D` is now the Stage 10.1–10.8 shared Desktop/Browser stress scene. In addition to the previous unified sprites/text/vector/tile/material paths it contains:

- `GpuParticleRenderFeature2D` with transform-feedback simulation inside the unified pass;
- a resting Physics 3.0 stack exercising persistent manifolds/islands;
- a pure-rotation continuous body exercising rotational TOI;
- GPU-effects lighting demo with an explicit RenderGraph shadow-mask producer.

The main diagnostics bundle records Physics 3.0 pair/contact/contact-point/island/topology values, GPU particle simulation substeps/physical-pass count, and browser simulation-thread capability state. These values should be included with Windows/OpenGL or Browser/WebGL2 runtime failure reports.

## Breaking/API changes

This milestone intentionally changes the pre-1.0 surface:

- `PhysicsContactPoint2D` adds stable `FeatureId`; physics statistics add contact-point/island/sleep/pair-topology counters.
- `PhysicsWorldOptions2D` adds `CcdSweepSamples`.
- browser simulation exposes `BrowserSimulationThreadCapabilities2D` and `SimulationThreadCapabilities2D`.
- `MaterialPipelineAsset2D` adds optional transform-feedback varying declarations.
- GPU animation asset/texture/state types and `GpuParticleRenderFeature2D` are new public APIs.
- `LightingCompositor2D.Record` now requires `LightingSurfaceInputs2D`; the old shadow-less overloads are removed.
- `LightingStatistics2D.VisibleLights` is replaced by `SubmittedLightSlots`, because visibility is GPU-authoritative rather than CPU-camera-cull output.

No compatibility wrappers were added. The public type snapshot is intentionally regenerated as part of this pre-1.0 milestone.

## Validation and hardware gate

Highest static gate:

```bash
node eng/validate-stage107108.mjs
```

On a machine with the pinned .NET 8 SDK also run:

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

The archive-generation environment has no executable .NET SDK/Roslyn and no physical OpenGL/WebGL2 context. Static contracts here therefore do not prove managed compilation, xUnit execution, transform-feedback shader linking, real contact-stack stability, browser threading prerequisites or GPU performance. Those remain mandatory external gates.

## Next milestone

Stage 10.9 is next: intentional Public API 1.0 redesign, stable Tier-1 versus advanced surface separation, first-class systems/services/importer/serializer registration, versioned migration/prefab/editor contracts and a new API freeze only after that redesign is complete.
