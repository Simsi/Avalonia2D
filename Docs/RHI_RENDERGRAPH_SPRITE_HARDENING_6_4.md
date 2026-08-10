# Stage 6.4 — RHI 2.0 / Render Graph / Sprite Renderer 2.0

Version: `0.1.0-alpha.6.4`.

This milestone implements revised roadmap points 3 and 4. Avalonia remains exactly pinned to `11.2.5`; Avalonia 12 is explicitly forbidden by product decision and by `eng/validate-stage64.mjs`.

## 1. Render graph

`RenderGraphBuilder2D` declares graph-owned color/depth textures and ordered raster passes. A pass declares sampled reads, one color/presentation target, an optional depth/stencil target, and optional explicit dependencies. Compilation performs dependency/hazard analysis once and emits a stable topological execution order.

The graph rejects invalid transient-content flows instead of guessing:

- sampled read before any writer;
- sampled read after a writer with `Store=Discard`;
- `Load` before transient contents have ever been defined;
- `Load` after a writer with `Store=Discard`;
- sampling an attachment from the same portable pass in which it is written;
- depth sampling, which is outside the current portable RHI contract.

Graph textures are logical transient resources but their physical texture/FBO allocations are retained across frames. Surface-relative allocations are recreated only when their resolved size changes. This avoids per-frame GPU allocation/deallocation churn. Physical lifetime aliasing between non-overlapping graph textures is deliberately deferred until profiling proves it useful.

## 2. Pass semantics and backend state

`RhiLoadOperation2D.Discard` and `RhiStoreOperation2D.Discard` now reach the backends. WebGL2 uses `invalidateFramebuffer`; OpenGL uses `glInvalidateFramebuffer`/`glDiscardFramebufferEXT` when available. Lack of the invalidate hint does not alter rendered correctness: discard means contents are undefined by contract, while the backend simply cannot provide the optional tile-memory hint.

Viewport `MinimumDepth`/`MaximumDepth` is now executed through `glDepthRange[f]` / `WebGL2RenderingContext.depthRange`.

The reusable command encoder suppresses redundant pipeline, viewport, scissor, bind-group, vertex/index-buffer, blend-constant and stencil-reference commands before submission. OpenGL additionally caches pipeline/VAO state, per-pipeline vertex-buffer attribute configuration, the VAO element-buffer binding and compatible bind-group state across passes in the same submission. Cross-submission desktop program/VAO state is intentionally treated as unknown because Avalonia owns the surrounding GL context.

The retained resource registry has an allocation-free steady no-change delta fast path. Backends use its monotonic serial to detect a concurrent mutation after submission instead of constructing a second empty immutable delta.

WebGL2 retains its dedicated canvas/context and caches executor state. Resource lookup uses numeric handle ids rather than transient string keys; compatible bind-group and VAO element-buffer bindings can survive pass boundaries until a pipeline/resource mutation invalidates them.

## 3. Color space and render-target contract

`RhiTextureDescriptor2D.ColorSpace` makes linear vs sRGB storage explicit:

- `Rgba8Unorm` => linear storage;
- `Rgba8UnormSrgb` => sRGB storage;
- non-color formats are treated as linear/non-color data.

Desktop OpenGL enables `GL_FRAMEBUFFER_SRGB` for sRGB graph/render targets and disables it for linear targets. OpenGL ES/WebGL2 follows attachment encoding semantics. Sprite pipelines are materialized for both `Rgba8Unorm` and `Rgba8UnormSrgb` targets, so the renderer never silently substitutes a mismatched color format.

The portable texture-backed render-target profile remains single-sample. `sampleCount != 1` throws. There is no CPU/software MSAA fallback. A future multisample path must expose an explicit backend-guaranteed resolve resource/operation before the capability is advertised.

## 4. Compositing/blend modes

`SpriteBlendMode2D` is part of retained sprite state and batching:

- `PremultipliedAlpha` — default `ONE / ONE_MINUS_SRC_ALPHA`;
- `Opaque` — blending disabled; intended for truly opaque source data;
- `Cutout` — alpha test plus opaque write;
- `Additive`;
- `Multiply`;
- `Screen`.

Textures remain premultiplied. Cutout deserves special handling: surviving pixels recover straight RGB from premultiplied texture storage and write opaque RGB/alpha, avoiding dark fringes with blending disabled.

