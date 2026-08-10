# Stage 8.5.1 — debug/correctness audit after Stages 8.1–8.5

Engine version: `0.1.0-alpha.8.5.1`  
Avalonia: exactly `11.2.5`

## Scope

This pass cross-checks the implemented Stage 8.1–8.5 roadmap against the actual source paths rather than only the stage validators. The focus is correctness of the CPU-hot publication/retained paths, publication isolation, RHI borrowed-state lifetime, generational high-level bindings and simulation ownership transfer.

The audit preserves the product constraints: OpenGL + WebGL2 are the production raster paths, GPU features do not acquire CPU/software fallbacks, and breaking pre-1.0 fixes are preferred over compatibility shims.

## Roadmap cross-check

- **8.1 CPU hot-path recovery:** bounded sprite publication history, skipped-publication aggregation, true-gap rebuild only, independent camera/input/step publication, simulation/render rate controls and phase diagnostics are present. The debug pass found several secondary renderers that still read the mutable simulation camera directly; they now consume the published camera snapshot.
- **8.2 zero-allocation sprite pipeline:** explicit K-sized patch indices, frame-mirror dirty accumulation, flat spatial cells and `SpriteMutationWriter2D` remain intact. No O(visible-N) instance-version scan was reintroduced.
- **8.3 RHI streaming/registry:** typed ring journal, retained streaming mirrors, coalescing and frame write transactions remain intact. The debug pass fixed a lifetime race in the borrowed ring/mirror view and made validation + creation of dependent RHI resources atomic.
- **8.4 GPU-biased visibility/order:** camera-independent master instance order and retained render chunks remain active. The debug pass fixed a shared-master patch delivery bug that could leave the GPU instance mirror stale when a fresh view was the first view built after a K-sized mutation.
- **8.5 Public API 2.0:** `Engine2D`, generational entities, sparse/dense built-ins, bounded command queue, explicit writers, `EngineRenderer2D` and Avalonia binding remain the default API. The debug pass fixed generation-reuse cleanup and made ownership claim/release transitions transactional at the engine level.

## Correctness defects fixed

### 1. Published camera isolation was incomplete

`Scene2D` already published camera/input/step independently from world mutation, but Shape, Text, ClipMask, VectorMesh and GPU particles still had paths that captured `Scene2D.Camera` directly. A renderer could therefore observe camera state authored after the last fixed-step publication while world/sprite state still represented the previous publication.

Fix:

- added `Scene2D.CapturePublishedCamera()`;
- scene-bound Shape/Text/ClipMask/VectorMesh/Particle renderers consume only that snapshot;
- VectorMesh no longer listens to `FixedUpdated` and now invalidates on `CameraPublished`;
- GPU particles now invalidate on `CameraPublished`;
- the Stage 6.8 systems demo follows the same publication contract.

Regression: `PublishedCameraDoesNotExposeUnpublishedSimulationMutation`.

### 2. Scene-bound tilemaps kept a stale camera object and forced topology churn

The high-level renderer constructed tilemaps with the current `Camera2D` object and tracked primary-camera identity to recreate tilemap renderers. Replacing the primary camera therefore destroyed/recreated retained tilemap renderer resources, and a renderer tied to a camera object did not naturally follow later scene camera replacements.

Fix:

- added a `TilemapRenderer2D(Tilemap2D, Scene2D, ...)` path;
- scene-bound tilemaps consume `CapturePublishedCamera()` and `CameraPublished`;
- `EngineRenderer2D` no longer keys tilemap renderer topology to camera identity; only real tilemap component topology recreates renderer objects.

### 3. Delayed World2D destroy records could delete a reused entity generation

The Stage 8.5 sparse built-in registry was indexed by node slot but the destroy path did not require the stored generational handle to equal the destroy record. With Advanced interop, a slot could be destroyed and reused before the high-level registry consumed the old `NodeDestroyed` journal record. That delayed old-generation record could then remove components belonging to the replacement generation.

