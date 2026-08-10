# Scene and world contract

## Handles and lifetime

`NodeHandle2D` is valid only for the `World2D` whose `WorldId` it contains and only while its generation matches the active or reserved slot. Native GPU ids and dense runtime indices are never public asset identities.

Destroying a node recursively destroys its descendants and increments every released slot generation. The root is permanent and cannot be destroyed or reparented.

## Ownership

The thread that constructs a world initially owns direct mutation. It may call `ReleaseOwnership` only after pending commands are drained. Another thread may then call `ClaimOwnership`. A non-owner must use `EnqueueCreateNode`, `EnqueueDestroyNode`, `EnqueueSetTransform`, `EnqueueSetParent`, `EnqueueSetEnabled` or `EnqueueSetName`.

`Scene2D.Step` flushes commands before `FixedUpdating`. Commands submitted during that event are intentionally deferred to the next step.

## Hierarchy and transforms

`Transform2D` contains position, rotation in radians, scale and a local-space pivot. Its local matrix is:

```text
translate(-pivot) × scale × rotate × translate(position)
```

A child world matrix is `local × parentWorld` under `System.Numerics` row-vector semantics. Local and parent-world versions prevent unchanged matrix recomputation.

## Change journal

Each accepted structural or property mutation appends a monotonically versioned `WorldChange2D`. The journal has bounded capacity. `ReadAfter` reports `HasGap=true` when a consumer requests history older than the retained window; consumers must rebuild from a snapshot in that case.

## Snapshot leases

World snapshots contain compact active-node records plus an internal slot→compact-index lookup. Compact record order is not a public ordering contract because destroy uses swap-remove. Publication uses exactly three retained buffers. Bootstrap initializes all three once; later publications apply only changed slot patches. A leased buffer is never mutated and instead receives deduplicated pending patches to apply when writable. If all non-current buffers are leased, publication returns `false` and logs a warning rather than blocking or mutating data visible to a reader.

A lease is a value type backed by a pooled generation-checked lease ticket. Copies share the same ticket; the first disposal releases the reader and later disposals are no-ops. Access through any copy after release fails fast. Do not retain leases across long-running work.

## Scene coherence

`SceneSnapshotLease2D` couples the latest world publication with camera, input and fixed-step number under one scene lock. Render code may read but never mutate it.

## Camera coordinates

`CameraSnapshot2D.CreateView(logicalViewportSize, deviceScale)` produces:

- world ↔ logical-point matrices;
- world ↔ physical-pixel matrices;
- logical and pixel content rectangles;
- virtual-resolution scaling according to Stretch, Fit, Fill or PixelPerfect.

`PixelSnapping` rounds camera translation in physical-pixel space before inverse matrices are built. All transforms are checked for invertibility. Invalid, zero or non-finite viewport/zoom values fail fast.
