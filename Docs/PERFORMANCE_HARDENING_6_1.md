# Stage 6.1 performance hardening contract


> Historical note: this document describes the Stage 6.1 48-byte instance ABI. Stage 6.4 extends `SpriteGpuInstance2D` to 52 bytes with alpha-cutoff material data; use `Docs/SPRITE_RENDERER_CONTRACT.md` for the current contract.
## Problem

The Stage 6 Windows run showed ~64.7 ms CPU versus ~2.7 ms GPU with only three draws. The matching benchmark was `sprite-plan-100000x100` at ~60.9 ms per plan. The bottleneck was CPU frame preparation, not GPU throughput.

## New invariants

### Publication

`SpriteStore2D.PublishSnapshot()` consumes the bounded typed change journal. A writable immutable publication buffer catches up from its own change version and patches only touched slots. A full compact rebuild is allowed only for first publication, journal gaps/truncation or an otherwise stale buffer that cannot be caught up safely. Leased buffers are never modified.

### Retained CPU representation

`SpriteRenderPlanner2D` owns a slot-indexed cache containing precomputed world transform, exact conservative world AABB, GPU instance, texture/filter state and stable order metadata. A sprite mutation updates only its cache entry and persistent spatial membership. World publication changes invalidate node-attached sprite transforms; unattached sprites remain retained.

### Spatial culling

Renderable ordinary sprites are indexed in a persistent uniform grid. Camera culling queries intersecting cells, deduplicates candidate slots with stamp arrays and exact-tests the cached AABB. The complete sprite store is not scanned for an ordinary static-camera frame.

### Draw order

Authored `(Layer, OrderInLayer, StableSequence)` rank is retained and rebuilt only when ordering changes. Visible candidates sort by integer retained rank. Texture/state sorting remains restricted to explicitly authorized `Reorderable` runs.

### Per-view retention

A view is keyed by sprite publication, world publication, camera version, cull bounds and default texture. Unchanged keys return the existing compact plan. Sequential non-structural dirty changes patch visible output slots in place. Membership/order changes rebuild only that view from spatial candidates.

### GPU retention

Frame/view GPU mirrors track 64-bit instance versions rather than comparing every 48-byte instance. Changed adjacent instances merge into upload ranges. Unchanged warmed frame slots issue no instance upload.

### RHI mutation journal

Buffer updates reference the registry-owned backing array plus offset/length; `WriteBuffer` no longer allocates a second payload clone for every update. Backends consume the referenced range before the registry advances mutation serial state.

## Demo controls

- Workload: 10k / 25k / 50k / 100k active sprites.
- Dirty per fixed step: 0 / 100 / 1k / 5k / 10k.
- Animation toggle.
- Scene modes: retained dirty ranges, explicitly reorderable groups, multiple cameras/offscreen target/scissor.
- Camera: WASD/arrows; middle/right drag; wheel cursor-anchored zoom; Home or Reset button.
- HUD: patched instances, spatial candidates, snapshot apply ms, view planning ms, upload planning ms, uploads, draws and backend CPU/GPU timings.

## Fail-fast policy

There is no CPU renderer fallback. Journal gaps, stale resource handles, concurrent renderer recording and unsafe publication states fail explicitly or force a defined full rebuild of retained CPU metadata; they do not silently switch rendering strategy.
