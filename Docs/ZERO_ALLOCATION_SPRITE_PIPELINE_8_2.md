# Stage 8.2 — Zero-allocation Sprite Pipeline 3.0

Engine version: `0.1.0-alpha.8.2`  
Avalonia: exactly `11.2.5`

## Goal

Stage 8.1 removed the catastrophic `skipped publication -> FullRebuild(100k)` feedback loop. The next CPU cost was still unnecessary: after the planner had already identified K changed visible sprites, retained GPU storage scanned the version of every visible instance to rediscover the same K changes. The spatial index also represented each occupied grid cell as a managed object inside `Dictionary<long, Cell>`, which made legitimate rebuilds and long-running movement workloads allocation-sensitive.

Stage 8.2 changes the steady transform/color/UV sprite path to a direct data flow:

`simulation mutations -> coalesced sprite journal -> K planner cache updates -> K visible output patch indices -> K-sized frame-mirror dirty set -> merged GPU upload ranges`

There is no per-visible-instance version comparison in that path.

## 1. Direct retained GPU patches

`SpriteRenderPlan2D` no longer carries `InstanceVersions`. Instead it carries:

- `PatchIndices` + `PatchCount`: exact indices in the retained visible-instance array whose GPU bytes changed;
- `PlanVersion`: any logical view-plan revision;
- `StructureVersion`: only changes when the retained visible layout/order is rebuilt.

`SpriteRenderPlanner2D.TryPatchView` updates `view.Instances[output]` only when the change mask affects instance bytes and appends that exact `output` index. Texture-only strict-order changes update texture/sampling state without falsely uploading unchanged instance data. Material changes remain instance patches because cutout alpha cutoff is encoded in `SpriteGpuInstance2D`.

A structural event—visible-set entry/exit, ordering change, camera/view rebuild, reorderable material/texture regrouping, bootstrap or a full planner rebuild—increments `StructureVersion`.

## 2. Frame-in-flight mirror fan-out

The renderer uses multiple retained GPU segments so the CPU never overwrites a segment still owned by an in-flight frame. A patch therefore cannot be applied only to the current frame slot: every valid mirror that has not yet consumed the new plan must eventually receive it.

`RetainedSpriteInstanceBuffer2D` now maintains per `(view, frame-slot)` mirror state:

- last consumed `PlanVersion`;
- last consumed `StructureVersion`;
- a reusable dirty-index array;
- a reusable duplicate mark array.

When a new non-structural plan arrives, its K patch indices are broadcast to all compatible valid mirrors. A mirror used three frames later therefore contains the union of every patch it missed. When that mirror becomes current, only its K dirty indices are sorted and merged into upload ranges. There is no loop over all visible instances.

When `StructureVersion` changes, every mirror for that view is invalidated. Each frame slot receives one full upload when next used. This is required for correctness even if the visible instance count did not change: a reorder can change every output byte while keeping the count identical.

## 3. Data-oriented spatial grid

The old grid used `Dictionary<long, Cell>` and allocated one managed `Cell` object per occupied coordinate. A 100k sprite rebuild could therefore recreate roughly the same tens-of-KiB allocation signature observed in the original Windows capture.

Stage 8.2 replaces both fine and coarse grids with `CellTable`:

- power-of-two open-addressed arrays for key/head/count/occupied state;
- intrusive struct memberships in one reusable slab;
- backward-shift deletion, so no tombstone array or periodic tombstone rebuild is needed;
- capacity is retained by `Clear()`;
- large sprites continue to use the compact large-object tier.

Memberships store the cell key rather than a hash bucket index. This is important: open-addressed grow/deletion may move buckets, while membership links remain valid and resolve the current bucket by key on removal.

### Same-cell movement fast path

A transform update no longer automatically unlinks and re-adds a sprite. If the new bounds stay in the same selected tier and cover the same grid-cell range, only `_bounds[slot]` changes. This is the common case for small animated motion inside a 64 px fine cell and removes avoidable hash/membership churn.

## 4. `SpriteMutationWriter2D`

The ergonomic `Sprite2D` façade and ordinary `SpriteStore2D.Set*` methods remain available. Simulation hot loops now have an explicit stack-only API:

```csharp
using var mutations = sprites.BeginMutationBatch();
for (var i = 0; i < dirtyCount; i++)
{
    mutations.SetTransform(handles[i], positions[i], sizes[i], rotations[i], pivots[i]);
    mutations.SetTint(handles[i], tints[i]);
}
```

