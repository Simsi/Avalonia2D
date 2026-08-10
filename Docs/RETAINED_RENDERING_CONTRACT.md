# Retained rendering contract — Stage 6.8

## Purpose

Stage 6 turns the Stage 4 sprite path from a full per-frame instance stream into a retained, view-aware GPU path. The rendering contract remains GPU-only: CPU code plans, culls and writes RHI resource patches; OpenGL/WebGL2 execute the same RHI commands. There is no Canvas2D, software rasterizer, WebGL1 or 3D-object fallback.

## Composition order

The default policy is `SpriteBatchMode2D.Strict`.

Strict sprites are ordered by:

1. `Layer`;
2. `OrderInLayer`;
3. stable creation sequence.

The planner may batch only adjacent compatible strict sprites. It must never globally sort strict alpha-blended content by texture or sampler.

`SpriteBatchMode2D.Reorderable` is opt-in and requires a non-zero `BatchGroup`. Reordering is limited to a contiguous run with the same layer and batch group. Only that run may be state-sorted by shader/blend/sampling/texture using a stable allocation-free radix pass. Choosing this policy explicitly authorizes loss of authored `OrderInLayer` composition inside the group and is intended for content whose visual result is order-independent, such as opaque/cutout groups.

## Sprite change journal

`SpriteStore2D` appends bounded, versioned `SpriteChangeRecord2D` entries for:

- create/destroy;
- transform;
- color/opacity;
- UV;
- visibility;
- layer/order/batch policy;
- texture/sampler;
- node binding.

The journal is allocation-free on the owner thread after construction and reports a gap when a consumer falls behind its fixed retention window. A gap is a hard signal to rebuild consumer state rather than infer missing mutations.

The renderer still builds a compact visible plan because camera movement, parent transforms and order changes can alter GPU placement independently of a single sprite field journal entry. GPU patch selection is therefore verified against the retained frame/view mirror, preventing missed updates while keeping the semantic journal available to later specialized systems.

## Culling

Each render view builds a conservative world-space AABB for the camera content rectangle. Each sprite's transformed unit quad is tested against that AABB before sorting, instance encoding and upload.

Stage 6.4 uses a retained two-tier intrusive spatial index: fine cells for ordinary sprites, coarse cells for broader bounds, and a separate large-object tier. Membership removal walks only the sprite's own intrusive links; large queries iterate occupied cells instead of degrading to a dense all-sprite scan. Stage 6.6 adds a separate tilemap sparse row/column chunk index; tile content is intentionally not inserted into the sprite spatial index.

Culling is conservative: rotated/scaled sprites may survive an AABB test even if none of their pixels reach the viewport. False negatives are prohibited.

## Retained GPU instance storage

The GPU ABI is the 52-byte `SpriteGpuInstance2D`: the Stage 4 transform/color/UV payload plus an explicit alpha-cutoff scalar used by the cutout material path.

`RetainedSpriteInstanceBuffer2D` stores compact visible instances in retained segments indexed by:

`viewSlot × framesInFlight + frameSlot`.

These segments are the sprite renderer's frames-in-flight GPU upload ring: each frame/view slot has independent retained placement, so the renderer patches only the segment that can be consumed by that frame instead of overwriting storage still referenced by another in-flight frame.

For each segment it retains a CPU mirror of the last submitted compact plan. A new plan is compared against that mirror and only changed contiguous ranges are written with `RhiResourceRegistry2D.WriteBuffer`.

Dirty ranges are merged when their gap is at most `DirtyRangeMergeGapInstances`. If fragmentation exceeds `MaximumDirtyUploadRanges`, the renderer performs one full upload of that compact visible segment. This is a GPU buffer update, not a CPU rendering fallback.

After all frame slots have warmed up, an unchanged scene produces zero instance-buffer upload bytes. Changing one compact instance can produce a single 52-byte update. A changed camera/order may legitimately make a larger range dirty because compact visible placement changed.

## Capacity and resource lifetime

Instance capacity grows geometrically. The retained GPU allocation grows only to the high-water active render-view count, frames in flight and per-view capacity; it is not preallocated for `MaximumViews`. Decreasing the view count does not automatically churn GPU buffers. `SpriteRenderer2D.TrimRetainedMemory()` performs explicit compaction when a caller chooses the synchronization/memory tradeoff.

