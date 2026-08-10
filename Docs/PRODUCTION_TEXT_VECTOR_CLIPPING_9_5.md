# Stage 9.5 — Production Text, Vector Graphics, Masks & Clipping

Platform baseline is unchanged: .NET 8 / SDK 8.0.100 / Avalonia 11.2.5.

## Text pipeline

- `ITextShaper2D` separates layout from shaping. `OpenTypeTextShaper2D` is the portable default and operates on Unicode scalar/cluster data, directional runs, fallback fonts, Arabic joining forms, ligatures, pair positioning and combining marks.
- Font assets are glyph-ID based. `FontAsset2D` stores SDF or three-channel MSDF glyph fields and optional compiled OpenType layout tables.
- `OpenTypeFontCompiler2D` imports TrueType-outline sfnt fonts and compiles cmap/metrics, legacy kern and a portable GSUB/GPOS subset into engine data. CFF/CFF2 outlines are rejected instead of silently using a platform/CPU rasterizer; production CFF fonts must be precompiled to A2DFONT2 by tooling/plugin code.
- Text layout consumes shaped glyph IDs/clusters. SDF/MSDF rasterization and antialiasing happen only in the GPU fragment shader.
- Arabic joining skips transparent combining marks/ZWJ, honors ZWNJ as an explicit joining barrier, and zero-width format controls are never emitted as visible replacement quads.
- Runtime sfnt parsing is fail-fast and table/glyph bounded: malformed cmap/loca/glyf/GSUB/GPOS offsets are rejected rather than read across adjacent tables or glyph records.
- The shaping interface is intentionally replaceable. The built-in implementation is not a claim of full ICU/UAX#9/Indic/OpenType coverage; complex scripts outside its compiled subset should use a richer `ITextShaper2D` implementation while keeping the same GPU atlas/render path.

## Vector pipeline

- `VectorPath2D` supports multiple contours, quadratic/cubic curves and adaptive flattening. Fill/stroke coverage fringes are generated as geometry with coverage attributes; joins are built on the true outside of each turn and rasterized by the GPU.
- Fill supports NonZero/EvenOdd and coverage fringes; strokes support miter/bevel/round joins, butt/square/round caps and dash patterns.
- `VectorPaint2D` provides solid, linear and radial paint evaluated analytically in the GPU fragment shader. No CPU bitmap raster fallback exists.
- `VectorScene2D` is the CPU-authoritative retained store. `VectorMeshRenderer2D` participates in the unified engine layer stream, camera stack, scissor and stencil canvas.
- Vector descriptors may bind structurally to a `Node2D`. World-only publications patch only the vertex ranges attached to changed node slots. GPU upload fan-out is bounded; pathological fragmentation collapses to one contiguous refresh.
- High-level API: `Entity2D.AddVector`, `Entity2D.Vector`, `EngineAdvanced2D.Vectors`, and `EngineRenderer2D.Vectors`.

## Clipping and masks

- `RenderCanvasTarget2D.StencilReference` is honored by Sprite, Tilemap, Shape, Vector and Text pipelines.
- Portable stencil clipping requires an explicit RHI render target with a `Depth24Stencil8` attachment. The presentation surface is never assumed to provide stencil and there is no CPU fallback.
- `ClipMaskRenderer2D.PrepareView` records GPU mask pushes/pops against the same camera/view dimensions. A caller renders masks to the explicit target, then renders an engine canvas with the corresponding non-zero stencil reference.
- Scissor and stencil may be combined.

## Retained ordering

Global layer tie order is deterministic: Sprite → Tilemap → Shape → Vector → Text. Use different global layers when cross-family ordering must be explicit; per-family `OrderInLayer` remains stable inside a family.