The writer mutates the same dense SoA arrays as the normal store API, but it records the first occurrence of each sprite slot in reusable scratch storage and ORs subsequent `SpriteChangeKind2D` masks into that entry. `Dispose()` commits one `Touch`/journal record per unique sprite.

This avoids journal amplification such as:

`SetPosition + SetTint + SetOpacity` -> three records

and replaces it with:

`one slot -> Transform | Color | Visibility` -> one record.

A writer is owner-thread-only and cannot be nested. Publishing, flushing commands, releasing store ownership or calling direct mutating setters while it is alive fails fast. This prevents an immutable snapshot from observing an uncommitted batch.

`SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D>)` is implemented on the same coalescing path, including duplicate handles.

## 5. Complexity target

For a stationary camera and a non-structural sprite workload, the intended CPU complexity after capacity warm-up is approximately:

- mutation writer: `O(K)` unique dirty sprites;
- publication/change aggregation: `O(R)` incoming journal records, coalesced to K slots;
- planner cache/spatial update: `O(K)` plus actual changed grid memberships;
- retained patch propagation: `O(K * framesInFlight)` with a small fixed frame count;
- dirty range creation: `O(K log K)` for the current mirror;
- GPU upload bytes: proportional to merged dirty ranges, not all visible instances.

The previous retained `O(N visible)` version scan is gone.

Camera motion, visible-set structure changes and explicit ordering changes can still trigger a full visible-plan rebuild. Those are deliberate Stage 8.4 targets, not hidden CPU fallbacks.

## 6. Allocation contract

After arrays/hash tables have reached required capacity, the Stage 8.2 sprite-specific hot structures are intended to allocate zero managed memory during steady mutation/spatial work:

- mutation batch scratch is reused;
- spatial cell tables and memberships are reused;
- no per-cell reference objects exist;
- retained dirty arrays/flags/ranges are reused.

The full frame is not yet claimed allocation-free because the current RHI registry/change transport still has Stage 8.3 work (typed journal, boxing/LINQ/materialization and streaming-copy cleanup). Stage 8.2 deliberately does not hide those allocations with pooling/fallback wrappers that would preserve a bad RHI contract.

## 7. Regression coverage

`Stage82ZeroAllocationSpritePipelineTests` covers:

- accumulating direct patches across three frame-in-flight mirrors;
- structure-version invalidation with unchanged instance count;
- exact planner output indices for visible transform/color updates;
- one journal record per uniquely mutated sprite;
- duplicate-handle coalescing in `SetTransforms`;
- zero-allocation mutation writer after scratch warm-up;
- spatial `Clear` + repopulate reuse;
- allocation-free repeated spatial movement after warm-up.

The benchmark executable additionally contains:

- `RunSpriteMutationWriter`: 100k sprites / 1k dirty / 200 iterations;
- the Stage 8.1 rate-mismatch matrix, now using the mutation writer for producer updates.

## 8. Windows/Browser acceptance

Use the primary 100k stress scene with 1000 dirty sprites/step and animation enabled.

Required observations after bootstrap/warm-up:

1. `SpriteFullRebuild == false` while the camera and ordering remain unchanged.
2. Skipped simulation publications are allowed and must not change item 1.
3. `PatchedInstances` should track the changed visible sprites rather than total visible sprites.
4. `UploadedInstanceBytes` should scale with actual dirty visible ranges rather than the full retained visible set.
5. The former recurring spatial-cell allocation signature must not return. A one-time capacity growth is acceptable; repeated steady-frame cell allocations are not.
6. CPU time should be compared separately for snapshot apply, view planning and upload planning. Stage 8.2 specifically expects upload planning to stop scaling with total visible N for transform-only incremental frames.
7. Run 120/60, 120/30, 240/60 and 240/30 producer/render combinations on Windows; repeat as closely as cooperative browser scheduling permits.
8. No Canvas2D, WebGL1, software renderer or CPU raster fallback is acceptable.

## 9. Deliberately deferred to Stage 8.3

The RHI still has independent CPU costs identified in the audit: boxed/`object` change payloads, `ImmutableArray`/LINQ delta materialization, retained CPU copy behavior and render invalidation around resource writes. Those are the next stage. Do not compensate for them by reintroducing a CPU rendering fallback or by moving GPU work onto the simulation thread.
