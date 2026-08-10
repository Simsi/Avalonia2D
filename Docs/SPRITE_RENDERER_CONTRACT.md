# Sprite Renderer 2.0 contract — Stage 6.4

## Public/data model

`Sprite2D` is the convenience façade; `SpriteStore2D` is the dense owner-thread structure-of-arrays path. Handles contain store identity, slot and generation and are never serialization ids.

Authored sprite state includes transform/pivot/UV/tint/opacity, layer/order, texture/sampling, flags, optional `NodeHandle2D`, explicit batch group/mode, `SpriteBlendMode2D`, compact `SpriteShaderVariant2D` and alpha cutoff. No per-sprite heap material object is required.

Mutable state is owner-thread only. Cross-thread producers use the command queue/bulk APIs. Rendering reads immutable snapshot publications.

## Ordering

Strict composition is exactly:

1. `Layer`;
2. `OrderInLayer`;
3. monotonic `StableSequence`.

Stage 6.4 implements this with stable reusable LSD radix passes; the planner render path contains no comparison `Array.Sort`/`IComparer` fallback.

Only `SpriteBatchMode2D.Reorderable` with a non-zero authored `BatchGroup` authorizes local reordering. Reorderable groups cannot cross layer/group boundaries. Their radix batch key includes texture identity, sampling, blend mode and shader variant, with stable sequence as the tie-breaker.

## GPU instance ABI

Each sprite uses one immutable unit quad and a 52-byte, 4-byte-packed instance:

| Offset | Type | Meaning |
|---:|---|---|
| 0 | `float3` | affine X row |
| 12 | `float3` | affine Y row |
| 24 | `float4` | UV rectangle |
| 40 | `ubyte4 normalized` | tint RGB + combined tint/opacity alpha |
| 44 | `uint` | sprite flags |
| 48 | `float` | cutout alpha threshold, zero for non-cutout modes |

Desktop OpenGL and Browser WebGL2 use this same ABI.

## Alpha/blend modes

Texture storage is premultiplied. `SpriteBlendMode2D` provides:

- `PremultipliedAlpha` (default);
- `Opaque`;
- `Cutout`;
- `Additive`;
- `Multiply`;
- `Screen`.

The normal fragment path multiplies premultiplied texture RGB by tint RGB and combined tint/opacity alpha exactly once. Cutout performs alpha testing; surviving premultiplied samples are converted back to straight RGB and written opaque because blending is disabled. `Opaque` assumes the authored source is actually opaque.

No straight-alpha or CPU compositor fallback exists.

## Shader variants/material key

`SpriteShaderVariant2D` is a byte-sized dense-store key carried through snapshots, retained cache, ordering, batch state and GPU pipeline selection. Stage 6.4 includes `Textured` and `Grayscale`. Future custom material infrastructure should extend this model with retained registry handles/variant ids rather than attach arbitrary objects to each sprite.

Pipelines are materialized for every supported blend mode × built-in shader variant × `Rgba8Unorm/Rgba8UnormSrgb` color target.

## Culling/spatial index

`SpriteSpatialIndex2D` has configurable fine/coarse grids plus a separate large-object tier. Grid membership uses pooled intrusive nodes. Moving/removing a sprite is O(number of memberships), not `List.IndexOf` within cells. Non-spatial mutations preserve membership if bounds are unchanged.

Very zoomed-out queries enumerate occupied cells rather than dense-scanning all sprite slots. Candidate de-duplication is visit-stamp based. The final exact bounds test remains in the planner.

## Retained planning/uploads

Sprite and world changes are consumed incrementally. Node-attached sprites are reached through reverse node→sprite dependencies. Stable camera/view publications patch retained instances where visibility/order/batch membership permits; structural changes rebuild only the affected compact view plan.

The retained GPU instance buffer merges dirty ranges per frame-in-flight segment. Statistics expose patched instances, spatial candidates/tier occupancy, upload ranges/bytes, blend/shader/pipeline transitions and planning phase timing.

## Backend boundary

`SpriteRenderer2D` records only RHI commands. It performs no direct OpenGL, JavaScript, Canvas2D or software raster calls. OpenGL/WebGL2 receive identical pipeline/resource semantics, including linear/sRGB target format.