A capacity or view-count change can replace the underlying RHI buffer while commands from an earlier view in the same encoder still reference the previous buffer. Therefore replaced buffers are deferred-retired. They remain live through the current command recording/submission and are destroyed by `BeginFrame()` at the next frame boundary. Destroying a buffer immediately during multi-view recording is forbidden.

All mirrors are invalidated after buffer replacement, forcing a complete upload for each affected frame/view segment before it is drawn.

## Multiple cameras and render targets

`SpriteRenderer2D.SetRenderViews` accepts explicit `SpriteRenderView2D` definitions. A view contains:

- stable positive `ViewId`;
- a `Camera2D`;
- presentation surface or retained RHI render target;
- optional hardware viewport;
- optional hardware scissor rectangle;
- color load/store operations and clear color.

The default configuration uses the `Scene2D` camera and presentation surface as one view.

Every view receives an independent frame uniform resource. This is required because resource writes are retained in the RHI registry before a single command packet is submitted; reusing one uniform buffer for multiple passes would make all passes observe the final camera state.

Stage 6.4 render-target color attachments support explicit `Rgba8Unorm` (linear) and `Rgba8UnormSrgb` (sRGB) contracts. Sprite pipelines are specialized by target format so framebuffer color-space conversion remains explicit instead of implicit backend behavior.

## Scissor foundation

A view may set a `RhiScissorRect2D`. The rectangle is validated against the render-target dimensions and emitted as an RHI hardware scissor command. This provides a zero-fragment-work rectangular clipping foundation.

Nested/per-sprite clip stacks, stencil masks and arbitrary masks are not part of Stage 6; they belong to Stage 8. Stage 6 culling uses the full camera content bounds rather than shrinking world culling to a scissor rectangle.

## WebGL2 interop and context loss

One managed `RhiDevice2D.Submit` produces one binary WebGL2 packet submission. Sprite instance changes are serialized as retained RHI buffer mutations before the command stream; no C#→JavaScript call is made per sprite.

The RHI registry owns the current CPU representation of retained buffers/textures. On WebGL context restoration the backend requests/emits a full resource snapshot, so current retained instance-buffer contents, atlas base levels, pipelines and targets are recreated. Atlas mip state separately detects the new graphics-context generation and regenerates mips before sprite passes when required.

No software rendering path is selected on context loss. Rendering resumes only after the GPU resource graph has been recreated successfully.

## Diagnostics

`SpriteRendererStatistics2D` exposes at least:

- submitted/visible sprites;
- culled sprites;
- explicitly reordered sprites;
- batches/draw calls;
- texture and sampler transitions;
- uploaded instance bytes;
- upload range count;
- retained instance GPU bytes;
- render-view count;
- sprite/world publication versions.

These counters are intended for the Stage 6 demo, logs and future acceptance gates. They are not substitutes for physical GPU timing.

## Required invariants

- Strict alpha order is deterministic.
- Reordering occurs only inside an explicit non-zero reorderable group.
- Hidden/fully transparent/stale-node/out-of-view sprites are removed before GPU instance upload.
- A stable warmed frame does not rewrite retained instance data.
- Dirty GPU writes are range-based and merged.
- No command may reference a destroyed retained buffer.
- Each camera/view has distinct frame-uniform storage.
- A WebGL managed submit uses one binary packet call.
- Context restoration rebuilds retained GPU state; it never falls back to CPU rendering.


## Node-attached incremental invalidation (Stage 6.2)

The planner keeps intrusive reverse links from each World2D node slot to attached sprite slots. A changed node world matrix/enabled/generation state refreshes only those linked sprite cache entries and spatial memberships. World publication version changes by themselves must not trigger `FullRebuild` of node-attached sprites. World-derived dirty slots are merged with sprite publication deltas before per-view patching.


## Stage 6.8 retained extensions

Stage 6.8 extends the retained rule to text and effect systems. Text/shape publications rebuild CPU layout/instance or tessellated geometry only after mutation; steady frames retain GPU buffers and update only per-frame uniforms. GPU particles retain both ping-pong state buffers and evolve state entirely through transform feedback. Lighting publishes one immutable light/ambient object so render reads cannot observe a torn simulation mutation. RenderGraph-dependent lighting/post-FX bind groups are invalidated before graph attachments are resized or destroyed.
