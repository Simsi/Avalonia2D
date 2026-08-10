# Stage 11.8.1 control/debug pass

Date: 2026-08-10  
Package: `0.1.0-alpha.11.8.1`  
Scope: corrective audit of the implemented Stage 11.1–11.8 roadmap before Stage 11.9 API freeze.

## Result

All eight planned source stages remain present and connected through the canonical engine path. The control pass did not find a reason to revert any Stage 11 architecture. It did find correctness, lifecycle, residency and diagnostic defects that could invalidate stress conclusions; those defects are fixed in this checkpoint.

This result is a **source/static checkpoint**, not a hardware-performance certification. The packaging environment has Node but no executable .NET SDK/Roslyn, GLSL driver compiler or physical OpenGL/WebGL2 adapter. Package-feed DNS is unavailable in the container, so the SDK could not be installed for this pass. Managed compile/xUnit and real Windows/OpenGL + Browser/WebGL2 execution remain mandatory external gates.

## Roadmap completeness review

1. **11.1 Performance Observatory + Showcase — source complete.** Causal OFF/ON capture exists. This pass makes the causal buckets non-overlapping: simulation excludes both publication and the separately measured visual-animation event service, and JSONL export now tolerates unavailable GPU timestamps exactly like the diagnostic bundle.
2. **11.2 GPU-first Animation 4.0 — source complete after corrections.** Canonical visual clips remain GPU sampled with retained playback state. This pass fixes state high-water/reuse/recovery behavior and multi-loop event servicing; none of these changes introduce CPU visual sampling.
3. **11.3 Sprite/Unified Renderer 4.0 — source complete.** Direct prepared layer spans, run recording, compiled draw signatures and fragmentation telemetry remain intact.
4. **11.4 Visibility/Culling 4.0 — source complete.** Exact retained chunk aggregate trees and view-version separation remain intact; no grow-only bounds path was reintroduced.
5. **11.5 RHI 4.0 — source complete.** Lock-free recording metadata, O(1) reference marking and atomic bulk sparse uploads remain canonical.
6. **11.6 OpenGL/WebGL2 Executor 4.0 — source complete.** Indexed executor state and WebGL ABI v6 exact retained command replay remain canonical; no WebGL1/software path exists.
7. **11.7 GPU Resource/Material/Texture Architecture 6.0 — source complete after corrections.** Physical atlas admission is exact near `MaximumPages`; runtime budget reductions cannot silently undercut live physical residency; material lifetime is hardened.
8. **11.8 Subsystem convergence — source complete with stronger acceptance coverage.** Vector/Lighting/RenderGraph changes remain; Shape/Text/Tilemap/GPU Particles are now explicitly protected by the highest successor gate rather than being documented only as inherited retained paths.

## Defects fixed

### Exact atlas admission near logical capacity

`TextureAtlas2D.EstimateAdditionalResidentBytesForRegion` previously used `DetermineNewPoolLayerCount()` directly. The actual allocator additionally truncates a new pool to the remaining `MaximumPages`. Near logical capacity, admission could therefore estimate many layers while allocation would create only one, causing unnecessary LRU eviction or `TextureResidencyBudgetException2D`.

The estimator now computes represented physical layers and applies the same remaining-page cap as `AcquireArrayLayer`. A regression uses `MaximumPages=3` and a two-layer pool to prove the third page costs exactly one physical layer.

### GPU visual-animation state lifetime

Released tail state slots now collapse `ActiveStateHighWater`. When backing arrays become at least 4× sparse, CPU state storage shrinks with hysteresis. Dirty-list tail entries are removed before resize.

The registry now recycles the lowest free state id using a binary min-heap instead of LIFO reuse. A small population recreated after a large transient population therefore occupies compact low ids and does not recreate a tall state texture.

Context reconstruction marks only owned state records dirty. Holes below retained high-water are never sampled by live sprites and no longer consume recovery upload bandwidth; a recycled slot is fully overwritten before becoming visible.

### Multi-loop visual-animation events

`VisualAnimationPlayer2D` previously stored only modulo local event time. If event service was delayed by more than one loop, it could observe at most one wrap and silently lose events from additional loops.

Event tracking now keeps an unwrapped playback cursor. Loop occurrences are dispatched for every crossed cycle in global chronological order. Catch-up is bounded to 4096 crossed loops per service call so a long suspend cannot cause an unbounded callback storm. Play/seek/speed/stop mutations reset the cursor to the rebased local phase, and event-callback mutations are versioned so a callback that stops/seeks/restarts/destroys playback cannot be overwritten by the stale pre-callback cursor. When the first handler is attached (or tracking is re-enabled after all handlers were removed), the cursor is rebased to the current playback instant so events that occurred with no subscribers are never replayed retroactively. When a crossfade's secondary clip becomes authoritative, event accounting begins at that clip's authored `startTime` instead of replaying earlier events. Visual property sampling remains entirely GPU-side.

### Hard runtime texture-budget changes

