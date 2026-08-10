# Stage 7.0 architecture

## Dependency direction

```text
Core            Resources
  │                 │
  ├────────┬────────┘
  │        ▼
  │     Graphics (raster-RHI/resources/commands)
  │        ▲
  ▼        │
Scene ─────┴──── Render2D (retained GPU rendering)
  ▲  ▲              ▲
  │  ├── Physics    │
  │  ├── Serialization
  │  └── Engine (high-level composition)
  │                 │
Avalonia ───────────┤
  ▲                 │
  ├── Backends.OpenGL
  └── Backends.WebGL

Editor (desktop-only) → Scene/Graphics/Render2D/Serialization/Physics/Avalonia
```

`Avalonia2D.Render2D` depends only on Core, Graphics and Scene. It contains backend-neutral sprite, atlas, culling, batching and retained-instance logic. OpenGL and WebGL2 consume the same RHI resource descriptors, mutations and draw commands.

## Runtime layers

`Scene2D` owns ordinary hierarchy, camera, input and coherent fixed-step publication. `SpriteStore2D` owns mass sprite state. `TextureAtlas2D` owns image packing and page textures. `SpriteRenderer2D` consumes immutable publications and produces GPU-only RHI work.

The layers stay independent:

- a mass sprite is not required to be a `Node2D`;
- an atlas region is not a sprite and has no transform;
- a sprite resolves to a page texture/UV pair rather than allocator internals;
- render views refer only to `Camera2D` plus RHI target/viewport/scissor state;
- backend objects never leak through the public render API.

## Frame flow

```text
fixed update
  → mutate World2D / SpriteStore2D / dynamic atlas pixels
  → append typed sprite/world change records
  → publish immutable slot-patched scene and sprite snapshots
render request
  → acquire scene + sprite publications
  → consume only changed world slots from the publication journal (full lookup only at bootstrap/history gap)
  → refresh node-attached sprites through reverse dependencies
  → for each render view:
       camera content bounds
       → persistent spatial-index query
       → strict layer/order/stable-sequence base order
       → optional explicit reorderable runs
       → compact 52-byte visible instance plan
       → diff against retained frame/view mirror
       → merged dirty RHI buffer writes
       → adjacent texture/sampler batches
       → viewport/scissor render pass
  → one RHI submit
  → OpenGL or one binary WebGL2 packet
```

Strict alpha composition remains the default. Texture/state sorting is legal only inside explicit non-zero reorderable groups.

## Retained GPU storage

Sprite GPU storage is one retained buffer segmented by view and frame slot. Capacity grows geometrically. View allocation grows only to the observed high-water count rather than reserving `MaximumViews`; reducing views does not force reallocation. Callers can use `TrimRetainedMemory()` when reclaiming retained capacity is preferable to keeping it warm.

A buffer replacement never destroys a handle that commands in the current encoder may still reference. Replaced buffers enter a deferred-retire list and are released at a later frame boundary.

## Atlas asset flow

```text
RGBA8 source assets
  → validate alpha/color-space policy
  → static builder sort or dynamic allocation
  → padding + extrusion + content rectangle
  → premultiplied partial page upload
  → optional pending GPU mip generation
  → AtlasRegionInfo2D (page texture + UV + sampling)
  → SpriteDescriptor2D / SpriteStore2D
```

Static packing completes before sealing. Dynamic pages reuse free rectangles without moving active regions. Capacity failure is explicit; there is no standalone texture or CPU fallback.

## GPU and context lifecycle

The RHI registry retains current buffer data and context-reconstructible texture state. WebGL2 context restoration receives a full resource snapshot; atlas mip state observes context generation and regenerates required mip chains before sprite passes.

Multiple cameras, offscreen render targets and hardware scissor are recorded through the same RHI. Stage 6.6 added chunked tile/spatial systems; Stage 6.8 adds retained text/vector/effects through the same RHI without bypassing it.


## Stage 6.2 core/simulation hardening

