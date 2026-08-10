# Stage 9.6 — Massive Worlds, Tilemaps, Spatial Queries & Picking

Platform baseline is unchanged: .NET 8 / SDK 8.0.100 / Avalonia 11.2.5.

## Projection and large coordinates

- `TilemapProjection2D` is the single affine projection layer for Orthogonal and IsometricDiamond maps.
- CPU coordinate conversion keeps the absolute tile origin as signed 64-bit integers and converts only the relative offset through double precision. Render vertices remain small rebased floats.
- `TilemapLargeWorldController2D` shifts the tile render origin in aligned chunks and returns the local-world delta that the application should apply atomically to other local objects/cameras. It does not mutate unrelated transforms behind the caller's back.
- Queries and visibility use the same projection definitions as rendering, avoiding disagreement between picking/culling/drawing.

## Tilemap queries and streaming

- Point/area picking, UV lookup, visibility ranges and streaming chunk range selection support both orthogonal and diamond-isometric projection.
- Tile raycast transforms the ray once into tile-coordinate space and performs DDA there; it does not scan the tilemap and does not collapse large `long` origins into an absolute float.
- Existing sparse retained chunks, async `ITileChunkProvider2D` paging and resident chunk budgets remain the canonical streaming system.

## Tiled JSON

- `TiledJsonTilemapImporter2D` supports orthogonal/isometric maps, finite or infinite chunk layers, JSON arrays and base64 encoded layer payloads.
- Runtime decompression supports zlib and gzip with bounded expected output size. Tiled flip flags are decoded.
- zstd is deliberately not hidden behind a native/browser fallback; use an offline importer/plugin if zstd payloads are required.

## Shared spatial query / picking substrate

- `DynamicAabbTree2D<T>` is a flat-array, generational dynamic fat-AABB tree with insert/remove/update, point/area query and raycast. It uses pooled traversal scratch rather than object-per-node containers.
- `RenderPickingIndex2D<T>` layers render-order metadata over the tree and resolves topmost candidates by global layer, `OrderInLayer` and stable sequence. The caller may apply precise alpha/path tests only to returned K candidates.
- Generation handles reject stale spatial proxies after remove/reuse.

## Acceptance focus

Windows and Browser tests should cover: very large positive/negative tile origins, repeated origin rebases, orthogonal/isometric picking parity, infinite chunk paging, zlib/gzip imports, context restore, and overlapping picking order. Rendering remains OpenGL/WebGL2-only.

## Numeric safety

- Absolute tile coordinates remain signed 64-bit integers. Origin deltas use checked arithmetic; an impossible `long` delta fails before mutating the active render origin.
- GPU-facing local positions must remain finite `float` values. Projection throws with an explicit rebase requirement instead of emitting Infinity/NaN.
- Tile DDA transforms the normalized world direction directly into tile-coordinate velocity and stops at signed-64-bit coordinate boundaries, preventing cancellation and wraparound.
