# Texture atlas contract — Stage 5

## Purpose

`TextureAtlas2D` is the only Stage 5 path for grouping many sprite images into a small number of GPU textures. It sits above `SpriteTextureRegistry2D` and below `SpriteStore2D`/`SpriteRenderer2D`. It does not reorder sprites, own scene objects, expose native GL identifiers, or provide a CPU rendering fallback.

## Public model

- `AtlasRegionHandle2D` contains atlas identity, slot index and generation. Stale, removed and foreign handles fail immediately.
- `AtlasRegionInfo2D` resolves a handle to page texture, allocation/content rectangles, UV rectangle and sampler policy.
- `TextureAtlas2D` owns fixed-size GPU pages and generation-safe regions.
- `TextureAtlasBuilder2D` accumulates source assets and deterministically builds a sealed static atlas.
- `AtlasManager2D` owns named static/dynamic atlases over one `SpriteTextureRegistry2D`.
- `WithAtlasRegion` and `SetAtlasRegion` bind page texture, UV and sampling policy to a sprite descriptor/store entry.

A sprite stores the resolved page texture and UV rectangle, not a native texture id and not an atlas allocator pointer. Live regions are never relocated. Static repacking happens only inside the builder before the atlas is returned and sealed.

## Page and packing rules

- Every atlas has one sampling mode, color-space policy, mip policy, page size and border policy.
- Nearest and linear content must use different atlases when their sampling policy differs.
- The deterministic allocator uses best-area-fit selection with guillotine splitting, contained-rectangle pruning and adjacent free-rectangle merging.
- A region allocation includes `PaddingPixels + ExtrusionPixels` on every side.
- Padding remains transparent. Extrusion copies the nearest source edge/corner texel.
- `UvInsetPixels` moves UVs inward from content edges; the portable range is 0 through 0.5 pixels.
- A page is destroyed when its last dynamic region is removed. The page index may later be reused, but no live region can reference the retired texture.
- Allocation failure never falls back to standalone textures. It throws `TextureAtlasCapacityException2D` with the exhausted page budget.

## Static and dynamic policies

Static atlas:

1. add source assets to `TextureAtlasBuilder2D`;
2. build with `BestAreaFitDescending` when page count matters;
3. receive stable region handles only after packing/upload;
4. atlas is sealed and rejects add/update/remove operations.

Dynamic atlas:

- regions can be added, updated in place and removed;
- updates must preserve the original width/height;
- freed rectangles are merged and reused;
- live regions are never moved during fragmentation recovery;
- no hidden repack can invalidate sprite UVs.

## Pixel and alpha contract

- Source pixels are RGBA8, either straight or already premultiplied.
- All sprite textures are premultiplied internally.
- Straight sRGB pixels are decoded to linear light, multiplied by alpha and encoded back through the retained lookup table before GPU upload.
- Atlas allocation buffers contain transparent padding and copied extrusion before premultiplication.
- Page format is `Rgba8Unorm` or `Rgba8UnormSrgb`; mixed color spaces require separate atlases.
- No image decoder or ICC/profile conversion is included in Stage 5. Importers must provide validated RGBA8 bytes and declare the color-space/alpha policy.

## Partial uploads and mipmaps

- Add/update/remove operations issue `WriteTextureRegion` only for the affected allocation rectangle.
- The RHI registry retains base pixels so OpenGL/WebGL2 context restoration reproduces partial updates.
- `TextureAtlasMipPolicy2D.Generate` creates multiple levels and marks the page dirty after base-level writes.
- `SpriteRenderer2D` records pending `GenerateMipmaps` commands before the render pass.
- A new graphics-context generation forces mip regeneration even when pixels have not changed.
- Mipmapped atlases require extrusion of at least `2^(MipLevels-1)` pixels and nonzero padding. This deliberately rejects unsafe configurations instead of allowing cross-region downsample bleed.

## Ordering and batching

The atlas does not modify authored render order. Stage 4 sorting remains `(Layer, OrderInLayer, StableSequence)`. Adjacent sprites batch only when page texture and sampler match. An atlas reduces texture transitions by making unrelated source images share a page; it never globally sorts transparent sprites by texture.

## Diagnostics

`TextureAtlasStatistics2D` reports page/region count, content and allocated pixels, capacity, cumulative uploaded bytes/operations and seal state. `TextureAtlasPageInfo2D` reports per-page active regions, free area, largest free rectangle and fragmentation.

Structured logs are emitted for page creation and retirement. Runtime failures remain fail-fast and should be captured from `logs/avalonia2d-stage70.jsonl`.

## Deferred work

Stage 6 owns retained instance placement, dirty-range instance uploads, culling, explicit reorderable groups, clip-state planning and broader render-target composition. Stage 5 does not claim those capabilities.