- `RenderSurface2D` owns a reusable `RhiCommandEncoder2D`; finished command buffers are synchronous non-owning views into retained typed command storage.
- Desktop simulation is isolated on `SimulationHost2D`'s dedicated worker. Browser remains cooperative. Mutable scene/store state has one owner and render code consumes immutable snapshots.
- `World2D` marks dirty roots for transform propagation; only affected subtrees recompute world matrices, and immutable triple buffers receive changed-slot patches rather than full-world copies.
- World publications retain a bounded slot-change journal. Production renderer lookup is O(changed slots) in the normal path, including when render skips simulation publications; the initial/history-gap full lookup is explicit and observable.
- `SpriteRenderPlanner2D` maintains node→sprite reverse dependencies, so changed world nodes update attached retained sprites/spatial bounds without invalidating the entire sprite cache.
- Sprite culling uses the persistent `SpriteSpatialIndex2D`; there is no dense culling scan on stable production frames.
- Avalonia integration remains on 11.2.5 by product decision.

## Stage 6.4 RHI/compositing and Sprite Renderer 2.0

`RenderGraph2D` is the composition layer above the reusable RHI recorder. It owns retained transient render-target resources and compiles pass dependencies/hazards before frame execution. Undefined/discarded transient contents are rejected rather than silently reconstructed.

The sprite planner is now comparison-sort free: strict and explicitly reorderable paths use reusable stable radix arrays. Spatial lookup uses fine/coarse intrusive grids plus a large-object tier. Blend mode and compact shader variant are first-class retained batch keys. The sprite GPU ABI is 52 bytes.

OpenGL/WebGL2 execute the same load/store, depth-range, blend and color-format semantics. Desktop OpenGL treats surrounding Avalonia GL state as unknown at each submission, while retaining safe per-resource VAO attribute configuration; the dedicated WebGL canvas can retain more executor state.

## Stage 6.6 production asset architecture

`Avalonia2D.Resources.Assets` is the CPU asset ownership/cache layer. Providers resolve bytes asynchronously; registered importers produce typed immutable/owned values; SHA-256 content identity deduplicates aliases; CPU residency is refcounted/pinnable and LRU-budgeted. Filesystem access is a desktop-only provider, while HTTP/embedded/memory providers are browser-safe.

`Avalonia2D.Render2D.Assets.TextureAssetManager2D` is a distinct GPU-residency layer. Decode completion only enqueues `PendingUpload`; `SpriteRenderer2D`/`TilemapRenderer2D` call `ProcessGpuUploads` from the RHI-owner frame path. Texture content is deduplicated by content id + atlas policy, stored in dynamic atlases and evicted under a separate GPU budget. No async continuation creates GPU objects.

## Stage 6.6 massive-world architecture

`Tilemap2D` stores sparse Int64 chunk coordinates and dense cell arrays only inside existing chunks. Each chunk triple-buffers publication, and render/query consumers lease published arrays. Layers maintain sorted sparse row/column indices so camera capture enumerates occupied chunks in-range rather than dense world coordinates.

`TilemapRenderer2D` retains a GPU instance buffer per resident chunk and rebuilds only changed chunk/tile-set/origin versions. `ITileChunkProvider2D` + `TilemapChunkStreamer2D` provide bounded sparse streaming independently of storage medium; render-origin rebasing separates global Int64 identity from local float GPU transforms.

Input publishes up to eight mouse/touch/pen contacts in a fixed-size value snapshot. Sprite picking reuses the retained sprite spatial/order planner, while tile picking/spatial queries consume the exact published tile buffers used by rendering.


## Stage 6.8 text/vector/clipping architecture

Text is split into deterministic CPU preprocessing and GPU rasterization. `FontAsset2D` contains runtime-ready SDF glyph data/metrics; `TextLayoutEngine2D` handles Unicode scalar normalization, rich spans, fallback, kerning, wrapping and line direction; `TextScene2D` publishes retained immutable blocks; `TextRenderer2D` builds glyph instances only after a changed publication and then reuses the GPU instance buffer on steady frames. `GlyphAtlas2D` uses the existing dynamic atlas ownership model. Platform font bitmap rendering is not part of the runtime path.