`TextureAssetManager2D.GpuBudgetBytes` previously accepted a lower value even when current referenced physical residency already exceeded that value. That made the advertised hard budget false until some unrelated future trim, and possibly forever for live content.

Lowering the budget now first evicts zero-reference resident LRU assets. If referenced residency still exceeds the requested target, the old budget remains authoritative and `TextureResidencyBudgetException2D` is thrown. Asset atlases also receive a mutable **future-pool** byte cap: after a budget change, a later physical array allocation is resized to the new ceiling instead of retaining the pool width chosen under the old budget. Existing physical pools are never silently reallocated while live. An end-to-end regression covers 256 MiB → 32 MiB, rejection while referenced, eviction after release, and a subsequent one-layer 16 MiB pool under the reduced budget.

### GPU visual-animation resource replacement lifetime

Repeated clip recompiles/state-texture resizes can displace more than one texture before the renderer reaches its bind-group rebuild/release point. The GPU resource owner now queues every superseded handle instead of retaining only the most recent old clip/state texture. `Dispose()` and `ReleaseSupersededResources()` therefore destroy the complete displaced set. A regression performs multiple state texture resizes without an intermediate release and requires the RHI registry texture count to return to zero after disposal.

### Animation vertex-shader hot path

The canonical visual-animation shader no longer runs local-transform remapping for color/opacity/UV-only clips. Transform-bearing clips carry their sampled property mask through the pose, precompute pose/base `sin/cos` once per vertex, reuse those values for all required corner mappings, and compute the transformed origin only when pixel snapping actually needs it. Procedural motion similarly avoids maintaining an unused origin when pixel snap is disabled. This is a pure GPU hot-path reduction; retained playback state and CPU publication behavior are unchanged.

### Material binding teardown

A `MaterialBinding2D` lease may outlive `Material2D.Dispose()`. Late lease disposal now becomes a safe no-op after teardown rather than decrementing aggregate lease counters below zero.

`CreateBinding` holds `_bindingGate` through cache acquisition **and** `MaterialBinding2D` lease construction, and `Dispose` publishes `_disposed` while holding that same lifetime lock. A concurrent creator therefore linearizes entirely before disposal or observes disposal before any new parameter buffer/bind group/lease can escape. `AcquireBinding` retains a defensive in-lock disposed recheck.

### Causal observatory attribution

`PerformanceScenarioSummary2D.SimulationAverageMilliseconds` used the whole `Engine2D.Step` time even though publication had a separate bucket. Publication-heavy animation regressions could therefore appear simultaneously in both `SimulationRatio` and `PublicationRatio`.

Simulation now means `Step.TotalMilliseconds - Step.PublicationMilliseconds - Step.VisualAnimationEventMilliseconds` (clamped at zero). Publication and visual-animation event service remain independently reported. JSONL export also enables named floating-point literals so an unavailable GPU timestamp (`NaN`) cannot make diagnostic logging throw while the bundle exporter succeeds.

## Stage 11.8 convergence guard

The highest gate explicitly verifies the following inherited paths:

- Shape retained publication and `WriteBufferRanges` sparse instance upload;
- Text content mutation rebuilding only the changed retained block plus bulk dirty-range upload;
- Tilemap tile-definition mutation rebuilding only chunks that use the changed tile id, with resident-count/byte budgets retained;
- GPU particles using transform feedback inside the physical GPU pass with GPU visibility culling and no CPU particle simulation fallback;
- Vector flatten caching/O(1) subpath bookkeeping, dense lighting submission and targeted RenderGraph cache trimming from Stage 11.8.

## Validation commands

Highest source gate:

```bash
node eng/validate-stage118-control.mjs
```

It invokes `validate-stage117118.mjs`, which invokes the complete historical successor cascade. The control gate also runs current source/API/WebGL contracts and verifies that SDK 8.0.100 remains the declared baseline while `global.json` uses `rollForward: major` for developer-machine compatibility. CI still installs SDK 8.0.100 exactly rather than a floating 8.0.x toolchain.

Mandatory external managed/runtime gates:

```bash
dotnet test tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj -c Release
dotnet build Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj -c Release
```

Then run the Animation OFF/ON matrix on Windows/OpenGL and Browser/WebGL2, atlas/material/lighting churn, context loss/restore, and collect `logs/avalonia2d-stage11.jsonl` plus the diagnostic bundle.

## Next

Stage 11.9 remains next. Do not add compatibility facades for defects fixed here and do not freeze the external API until this checkpoint passes the managed and hardware gates above.

## Managed compilation buildfix #2

Windows/Visual Studio exposed two errors that token-based source validation could not detect. `SpriteVisualMotion2D` attempted a nonexistent `Vector4(Vector2, Vector2)` constructor; the profile is now explicitly packed as four floats. `MaterialBinding2D.Apply` attempted `ArgumentNullException.ThrowIfNull(pass)` on the stack-only `RhiRenderPassEncoder2D` ref struct; the meaningless/illegal boxing null check was removed. The highest source gate now has explicit regressions for both cases.
