# Stage 6.2 — Core/RHI and simulation hardening

Version: `0.1.0-alpha.6.2`.

This milestone implements roadmap points 1 and 2 after the Stage 6.1.1 audit. The product owner explicitly forbids the proposed Avalonia 12 migration, therefore all Avalonia packages remain pinned to `11.2.5` and Stage 6.2 validation fails if an Avalonia 12 package is introduced.

## RHI recording contract

`RhiCommandEncoder2D` is a reusable synchronous recorder. It owns geometrically growing command/reference arrays and is reset between frames. Warm-frame recording no longer allocates `List<RhiCommand2D>`, `HashSet<RhiResourceHandle2D>`, per-pass managed encoder objects or immutable command-array copies. `RhiCommand2D` is a typed value command; there is no `object Payload`, so value payloads are not boxed. `RhiRenderPassEncoder2D` is a stack-only `ref struct`.

`RhiCommandBuffer2D` is a non-owning view over the encoder's retained arrays. It must be submitted synchronously before that encoder is reset. Both production backends already execute/serialize the command buffer synchronously, so no backend queue may retain a command buffer beyond `Submit`.

`RenderSurface2D` owns one encoder and exposes `LastRecordingStatistics`. `ManagedAllocatedBytes` is measured around frame-source recording with `GC.GetAllocatedBytesForCurrentThread`; it intentionally includes allocations made by the frame source, not only the RHI itself. Array growth is allowed when a workload exceeds its prior high-water mark; a warmed stable workload should not grow command/reference storage.

The old dense `BuildLegacy` sprite-planner path has been removed. Tests now exercise the retained publication/planner path used by production.

## Simulation ownership contract

`SimulationHost2D.Automatic` resolves to:

- desktop/non-browser: one dedicated background simulation thread;
- browser: cooperative host-thread advancement.

The browser path does not silently start a worker. Explicit `DedicatedThread` on browser throws `PlatformNotSupportedException`.

The desktop worker has a bounded one-second shutdown. A blocked `FixedUpdate` subscriber cannot block the UI indefinitely; timeout is logged as a critical simulation fault. Simulation exceptions are captured in `SimulationHostSnapshot2D`, emitted through structured logging and surfaced through `SimulationHost2D.Faulted`.

`GpuSurfaceControl2D` no longer advances desktop simulation from its Avalonia `DispatcherTimer`. It calls `Advance()` only when `RequiresHostAdvance` is true. The UI timer now follows the requested render FPS instead of waking every 4 ms.

Mutable engine state remains single-owner. `World2D` and `SpriteStore2D` can release ownership before worker startup and claim it on the simulation worker. Cross-thread changes use command queues; high-volume transform animation can use `SpriteStore2D.SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D>)` on the owner thread.

## Incremental World2D contract

World transform propagation now keeps dirty world roots. Transform, parent, enabled and newly-created-node mutations mark the affected root. `UpdateWorldTransformsCore` traverses only those roots/subtrees instead of beginning at the world root every fixed step. Unrelated siblings retain their `WorldVersion`.

World snapshot publication remains immutable and triple-buffered, but changed frames no longer compact/copy every active node. After a one-time baseline, `World2D` publishes per-slot `WorldSnapshotPatch2D` upserts/removals. Each retained snapshot buffer has a slot→compact-index map. A buffer that is currently leased is never mutated; instead it accumulates a deduplicated pending patch per slot and catches up when it becomes writable. Publications are skipped when neither world changes nor dirty transforms exist. `World2D.LastPublicationStatistics` reports transform visits, patch count, full-vs-incremental mode and publication success.

`WorldSnapshotPublisher2D` also maintains a compact bounded render-change journal containing only `(publicationVersion, slot)`. A renderer that skips one or more simulation publications binary-searches this journal and reads only the changed slots between its last consumed publication and the immutable lease it acquired. It resolves each changed slot through the snapshot's O(1) slot→compact-index map. Therefore a normal K-node world change no longer causes an O(all world nodes) lookup scan in the renderer. The journal defaults to 131,072 retained slot changes and is configurable from `World2D`; if a consumer falls behind beyond retained history, the planner explicitly reports/uses a full immutable lookup rebuild for correctness rather than applying incomplete deltas.

`SpriteRenderPlanner2D` maintains a reverse dependency list from node slot to attached sprite slots. Changed world slots refresh only sprites attached to those node slots. Those sprites are merged with sprite-store deltas and can patch an existing visible view plan when membership/order is unchanged. A world publication change no longer forces a full sprite-cache rebuild. `SpriteRendererStatistics2D.WorldLookupSlots` and `WorldLookupFullScan` make the lookup cost visible in the demo/profilers.

## Demo / observability

Desktop and Browser use the same showcase project and now include four stress scenes:

1. retained dirty GPU ranges;
2. node-attached incremental world patches;
3. explicitly-authorized reorderable batching;
4. multiple cameras, hardware scissor and offscreen render target.

The diagnostics overlay reports backend CPU/GPU timing, RHI command/draw counts, recording allocation bytes/capacity, simulation mode/thread/step and fence state. Desktop structured logs are written to `logs/avalonia2d-stage62.jsonl`; browser logs remain available through the recent-log export/copy path.

## Validation

`eng/validate-stage62.mjs` runs all Stage 2–6.1 validators, then enforces Stage 6.2 contracts including the Avalonia 11.2.5 pin. `build.sh` / `build.ps1` invoke Stage 6.2 validation and, when .NET SDK is available, run xUnit plus Desktop and Browser builds. GitHub Actions mirrors those checks on .NET 8 and Node 22.