Shapes use an analytic instanced path for common primitives and a tessellated triangle-list path for arbitrary simple vector geometry. Tessellation is mutation-time preprocessing. `ClipStack2D` plus `ClipMaskRenderer2D` map nested clipping to hardware scissor/stencil; stencil masks disable color writes and increment/decrement depth explicitly, so arbitrary polygon masks do not require CPU bitmaps.

## Stage 6.8 animation / GPU-effects architecture

Animation is simulation-side control data. Tracks sample into `IAnimationTarget2D` and the built-in sprite target mutates the existing dense sprite store; render ownership/publication therefore remains unchanged.

GPU particles extend the common RHI rather than introducing backend-specific engine code. Pipelines declare transform-feedback varyings, the encoder binds a non-overlapping destination range, and OpenGL/WebGL2 execute the same begin/draw/end capture semantics with rasterizer discard. `GpuParticleSystem2D` ping-pongs two state buffers and renders the latest state as instances; particle state does not round-trip through CPU after initialization/restart.

Lighting and post-FX are RenderGraph consumers. `LightStore2D` atomically swaps an immutable publication, `LightingCompositor2D` samples albedo/normal/occlusion, and post-processing chains retained fullscreen passes. `ResourcesReleasing` is emitted before graph-owned texture recreation so dependent retained bind groups can be destroyed before attachment lifetime ends. Custom post-FX uses a common shader-body contract and still records through the same RHI.


## Stage 7.0 physics/composition architecture

`PhysicsWorld2D` is a native CPU simulation subsystem with data-oriented generation slots and a retained sweep-and-prune membership/order set. Create/destroy updates sweep membership; fixed steps insertion-sort the previous ordering for temporal coherence rather than repopulating an active-body array. Construction options are copied behind the ownership boundary, and live body reads/queries require the owner thread while last-step statistics use a seqlock observer publication. It writes only changed transforms into `World2D`; rendering continues to consume the same immutable world publications and does not have a physics-specific draw path. Physics ownership can move to the dedicated desktop simulation worker.

`ComponentWorld2D` composes struct data over node identity through per-type dense+sparse stores and obeys explicit simulation-thread ownership just like the other mutable stores. Typed mutation versions and bounded per-type mutation journals let systems skip unchanged authoring stores and consume only changed nodes in the normal path; history overrun is explicit and triggers a correctness-preserving full resync. `World2D.StructureVersion` separates create/destroy traffic from transform traffic, so component lifetime cleanup is structure-gated rather than a per-frame scan.

`Avalonia2D.Serialization` persists stable node IDs, component codec versions and stable asset references; runtime handles are never serialized. Load/instantiate preflight validates hierarchy, transforms, asset records and component payload decoding before ordinary semantic mutation; Append preserves existing aliases while ReplaceChildren intentionally resets them. Scene and prefab formats are independently versioned. Sequential migrations upgrade older scene documents before instantiation.

`Avalonia2D.Engine` is optional orchestration, not a replacement for low-level APIs. It wires common scene/components/sprites/assets/physics/serialization ownership while keeping the RHI and retained stores directly available for advanced applications.

## Stage 7.0 tooling/hardening architecture

`Avalonia2D.Editor` is desktop-only and consumes public runtime services instead of creating a shadow scene/runtime. Undo/redo writes the live world, stable asset aliases remain serialization-safe, async editor imports reuse the runtime AssetManager provider/importer pipeline, and debug draw is emitted through the GPU shape renderer. Browser runtime packages do not reference the editor.

Profiling and diagnostics are bounded runtime services: frame samples use a fixed ring, percentile computation is explicit, runtime health counters are allocation-free in steady state, RHI resource inspection exposes current registry ownership, and diagnostic bundles serialize recent structured logs plus selected runtime sections. CI validates xUnit and Desktop builds on both Windows/Linux and runs an independent Browser/WebAssembly build with `wasm-tools`; static validators preserve GPU/no-fallback/Avalonia-pin contracts.