Fix:

- `RemoveAllForDestroyedNode` now requires `_nodes[slot] == node`;
- `IsCurrent` requires the same generational equality;
- `TrackNode` explicitly purges the stale stored generation before binding a reused slot.

Regression: `DelayedDestroyedGenerationCannotDeleteBindingsOfReusedWorldSlot`.

### 4. A fresh camera view could suppress a shared retained-master GPU patch

Stage 8.4 keeps one camera-independent retained master instance mirror shared by all views. Patch delivery was incorrectly gated by *view-local* structure validity. If the first `BuildView` after a K-sized master mutation was a fresh/invalid view, the global patch was suppressed. Later views then saw the master plan as already consumed and the retained GPU mirror could remain stale.

Fix: patch delivery is now gated only by `masterUpdated.PlanChanged && _master.PatchCount > 0`; local view cache validity no longer suppresses global retained-master changes.

Regression: `FreshViewCannotSuppressPatchForSharedRetainedMasterMirror`.

### 5. Borrowed RHI journal/mirror state could mutate while a backend consumed it

Stage 8.3 intentionally eliminated incremental-delta copies: the backend receives a borrowed ring view whose buffer/texture update records point into retained CPU mirrors. Previously the registry lock was released before backend delta application and command execution. A concurrent resource mutation could therefore modify the ring or byte mirror while OpenGL/WebGL2 was consuming it; the old post-submit serial comparison detected the race only after potentially corrupted input had already been used.

Fix:

- added allocation-free `RhiRegistrySubmissionLease2D`;
- OpenGL/WebGL2 hold the registry monitor for validation + delta capture + backend consumption;
- cross-thread mutation blocks until the lease ends;
- same-thread/re-entrant resource mutation fails explicitly instead of exploiting Monitor reentrancy and corrupting borrowed state;
- the old post-submit serial race check is removed.

Regressions: `SubmissionLeaseFreezesBorrowedRegistryStateUntilBackendConsumptionEnds` and `SubmissionLeaseRejectsReentrantMutationOnTheSubmissionThread`.

### 6. RHI dependent-resource validation and creation were not atomic

`CreateRenderPipeline`, `CreateBindGroup` and `CreateRenderTarget` validated referenced handles under `_gate`, released the lock, then called the generic create path. A concurrent destroy could invalidate a dependency in that gap and allow creation of a retained descriptor that referenced a stale resource.

Fix: validation and `CreateLocked` now execute in the same registry critical section; `Changed` is still raised only after leaving the lock.

### 7. `ReleaseSimulationOwnership` could leave a partially released engine

`Engine2D` exposes World/ComponentWorld/SpriteStore/Physics as one ownership unit, but release was previously sequential. A late precondition failure (notably an active sprite mutation writer or pending world commands) could leave some stores released and others still owned.

Fix: release is transactional with rollback and explicit critical logging if rollback itself cannot restore the unit.

Regression: `FailedOwnershipReleaseRollsBackTheWholeSimulationOwnershipUnit`.

### 8. Failed `ClaimSimulationOwnership` rollback silently swallowed errors

The old claim path claimed World first and used a best-effort rollback helper that swallowed release failures. World is also the store whose release can reject a non-empty command queue, which made it the worst first claim for a transaction.

Fix:

- preflight rejects stores owned by another thread;
- ComponentWorld/SpriteStore/Physics are claimed first and World last;
- only stores newly claimed by this attempt are rolled back;
- rollback failures are surfaced as `AggregateException`, never silently ignored;
- the final ownership unit is revalidated with `EnsureSimulationOwner()`.

Regression: `CompetingStoreClaimCannotLeaveHighLevelOwnershipPartiallyClaimed`.

### 9. Avalonia binding exposed renderer callbacks before ownership transfer was complete

