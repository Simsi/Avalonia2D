# Stage 9.8 — GPU Lighting, Effects, Animation & RenderGraph 2.0

Stage 9.8 keeps OpenGL and WebGL2 on one RHI contract and removes the old lighting cost model where every fullscreen pixel iterated a fixed array of all lights. It also promotes RenderGraph lifetime/MSAA semantics, layered animation and transform-feedback particles into explicit production contracts.

## Scalable portable lighting

`LightingCompositor2D` publishes lights once, camera-culls point-light bounds on CPU and streams only the visible `LightInstance` records. Ambient plus emissive is one fullscreen pass. Visible point lights are rendered with one instanced additive volume draw; each fragment evaluates one light instead of iterating the whole scene light list.

The lighting inputs are explicit albedo, normal, occlusion and emissive textures. The old overload without an emissive input remains a convenience path that binds a neutral emissive source; it does not switch to CPU lighting. `LightingStatistics2D` reports published/visible lights, draw calls and uploaded instance bytes.

This is deliberately WebGL2-compatible: no compute-shader requirement and no software fallback. Very large overlapping lights can still be fill-rate bound because their volume quads cover many pixels; Stage 9.10 must profile worst-case overdraw on target GPUs.

## GPU particles

`GpuParticleSystem2D` keeps both particle state buffers as `RhiResourceResidency2D.GpuMutable`; simulation remains transform feedback on GPU. Linear drag, radial acceleration and tangential acceleration are evaluated in the simulation shader.

Simulation uses bounded fixed-size substeps. If a rendered frame cannot consume all queued simulation time within `MaximumSimulationSubsteps`, the remainder stays in `PendingSeconds` for later GPU substeps instead of being silently discarded or simulated on CPU. Context loss uses the existing explicit GPU-mutable reset/reseed contract.

## Layered animation/controller

`AnimationMixer2D` adds multiple layers, override/additive blending, per-layer property masks, clip cross-fades and event delivery while applying each target property once per mixer update. `AnimationController2D` adds named states and typed float/int/bool/trigger parameters with conditional transitions, exit time and transition fade duration. Parameter type mismatches fail explicitly.

Animation remains owner-thread CPU semantic evaluation; it writes values consumed by the retained engine state and is not a rendering fallback.

## RenderGraph 2.0

Render-graph textures now declare `Transient` or `Persistent` lifetime. Compilation computes first/last use and aliases descriptor-compatible transient logical textures whose lifetimes do not overlap. Persistent resources never alias. `RenderGraphResourceStatistics2D` exposes logical/physical/aliased resource counts and resolve passes.

`RenderGraphCanvas2D` groups color/depth-stencil attachments for reusable offscreen work. Custom passes implement `IRenderGraphPass2D`: they must declare reads/writes in `Configure`, and record through the pass-scoped context. Access to undeclared logical textures is rejected so transient aliasing cannot be invalidated by hidden dependencies.

The existing post-processing library remains GPU-only and includes bloom extraction, separable blur, combine and color grading; custom GPU post passes can be scheduled through the same graph contract.

## True hardware MSAA resolve

RHI texture descriptors support sample counts 1/2/4/8. A multisampled texture is GPU-only render-target storage: it cannot be sampled, CPU-uploaded or mipmapped. RenderGraph `AddResolvePass` emits the dedicated `RhiCommandKind2D.ResolveTexture` command into a single-sample destination.

OpenGL implements resolve with reusable read/draw framebuffers and `glBlitFramebuffer`. WebGL2 uses multisampled renderbuffers, persistent resolve framebuffers and `blitFramebuffer`. Unsupported sample counts/features throw; there is no shader-copy or CPU resolve fallback.

This changes the browser packet ABI to **v5**. Command id 19 is `ResolveTexture`; capabilities expose `MultisampleRenderTargets`, `FramebufferResolve` and `MaximumSampleCount`.

## Demo and validation

The Stage 6.8 systems demo now exercises a four-channel lighting G-buffer including emissive, and the clipping/offscreen path renders 4× MSAA then performs a hardware resolve before sampling/presentation. `Stage98GpuEffectsRenderGraphTests` covers transient aliasing, persistent non-aliasing, hardware resolve, instanced light volumes, GPU-mutable particle backlog semantics and layered/controller animation.

The platform baseline remains SDK 8.0.100 / .NET 8 / Avalonia 11.2.5. Real OpenGL/WebGL2 MSAA limits, output parity, GPU timing and fill-rate behavior must be validated on Windows/browser hardware in Stage 9.10.
