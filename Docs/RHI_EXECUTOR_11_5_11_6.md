# Stage 11.5 / 11.6 — RHI 4.0 and OpenGL/WebGL2 Executor 4.0

Checkpoint: **0.1.0-alpha.11.6**.

These stages target CPU cost below the retained Sprite/Unified renderer. They do not change the GPU-only raster contract: Desktop/OpenGL and Browser/WebGL2 remain mandatory and there is no Canvas2D/WebGL1/software fallback.

## Stage 11.5 — RHI 4.0

### Lock-free immutable recording view

`RhiResourceRegistry2D` now publishes immutable `ResourceEntry` slots into a geometrically growing recording table. Resource create/destroy remains serialized by the authoritative registry lock, but synchronous command recording uses `GetRecordingDescriptor` / `GetRecordingMetadata` through `Volatile` reads instead of taking `_gate` for every pipeline, buffer, bind-group or render-target lookup.

Render-pipeline creation compiles immutable recording metadata once:

- direct vertex-slot -> layout lookup for portable slot ranges;
- sorted binding-kind signatures for exact bind-group compatibility;
- precomputed vertex-step / instance-step presence.

`RhiCommandEncoder2D` retains this metadata while a pipeline is active. Draw-time validation therefore checks cached state/capacities instead of re-reading the registry and rescanning immutable layouts on every `Draw`/`DrawIndexed`. Validation has not been removed: stale/wrong-kind handles are rejected by the recording view, and submission remains authoritative for referenced-resource lifetime.

### O(1) resource-reference deduplication

The command encoder replaces the former linear scan of referenced handles with an epoch-mark table indexed by monotonically allocated RHI id. Rebinding different slices of the same buffer therefore remains O(1) and adds the resource to a command buffer once. The table is retained between frames and only grows at a new id high-water mark.

### Bulk sparse uploads

`RhiBufferUploadRange2D` and `RhiResourceRegistry2D.WriteBufferRanges(...)` allow many source/destination ranges for one dynamic buffer to be validated and journaled under one registry transaction. The method validates the complete range list before the first retained-byte/serial/journal mutation, so a malformed later range cannot partially commit a batch. Sprite, Shape, Text and Vector retained instance buffers use this path for multi-range sparse updates. Payload bytes still enter the reusable upload arena and preserve the existing staging/ACK/lifetime rules.

This deliberately does not merge distant ranges into one oversized transfer: the optimization removes K monitor/descriptor/notification transactions while keeping K-sized GPU upload payloads.

## Stage 11.6 — OpenGL/WebGL2 Executor 4.0

### Compiled VAO/pipeline execution state

OpenGL and WebGL2 now enable vertex attributes and set their invariant divisors once when a pipeline VAO is created. Changing an instance-buffer slice only reissues the pointer offset calls that are actually required by the portable WebGL2 contract. OpenGL additionally compiles vertex-format information into per-pipeline attribute plans, while both backends use direct indexed arrays for vertex slots and binding slots instead of per-command dictionary/map lookup. Before allocating those direct tables, pipeline creation validates vertex-buffer slots, vertex attribute locations and sampled-texture/uniform-buffer binding indices against the actual backend limits.

The portable RHI still requires `firstInstance == 0`: WebGL2 core has no universally portable base-instance draw. Consequently a genuinely different instance slice still requires vertex pointer offset updates; Stage 11.6 removes avoidable work around that requirement rather than depending on an extension.

### WebGL packet ABI v6: retained command streams

Packet ABI **v6** adds a command-cache slot after the submission fence and two flags:

- bit 3 (`8`) — reuse retained command stream;
- bit 4 (`16`) — define retained command stream.

The managed writer keeps eight high-water command-stream slots. It fingerprints a command buffer and then performs an exact transport-value comparison, so hash collision cannot cause incorrect reuse. On a cache miss it emits the ordinary command body and defines a slot. On an exact hit it emits the resource delta/header only; the command body contributes **zero bytes** to that submission.

The JavaScript executor captures the already-decoded primitive values on the defining submission and stores them as a `Float64Array`. A reuse packet executes the same command decoder against `CachedValueReader`, avoiding repeated `DataView` parsing as well as the managed command serialization/WASM transfer. Resource deltas are still applied before commands, so retained topology may safely reference resources whose contents changed.

Managed and JavaScript caches are reset after context restoration. A submission returning zero before confirmed JavaScript consumption also resets the managed cache. If the JS interop call throws while parsing/executing a definition, managed retained-command state is cleared, the pending delta scratch is released and the next submit is forced to a full registry snapshot. This restores one authoritative GPU state without a software/backend fallback.

This is an exact-topology cache, intentionally not a semantic approximation. High-churn command streams continue through the full packet path; there is no fallback renderer.

## Expected runtime signatures

After warm-up on a stable scene:

- `FrameRecordMilliseconds` should no longer scale with repeated registry monitor entries per draw;
- sparse multi-range instance updates should retain the same uploaded byte count while reducing registry transaction overhead;
- repeated OpenGL/WebGL2 sprite batches should not repeatedly call enable/divisor state for unchanged pipeline layouts;
- Browser `TransportBuildMilliseconds` and packet bytes should drop when one of the retained command streams recurs (commonly across frames-in-flight variants); `TransportCommandStreamReuseCount` identifies those cache-hit submissions directly;
- resource changes do not invalidate command topology by themselves; pipeline/resource lifetime changes are protected by RHI handles, submission validation and command-cache reset rules.

## Validation

Highest source gate:

```bash
node eng/validate-stage115116.mjs
```

The gate includes the historical successor cascade, public API inventory, JavaScript syntax/module execution, bulk-upload/RHI source contracts, direct backend tables, packet ABI v6 and retained-command-stream tests.

The packaging environment used to produce this checkpoint has no executable .NET SDK/Roslyn or physical GPU. `dotnet test`, Desktop/OpenGL execution, Browser/WebGL2 execution, driver GLSL compilation and measured CPU/GPU evidence remain mandatory external gates.