`BindEngine` could previously overlap renderer/frame-source visibility and host callbacks with simulation ownership transfer. It also did not fail early if an existing frame source or already-running simulation host made binding ambiguous.

Fix:

- binding requires an empty `FrameSource` and stopped/non-live simulation host;
- the complete engine ownership unit is released before assigning the renderer as frame source or subscribing fixed-update callbacks;
- constructor failure removes partial subscriptions/resources and reclaims ownership when possible.

The constructor rollback was also hardened so a renderer-disposal or ownership-reclaim failure no
longer masks the original bind exception: every rollback failure is retained in an
`AggregateException` and emitted as a critical lifecycle diagnostic.

### 10. Sprite custom views could bypass camera publication and lose invalidation after primary-camera replacement

`SpriteRenderer2D` correctly used the immutable `SceneSnapshotLease2D.Camera` for the default view,
but custom `SpriteRenderView2D` instances always called `view.Camera.CaptureSnapshot()` directly.
When a custom view intentionally referenced `Scene2D.Camera`, this exposed unpublished simulation
camera mutations. The old subscription bookkeeping also inferred subscriptions from the *current*
primary-camera identity; after primary-camera replacement, a view retaining the old camera could
become an independent view without ever subscribing to that camera's `Changed` event.

Fix:

- `SceneSnapshotLease2D` now captures `CameraSource` identity under the same scene publication lock
  as the immutable camera snapshot;
- a custom view referencing that exact published primary camera consumes `sceneSnapshot.Camera`;
- actual custom-camera subscriptions are retained explicitly rather than reconstructed from the
  current primary-camera identity;
- the subscription set is reconciled only when primary-camera identity changes, so ordinary hot
  `CameraPublished` events do not allocate a temporary set.

Regression: `SpriteCustomViewTracksPublishedPrimaryCameraIdentityAcrossReplacement`.

### 11. Frame-transaction RHI notification suppression leaked across threads

Stage 8.3 suppresses `RhiResourceRegistry2D.Changed` for resource writes performed while the render
thread records a frame; those writes are already part of that frame and must not recursively request
another render. The suppression depth was global, however. A resource write from another thread
during the same interval was also suppressed even though that mutation was not guaranteed to be in
the active command stream. If frame recording then failed, the only invalidation for the foreign
mutation could be lost.

Fix: notification batching/suppression is now conditioned on the scope owner thread. A foreign
mutation still raises `Changed` immediately while owner-thread frame writes remain suppressed.

Regression: `FrameTransactionSuppressionDoesNotHideForeignThreadMutation`.

### 12. Several RHI range guards could be bypassed by signed integer overflow

Multiple portable RHI validation paths used the conventional `offset + size > capacity` form. With
an adversarial offset near `int.MaxValue`, the addition could wrap negative before the comparison,
allowing an invalid bind-group range, command-buffer slice or vertex attribute offset to reach a
backend. The same pattern existed in the OpenGL streaming defensive check and the dynamic ring.

Fix:

- range validation now validates positive size first and then uses subtraction-form bounds
  (`offset > capacity - size`), which cannot wrap for an already validated size;
- indexed draw arithmetic widens `firstIndex` to `long` before addition;
- the OpenGL upload guard validates both destination and retained-source ranges without signed
  addition overflow;
- the dynamic RHI ring uses the same subtraction form and checked cursor advancement.

Regressions: `VertexAttributeRangeValidationCannotBeBypassedByIntegerOverflow`,
`UniformBindingRangeValidationCannotBeBypassedByIntegerOverflow` and
`BufferSliceRangeValidationCannotBeBypassedByIntegerOverflow`.

### 13. EngineRenderer2D topology replacement and teardown were not strongly exception-safe

The high-level renderer disposed all existing tilemap renderers before constructing their
replacements. A construction failure therefore destroyed a known-good retained topology and forced
the next frame to rebuild it again. Constructor failure after Sprite/Shape/Text creation could also
leave already-created renderer state subscribed/alive, while `Dispose()` stopped at the first child
cleanup exception and skipped the remaining renderers.

