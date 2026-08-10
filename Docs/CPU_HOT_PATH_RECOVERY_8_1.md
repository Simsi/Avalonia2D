# Stage 8.1 — CPU hot-path recovery and asynchronous publication correctness

## Problem proven by the Stage 7.0 runtime capture

The primary stress scene runs a 120 Hz fixed-step simulation and a nominal 60 FPS renderer. Stage 7.0 treated a sprite snapshot as incrementally consumable only when the renderer observed exactly publication `N + 1`. If the producer published `N + 2`, `N + 5` or more before the next rendered frame, `SpriteRenderPlanner2D` called `FullRebuild` for the entire sprite cache.

For the 100,000-sprite / 1,000-dirty workload this created a positive feedback loop:

`simulation outruns renderer -> skipped publication -> 100k planner/spatial rebuild -> visible structure invalidation -> full retained GPU upload -> longer CPU frame -> more skipped publications`.

The observed ~39 KiB recording allocation was also consistent with re-creating spatial-index cell objects during that full rebuild. The GPU itself was nearly idle; the bottleneck was CPU preparation.

## Correctness model introduced in 8.1

`SpriteSnapshotPublisher2D` now owns a bounded render-visible publication journal. Every successfully published incremental snapshot appends compact records:

- publication version;
- sprite slot;
- `SpriteChangeKind2D` bit mask.

The journal is separate from `SpriteSnapshotLease2D.DeltaSpan`. `DeltaSpan` remains the adjacent-publication delta needed by the snapshot buffer machinery and historical Stage 6.1 contract; rendering no longer assumes that the consumer sees every adjacent publication.

A renderer holding current immutable snapshot `Pcurrent` asks that lease for all render changes newer than its last applied publication `Papplied`. The publisher returns all journal records in `(Papplied, Pcurrent]`.

The planner then:

1. reads all records since its applied publication;
2. grows a retained scratch array only if the bounded read was truncated;
3. coalesces duplicate records by sprite slot using the existing stamp array;
4. ORs change masks for repeated changes to the same sprite;
5. reads only the final sprite value from the current immutable snapshot;
6. updates cache/spatial state once per unique changed sprite.

Therefore four simulation publications that all modify the same 1,000 sprites produce 4,000 journal records but only 1,000 final cache updates.

## When a full rebuild is still legal

A full planner rebuild is now restricted to real recovery cases:

- first planner bootstrap;
- publication version rewind/reset;
- a genuine render-journal history gap.

The journal has a finite capacity (262,144 records by default). When old records are overwritten, the publisher advances a publication floor. A consumer older than that floor receives `HasGap = true` and must bootstrap from the latest immutable snapshot. This is explicit recovery, not a hidden CPU fallback.

A snapshot publication that itself could not produce a complete incremental delta resets the render journal floor. That snapshot is a new reconstruction baseline.

## Render scheduling fix

`SpriteRenderer2D` no longer subscribes to `Scene2D.FixedUpdated`. Fixed simulation ticks are not render invalidations by themselves.

It now invalidates on:

- `SpriteStore2D.Published`;
- `World2D.Published` only when the immutable world publication version actually advances;
- `Scene2D.CameraPublished` only when the published scene camera version changes;
- custom render-view `Camera2D.Changed`;
- texture registry changes.

This prevents a 120/240 Hz fixed-step loop from unconditionally requesting 120/240 renders when actual render-visible state did not change.

## Scene publication fix

Scene camera/input/step state is published independently of whether `World2D` produced a new immutable world buffer. Camera-only changes are therefore visible to rendering without fabricating a world mutation.

`World2D.Published` is emitted only when its snapshot publication version advances. A no-op `PublishSnapshot()` remains successful but is not a render invalidation.

## Profiling added

The public frame/RHI statistics now expose:

- total frame CPU time;
- frame recording time;
- RHI submit time;
- registry delta capture;
- backend preparation/resource application;
- backend command execution / WebGL interop execution;
- GPU timer.

Sprite statistics additionally expose:

- snapshot apply;
- view planning;
- spatial query;
- strict ordering/reordering work;
- retained upload planning;
- raw sprite journal records;
- unique changed sprite slots;
- skipped sprite publications;
- history-gap flag;
- full-rebuild flag.

`SimulationHost2D` publishes the last fixed-step callback duration. `FrameProfileSample2D` can carry all of these values in `FrameCpuBreakdown2D` while preserving existing p50/p95/p99 aggregate frame budgets.

## Showcase and logging

The existing canonical Demo remains the common Desktop + Browser showcase rather than creating a second divergent demo application.

The first scene is now the Stage 8.1 CPU regression scene. The UI can select:

- simulation: 60 / 120 / 240 Hz;
- rendering: 30 / 60 / 120 FPS;
- 10k / 25k / 50k / 100k sprites;
- 0 / 100 / 1k / 5k / 10k dirty sprites per step.

Every 120 rendered frames the demo emits a structured `Performance.Frame` log entry with CPU/GPU phase timings, RHI upload bytes, recording allocation and sprite publication-journal diagnostics. Unexpected post-bootstrap history gaps/full rebuilds emit `Performance.Sprite` warnings. Existing JSONL/recent-log infrastructure can be copied from the UI for bug reports.

## Regression coverage

`Stage81CpuHotPathTests` covers producer/consumer publication gaps of 1, 2, 5, 12 and 120 skipped publications, change-mask preservation, camera-only scene publication and world-publication invalidation semantics.

The benchmark matrix explicitly covers:

- 120 Hz producer / 60 Hz renderer;
- 120 Hz producer / 30 Hz renderer;
- 240 Hz producer / 60 Hz renderer;
- 240 Hz producer / 30 Hz renderer.

The benchmark records full rebuild count, raw journal changes, coalesced sprite slots and average upload bytes.

## Acceptance criteria on real Windows / Browser

Use the first demo scene with 100,000 sprites and 1,000 dirty sprites/step.

After the first bootstrap frame:

- `SpriteFullRebuild` must remain `false` while publication history is available;
- skipped-publication count may be greater than zero and is expected when simulation is faster;
- raw journal records may scale with publications-per-render;
- unique changed slots should stay near the actual dirty set when the same sprites are repeatedly mutated;
- snapshot apply cost must scale with changed slots, not all 100,000 sprites;
- the old recurring ~39 KiB spatial-cell rebuild allocation signature must disappear;
- upload bytes must no longer become full-visible solely because a publication was skipped;
- no CPU raster, Canvas2D, WebGL1 or software rendering fallback is permitted.

## Deliberately deferred to Stage 8.2

Stage 8.1 removes the catastrophic skipped-publication full rebuild. It does not claim that the remaining sprite hot path is optimal.

Known next bottlenecks:

- `RetainedSpriteInstanceBuffer2D` still scans visible `InstanceVersions` to discover dirty positions when a plan version changes;
- `SpriteSpatialIndex2D` still uses dictionary/reference-cell storage that is not cache-optimal;
- camera movement can still rebuild/sort the visible set;
- first-time scratch growth may allocate before steady-state capacity is established.

Stage 8.2 must replace the first two with direct K-sized patch/range propagation and a data-oriented spatial index, targeting allocation-free steady frames.
