# Stage 6.8 — GPU text/vector/clipping, animation, GPU particles, lighting and post-FX

Version: `0.1.0-alpha.6.8`  
Avalonia: **11.2.5 exactly**. Avalonia 12 remains prohibited by product decision.

Stage 6.8 implements revised roadmap points 7 and 8 on top of the retained Stage 6.2–6.6 foundation. The rendering contract remains GPU-first on Desktop OpenGL and Browser WebGL2. CPU work is limited to tasks that are naturally preprocessing/control work: Unicode scalar layout, vector tessellation, animation sampling, asset preparation and command recording. Rasterization, particle-state evolution, clipping/masking, lighting and post-processing are GPU operations only.

## GPU text

The text stack consists of `FontAsset2D`, `TextLayoutEngine2D`, `GlyphAtlas2D`, `TextScene2D` and `TextRenderer2D`.

- `FontAsset2D` is a backend-neutral font/glyph asset containing glyph metrics, SDF samples and pair kerning. Runtime text rendering does not call Avalonia, Skia or a platform font rasterizer.
- `FontAssetImporter2D` reads the portable `A2DFONT1` container so an application/toolchain can ship deterministic preprocessed font assets to Desktop and Browser.
- Layout normalizes text to NFC, enumerates Unicode scalar values, supports rich spans, primary/fallback fonts, pair kerning, combining-mark attachment, word/character wrapping, alignment and explicit/automatic LTR/RTL line direction.
- The built-in portable layout layer is intentionally not advertised as a complete OpenType GSUB/GPOS/Bidi implementation. Complex-script-specific shaping can be performed by an importer/toolchain before glyph mappings are emitted; there is no silent platform shaping fallback.
- `GlyphAtlas2D` stores SDF glyphs in the existing dynamic atlas. Glyph preparation/allocation occurs only when a changed text publication references a new glyph.
- `TextScene2D` publishes immutable retained text blocks. `TextRenderer2D` only rebuilds layout and instance data after publication changes. A stable frame updates only the camera uniform and records instanced draws.
- Text output uses premultiplied alpha and `fwidth`-based SDF edge reconstruction on GPU.

## GPU analytic and vector shapes

Two complementary paths are exposed:

1. `ShapeScene2D` + `ShapeRenderer2D` — a retained instanced analytic path for rectangles, rounded rectangles, ellipses and capsules. Fill/stroke coverage is evaluated in the fragment shader.
2. `VectorPath2D` + `VectorPathTessellator2D` + `VectorMeshRenderer2D` — CPU path flattening/tessellation followed by retained GPU triangle-list rasterization for arbitrary simple polygon fills and stroked paths.

Tessellation is preprocessing, not a CPU rendering fallback. Invalid/self-intersecting/degenerate fill input is rejected explicitly instead of being rasterized into a bitmap.

## Hardware clip/mask stack

`ClipStack2D` provides allocation-bounded nested scissor and logical stencil depth. `ClipMaskRenderer2D` writes stencil masks with color writes disabled:

- push: stencil `IncrementClamp`;
- pop: stencil `DecrementClamp`;
- content: stencil compare `Equal`, write mask zero;
- analytic rounded rectangle/ellipse/capsule masks;
- arbitrary tessellated polygon masks;
- retained per-frame upload rings for mask instances/vertices.

The path uses `Depth24Stencil8` and the common RHI, so Desktop OpenGL and Browser WebGL2 receive the same semantics. No offscreen CPU mask bitmap exists.

## Animation

`Animation2D` adds deterministic CPU control/sampling without allocating on ordinary player updates after construction:

- float/vector/color/vector4 keyframes;
- step, linear and smooth-step interpolation;
- clips, looping and timeline events;
- sprite position/size/rotation/opacity/tint/UV/pivot targets;
- sprite-sheet UV clip builder;
- generic `IAnimationTarget2D` for application properties;
- parameterized state machine and transitions.

Animation mutation remains on the simulation owner thread and feeds the existing retained publication system; it does not introduce a second render-state ownership model.

## Transform-feedback RHI and GPU particles

Stage 6.8 extends the common RHI with portable transform feedback:

- `RhiFeature2D.TransformFeedback` capability;
- `RhiBufferUsage2D.TransformFeedback`;
- `RhiPrimitiveTopology2D.PointList`;
- pipeline-declared transform-feedback varying names;
- `SetTransformFeedbackBuffer`, `BeginTransformFeedback`, `EndTransformFeedback` commands;
- overlapping vertex-source/transform-feedback-destination ranges are rejected by the command encoder;
- WebGL binary packet remains one submission and is version **3**;
- OpenGL uses `glTransformFeedbackVaryings`, `glBindBufferRange`, `glBeginTransformFeedback`/`glEndTransformFeedback` and rasterizer discard;
- WebGL2 uses the corresponding native WebGL2 calls and `INTERLEAVED_ATTRIBS`;
- both executors clean up active transform-feedback/rasterizer-discard state if execution faults.

`GpuParticleSystem2D` owns two full GPU state buffers and ping-pongs them. Particle integration, lifetime/spawn reset, velocity/acceleration, size and color evolution run in the vertex shader while rasterizer discard is active. The produced state buffer is then consumed as an instance buffer by the particle draw pass. The CPU does not update individual particles after initialization/restart.

If the required transform-feedback capability is unavailable, the feature is unsupported. There is intentionally no CPU particle-simulation substitute.

## 2D lighting

`LightStore2D` publishes a complete immutable lighting snapshot atomically: enabled point lights, ambient color/intensity and publication version switch together. The portable compositor currently supports up to 64 point lights per pass.

`LightingCompositor2D` is a fullscreen RenderGraph pass that samples:

- premultiplied albedo;
- tangent/2D normal texture;
- scalar occlusion/visibility texture.

It reconstructs world position from the camera and pixel coordinates, applies ambient + point-light attenuation/normal response, and writes GPU-composited premultiplied output.

The portable common target profile remains RGBA8/RGBA8-sRGB because float render targets are not yet a guaranteed common RHI capability. No software HDR substitute is used.

## Post-processing and custom passes

`PostProcessPass2D` adds retained fullscreen GPU effects:

- color grade (exposure/saturation/contrast);
- bloom threshold extraction;
- half-resolution horizontal/vertical Gaussian blur;
- bloom combine;
- premultiplied-alpha-correct color grading/combine.

`PostProcessGraphBuilderExtensions2D.AddBloomColorGrade` constructs these dependencies through `RenderGraph2D`.

`CustomPostProcessPass2D` exposes a backend-neutral shader-body contract (`Avalonia2DProcess`) with source/secondary textures, UV and four `vec4` parameter slots. Custom effects remain part of the common GPU RHI instead of requiring OpenGL/WebGL-specific application code. The custom shader must return premultiplied RGBA.

RenderGraph now raises `ResourcesReleasing` before graph-owned attachments are destroyed/recreated. Lighting/post-FX passes use that hook to destroy retained bind groups that reference those textures, preserving strict RHI resource lifetime rules during resize.

## Demo acceptance scenes

The Desktop and Browser showcase now includes three Stage 6.8 scenes:

- **GPU text + vector + clipping** — retained SDF text, analytic/vector geometry and nested stencil masks including an arbitrary polygon mask.
- **Animation + GPU particles** — animated emitter/property control with 80,000 particles updated through transform feedback.
- **Lighting + post-FX** — albedo/normal/occlusion G-buffer pattern, multiple moving/static point lights, bloom/color grading and a custom GPU vignette pass.

All previous Stage 6.4 stress scenes and Stage 6.6 assets/tilemaps/input scenes remain present for regression testing.

Desktop structured log path: `logs/avalonia2d-stage68.jsonl`.

## Hardening completed in the milestone

The final Stage 6.8 pass also closes several failure-path and invariance issues: immutable publication surfaces for text/shapes, defensive glyph-SDF ownership, bounded animation event work, transform-feedback fault cleanup, deterministic first respawn for delayed particles, explicit render-target format rejection, and premultiplied-alpha preservation through lighting/bloom/color grading.

## Validation

Authoritative static/JavaScript command:

```bash
node eng/validate-stage68.mjs
```

It cascades all previous Stage 2→6.6 validators, verifies the Stage 6.8 source contracts, runs WebGL2 JavaScript syntax checks and executes the binary packet/module test including an actual transform-feedback packet.

With .NET 8 installed, use `build.sh` or `build.ps1`; they additionally run all xUnit tests and build both Desktop and Browser demos.

The delivery environment used to package this milestone has Node.js but no .NET SDK and no physical OpenGL/WebGL2 context. Managed compilation/xUnit and physical GPU execution therefore remain external acceptance checks and are not claimed as locally executed.
