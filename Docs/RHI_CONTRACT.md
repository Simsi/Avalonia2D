# RHI contract — current Stage 9.2 additions

Stage 9.2 supersedes any historical text below that assumes every GPU resource has a full retained managed mirror or that a backend holds a registry submission lease during GPU calls. Current rules are:

- descriptors carry `RhiResourceResidency2D`; Automatic resolves buffers to Retained/Streaming/GpuMutable and render targets to GpuOnly;
- only Retained resources have authoritative full registry CPU storage; Streaming/GpuMutable use bounded immutable upload staging;
- `CaptureSubmissionDelta` returns backend-owned typed records with retained staging references and releases the registry lock before backend work;
- successful backend consumption is followed by `AcknowledgeSubmission`; failed submissions are not acknowledged;
- unacknowledged non-retained upload state may not be evicted; overflow/history-gap corruption fails explicitly;
- context generation changes are explicit and owners republish/reseed non-retained GPU state;
- dependency validation uses reverse edges; resource deletion still requires dependents to be destroyed first.

See `STAGE_9_1_9_2.md` for the full rationale.

---

# Raster-RHI contract — Stage 6.4

The Avalonia2D RHI is retained-resource, explicit-state, synchronous-submit and fail-fast. Desktop OpenGL and Browser WebGL2 execute the same semantic command/resource model. Backend-specific optimization is allowed; backend-specific public behavior and CPU render fallbacks are not.

## Resources

`RhiResourceRegistry2D` owns generation-bearing handles for buffers, textures, samplers, shader modules, pipelines, bind groups and render targets. Descriptors are immutable and dependency lifetime is validated. The bounded mutation journal produces either deltas or a dependency-ordered full snapshot after a history gap/context restore.

Texture color storage is explicit. `Rgba8Unorm` is linear, `Rgba8UnormSrgb` is sRGB, and `RhiTextureDescriptor2D.ColorSpace` exposes that distinction. The portable texture-backed render-target profile is currently single-sample; `sampleCount != 1` throws and there is no software MSAA/resolve fallback.

## Commands and lifetime

`RhiCommandEncoder2D` is reusable. Record with `Reset() -> commands -> Finish() -> synchronous submit`; `RhiCommandBuffer2D` is a non-owning view of encoder storage and must never survive the next reset.

Commands are typed value records, with no boxed `object` payload. Render-pass encoding uses stack-only `RhiRenderPassEncoder2D`. The recorder suppresses repeated pipeline, viewport, scissor, bind-group, vertex/index slice, blend-constant and stencil-reference commands while preserving pass defaults.

A finished command buffer retains/revalidates every referenced resource handle for the synchronous submission boundary.

## Render passes

A pass has explicit color/depth load and store operations. `Discard` makes previous/final contents undefined by contract. Backends issue framebuffer invalidation hints where supported. Lack of the optional invalidation entry point may cost bandwidth but does not introduce a different rendering path.

Viewport `MinimumDepth/MaximumDepth` is real backend state. Scissor, color/depth/stencil write state and blend/stencil defaults are reset to defined pass semantics before draw state is applied.

Desktop OpenGL enables `GL_FRAMEBUFFER_SRGB` for sRGB attachments and disables it for linear attachments. OpenGL ES/WebGL2 uses the attachment encoding semantics of those APIs.

## Render graph

`RenderGraphBuilder2D` compiles declared texture reads/writes and explicit pass dependencies once. Graph-owned logical transient textures are physically retained across frames and recreated only when surface-relative dimensions change.

Compilation rejects sampled reads before a writer, reads/loads after a discarded writer, loads before defined contents, same-pass portable attachment sampling and cyclic dependencies. Runtime execution uses the precompiled order and retained arrays/resources.

## Dynamic data

`RhiDynamicBuffer2D` and the sprite retained-instance buffer use disjoint frame regions so the CPU does not overwrite bytes referenced by recent submissions. Resource updates reference retained registry backing ranges where possible rather than cloning every payload.

## Alpha/compositing

Premultiplied alpha is the standard 2D contract. Standard blending is `ONE / ONE_MINUS_SRC_ALPHA`. RHI blend descriptors also expose opaque, additive, multiply and screen presets; higher-level renderers select them explicitly.