Fix:

- tilemap replacements are fully constructed before the active array is swapped;
- failed replacement construction disposes only the partial replacement set and retains the old
  topology;
- constructor rollback unsubscribes and disposes every renderer that was successfully created;
- normal disposal attempts every child renderer and reports all cleanup failures as one
  `AggregateException`.

This is a cold lifecycle/topology fix and does not add work to the steady render hot path.

### 14. Binding disposal could strand Engine2D in released ownership after renderer cleanup failure

`EngineSurfaceBinding2D.Dispose()` previously called `Renderer.Dispose()` before reclaiming the
simulation ownership unit. If renderer cleanup threw, ownership reclamation was skipped, leaving
World/Components/Sprites/Physics at owner `0` even though the binding callbacks and frame source had
already been detached.

Fix: renderer cleanup and ownership reclamation are independent cleanup actions. Reclaim is always
attempted, all cleanup errors are accumulated, and failure is emitted as a critical lifecycle
diagnostic plus `AggregateException`.

## Performance invariants rechecked

The fixes do not reintroduce CPU fallbacks or the original O(100k) path:

- skipped sprite publications still aggregate through the bounded render journal;
- normal transform/color/UV changes remain K-sized planner + upload work;
- camera-only Stage 8.4 frames continue to use retained chunks and the shared GPU instance mirror;
- RHI incremental state is still borrowed/no-copy; the submission lease changes lifetime synchronization, not payload materialization;
- camera publication fixes remove fixed-step invalidations rather than adding them;
- custom-view primary-camera tracking performs no subscription-set allocation on ordinary camera
  publications; reconciliation is a cold primary-camera-replacement path;
- tilemap camera replacement no longer destroys retained renderers.
- owner-thread frame notification suppression still eliminates recursive render scheduling, while
  foreign resource writes keep their required invalidation;
- overflow-safe range validation changes only failure guards and adds no steady-frame allocation;
- strong renderer replacement/aggregate cleanup affects only constructor/topology/disposal paths.

## Validation performed in this packaging environment

Executed successfully:

```text
node eng/validate-stage85-debug.mjs
node eng/test-webgl-module.mjs
node --check eng/validate-stage85-debug.mjs
bash -n build.sh
```

The environment does **not** contain a .NET SDK, Roslyn/MSBuild, or a physical OpenGL/WebGL2 runtime. Therefore managed compilation, xUnit execution and real Windows/browser GPU runtime validation are mandatory external gates and are not claimed as completed here.

## External acceptance pass

Before Stage 8.6, run Release builds on Windows/OpenGL and Browser/WebGL2 and verify:

1. `dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release` passes.
2. Desktop and Browser demo projects build and start with Avalonia 11.2.5.
3. 100k/1k mutation showcase remains incremental: no repeated full sprite rebuild, no full visible-set upload caused by skipped simulation publications.
4. 120/240 Hz simulation versus 30/60 Hz rendering remains stable.
5. Camera pan/zoom performs retained chunk culling with zero sprite-instance upload after mirror warm-up.
6. Primary-camera replacement does not recreate tilemap renderers and all scene-bound renderers move on the same published camera state.
7. Context recreation/full RHI reconstruction remains correct on both backends.
8. Structured Desktop log remains `logs/avalonia2d-stage85.jsonl` for Stage 8.5 lineage; inspect `Performance.Frame`, `Engine.Threading`, `Engine.Avalonia`, RHI and fatal categories on any failure.

## Remaining roadmap boundary

No Stage 8.6–8.10 feature was falsely pulled into this debug pass. Global cross-renderer layers, full text shaping/vector stack/MSAA, Physics2D 2.0, massive-world feature expansion and production asset/editor hardening remain future roadmap work. This pass only corrects implementation defects and invariants in completed Stages 8.1–8.5.
