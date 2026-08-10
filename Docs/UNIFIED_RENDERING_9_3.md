# Stage 9.3 — Unified Rendering Architecture

Stage 9.3 replaces the high-level engine's fixed family sequence with one global integer layer stream shared by sprites, tilemaps, analytic shapes and GPU text. Lower layers are recorded first. If unlike primitive families share the same layer, the deterministic tie order is Sprite → Tilemap → Shape → Text; applications that require interleaving between families use distinct global layers. Sprite `Strict`/`Reorderable` batch semantics remain explicit and never cross a global layer.

`EngineRenderer2D` is the coordinator. For each view it first prepares the retained Sprite/Shape/Text state against the frame publication and then derives the global layer schedule from those exact prepared batch/layer runs plus the active tilemap layers. It never performs an O(scene-size) ordering pre-scan. Only the compact set of unique prepared global layers is de-duplicated and sorted, so the schedule cannot race ahead of the retained state it will actually record. Each visual frame acquires one `SceneSnapshotLease2D`; the same immutable World/camera publication is passed to all built-in render families so a simulation publication cannot split one visual frame across different World versions.

## Structural Node2D binding

Sprite, Text, Shape and Tilemap descriptors/bindings now carry their owning `NodeHandle2D`. Text and Shape keep local retained geometry and map changed World slots to affected GPU instance ranges. A transform-only World publication reads the bounded World change journal and patches only instances belonging to changed nodes. It does not relayout text or retessellate analytic shapes. A journal gap/truncation deliberately falls back to a full retained-state rebuild; it is not a CPU raster fallback.

Tilemaps transform camera bounds into node-local space for visibility, then compose the owning node matrix into the GPU world-to-clip transform. Camera components are also structurally associated with their entity node: the high-level engine composes node translation/rotation into the camera snapshot using the same immutable World publication. Non-uniform node scale is intentionally not mapped to scalar camera Zoom because that conversion is not lossless.

## Camera stack / GPU canvas target

`EngineRenderView2D` defines a high-level camera-stack entry. `RenderCanvasTarget2D` selects either the presentation surface or an RHI render target plus optional viewport/scissor. `EngineRenderer2D.SetRenderViews` installs a bounded stack; an empty stack uses the primary published scene camera.

All views reuse retained geometry. Per-view state is restricted to visibility planning, frame uniforms, viewport/scissor and destination target. Sprite retained master instances remain camera-independent. Tilemap/Text/Shape frame-uniform buffers are indexed by view × frame-in-flight to prevent one view from overwriting another view's uniforms before submission.

## GPU-only rule

This stage adds no software renderer, Canvas2D path, Skia fallback, WebGL1 path or CPU rasterization. CPU work is limited to scene publication, visibility/order metadata and retained GPU upload preparation; rasterization remains OpenGL/WebGL2.