`SpriteShaderVariant2D` is a compact dense-store material key rather than a per-sprite heap object. Stage 6.4 ships `Textured` and `Grayscale` variants; the same key is carried through snapshots, retained cache, radix ordering, batch state and pipeline selection. This is the foundation for a later custom material registry without bloating every sprite.

The GPU instance ABI is now 52 bytes: the previous 48-byte payload plus a 4-byte alpha-cutoff field.

## 5. Ordering

The planner no longer uses `Array.Sort`, an `IComparer`, or a delegate-based comparison sort on the render path.

Strict composition uses reusable stable LSD radix passes over:

1. `StableSequence`;
2. signed `OrderInLayer`;
3. signed `Layer`.

Because radix passes are LSD, the final primary order remains `Layer -> OrderInLayer -> StableSequence`.

Explicit reorderable groups remain bounded by authored layer/group boundaries. Inside such a group a second stable radix key groups texture registry/index/generation, sampling, blend mode and shader variant while retaining stable sequence as the final tie-breaker. No transparent sprite is reordered unless the author explicitly selects `Reorderable` with a non-zero batch group.

## 6. Spatial index 2.0

The old `Dictionary<cell,List<slot>>` design has been replaced by a configurable two-grid + large-object index:

- fine grid for ordinary sprite bounds;
- coarse grid for larger bounds;
- compact separate tier for bounds exceeding the configured coarse membership budget.

Grid membership is represented by intrusive pooled nodes. Removing/moving a sprite walks only that sprite's memberships and unlinks each cell in O(memberships); there is no `List.IndexOf` cell scan. Non-spatial dirty updates keep their existing memberships when bounds are unchanged.

Very zoomed-out queries iterate occupied cells instead of falling back to `QueryAll` over every sprite slot. Candidate de-duplication uses retained visit-stamp arrays.

The large-object tier is intentionally separate so giant bounds cannot explode grid membership. It is still linearly visited per view; workloads containing very large numbers of giant objects should use the future chunk/large-world subsystem rather than represent each chunk as a giant sprite.

## 7. WebGL packet path

Packet ABI is version 2. The writer no longer copies every frame from growable storage to a separate `_interop` array. It keeps one geometrically growing high-water managed byte array and sends the logical packet length separately; packet-length fluctuations below that high-water mark neither allocate nor trigger an extra managed full-packet copy. Capacity grows only when a packet exceeds the previous maximum.

Resource maps use integer ids. Pipeline vertex-layout lookup, configured vertex buffers and configured element-buffer state are retained with the VAO. The WebGL host retains a `PacketReader`, execution-state object and reusable command-handle scratch records across submissions; resource-free steady packets may retain their bound program/VAO, and compatible bind-group/element-buffer state survives pass boundaries. Resource mutations explicitly invalidate cached execution bindings. Uniform-buffer offset alignment is cached at host creation. Viewport/scissor/blend state is cached. Load/store discard and depth-range semantics are executed in JavaScript. ABI v2 omits render-pass labels from the binary hot path because the executor does not consume them.

The .NET 8 JS import still marshals `byte[]` by value at the runtime boundary; Stage 6.4 removes the avoidable managed copy before that boundary, not the runtime's own marshaling cost.

## 8. Showcase and diagnostics

The Desktop/Browser showcase adds `GPU blend modes + sRGB target`, exercising all six blend modes and the grayscale shader variant while rendering the same workload both to an `Rgba8UnormSrgb` offscreen target and to the presentation surface. This makes format-specific pipeline/framebuffer color-space state observable without a CPU compositor. HUD statistics now include:

- blend/shader/pipeline transitions;
- fine/coarse/large spatial occupancy;
- retained upload ranges/bytes;
- existing world delta/full-scan and RHI allocation telemetry.

Desktop structured logs are written to `logs/avalonia2d-stage64.jsonl`.

## 9. Validation

Primary contract command:

```bash
node eng/validate-stage64.mjs
```

It recursively executes Stage 2–6.2 validation, JavaScript syntax/module tests and the Stage 6.4 contracts. With a .NET 8 SDK, `build.sh` / `build.ps1` additionally run xUnit plus Desktop and Browser builds.

The packaging environment used for this delivery does not provide a .NET SDK or physical GL/WebGL2 context. Therefore managed compilation/xUnit and real GPU execution cannot be claimed locally; they remain mandatory on the consumer Windows/browser machines.
