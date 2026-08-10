# Stage 8.3 — RHI Streaming/Registry 3.0 and render scheduling

Stage 8.3 attacks CPU overhead below the sprite planner. Stage 8.1 made skipped simulation publications replayable and Stage 8.2 made the sprite planner/upload planner proportional to the dirty set. The remaining path still converted those small retained patches into avoidable managed work inside the portable RHI: boxed change payloads, queue/LINQ/`ImmutableArray` delta materialization, temporary texture-region arrays, redundant OpenGL upload binds, and one render invalidation for every resource write performed while the current frame was already being recorded.

The graphics contract remains GPU-only. Desktop uses OpenGL; Browser uses WebGL2. No Canvas2D, WebGL1, software rasterizer, or CPU rendering substitute is introduced.

## 1. Typed bounded journal

`RhiResourceRegistry2D` now owns a fixed-capacity ring of `RhiRegistryChange2D` values (`MaximumJournalEntries = 8192`). A change carries typed inline fields for create, buffer-update, texture-update, or destroy data. The old generic `object Payload` path is gone, so `RhiBufferUpdate2D` and `RhiTextureUpdate2D` are not boxed for every streaming mutation.

The journal retains serial ordering and has an explicit history floor. A backend that falls behind the retained window receives a dependency-ordered full snapshot. This is recovery, not a rendering fallback: the snapshot reconstructs the same GPU resources on the same GPU backend.

Consecutive writes to the same buffer are merged when their ranges overlap, touch, or are separated by at most 256 bytes. The merged range references the same retained buffer mirror, so including a small unchanged gap is correct and can be cheaper than another driver upload call. Consecutive compatible texture writes on the same subresource/x/width are merged vertically when they overlap or touch. Coalescing never crosses another resource mutation, preserving global serial order.

A coalesced tail remains replay-safe for a consumer that already consumed the previous tail serial: the replacement record receives the latest serial and contains the complete merged final byte range.

## 2. Borrowed incremental delta capture + reusable full-snapshot scratch

Backends own a persistent `RhiRegistryDeltaBuffer2D`, but normal incremental submissions do not copy journal records into it. `CaptureDelta` performs a binary search over monotonically ordered serials and returns an allocation-free `RhiRegistryChangeSequence2D`: a logical view over the relevant segment of the fixed ring, including segments that wrap across the physical end of the array. The old `Where(...).ToImmutableArray()` pipeline and the intermediate K-change struct copy are both gone.

The common no-change case returns an empty reusable view immediately. `RhiRegistryDeltaBuffer2D` is reserved for genuine full reconstruction snapshots, where dependency-ordered create records must be assembled and sorted. Its scratch array grows geometrically only when a new full-snapshot high-water resource count is observed.

The sequence indexer returns changes by `ref readonly`, and both GPU backends use indexed by-reference traversal so iterating K changes does not copy the large typed union value for each item.

The borrowed incremental ring view has the same submission lifetime contract as direct retained byte-array payloads: registry mutation may not race backend delta consumption. Both backends retain the serial race guard so misuse fails visibly rather than being hidden by cloning.

## 3. Retained state versus streaming transport

Buffers and updateable/sampleable textures retain one reconstructible CPU mirror because OpenGL/WebGL contexts can be lost and rebuilt. Stage 8.3 removes extra transient payload copies around that required mirror:

- buffer creation allocates the retained mirror once and copies initial bytes into it once;
- `WriteBuffer` mutates that mirror and journals only `(offset, source-array, source-offset, length)` metadata;
- `WriteTextureRegion` copies source rows directly into the retained texture mirror and journals its natural row stride;
- full snapshots reference retained state directly instead of cloning it;
- create/update journal records reference retained arrays rather than allocating per-mutation byte arrays.

Concurrent resource mutation during backend submission remains invalid. Both GPU backends keep the existing serial race guard and fail fast if the registry changes between delta capture and submission completion. This invariant is what makes direct retained-mirror references safe without snapshot cloning.

## 4. OpenGL streaming path

The OpenGL backend keeps one reusable RHI full-snapshot scratch buffer. Normal incremental changes are traversed directly through the registry ring view; buffer and texture payload bytes are consumed directly from their retained mirrors.

Within one registry-delta application, upload buffer/texture bindings are cached instead of binding and unbinding around every update. They are reset once before render-command execution, so resource-upload state cannot leak into the command stream.

Texture subregions use `GL_UNPACK_ROW_LENGTH` when the retained mirror's row pitch is wider than the dirty rectangle. The driver reads the dirty rows directly from the retained texture array; no temporary tightly packed managed array is created. `GL_UNPACK_ROW_LENGTH` is reset after a strided upload.

## 5. WebGL2 streaming path

The managed WebGL2 backend also keeps one `RhiRegistryDeltaBuffer2D` for full reconstruction only. Normal incremental changes are traversed directly through the registry ring view. `WebGlRhiPacketWriter2D` already retained a geometrically growing packet byte array; Stage 8.3 feeds typed changes into it directly.

A strided texture update is copied row-by-row from the retained texture mirror into that persistent packet array. This is the one necessary managed packing pass for the current binary ABI because the JavaScript executor consumes tightly packed update bytes. No intermediate tight `byte[]` is allocated. The on-wire packet remains ABI version 3.

The .NET-to-JavaScript runtime boundary may still copy the packet according to runtime marshaling semantics; Stage 8.3 does not pretend that copy can be removed without changing the interop transport itself.

## 6. Render scheduling transaction

`RenderSurface2D.RecordFrame` opens an internal resource-update transaction while its `IRhiFrameSource2D` records commands. Resource writes made for that exact frame are consumed by the same following GPU submission, so they no longer emit `RenderSurface2D.Changed` and recursively request another frame per `WriteBuffer`/`WriteTextureRegion` call.

External resource updates retain invalidation semantics. For callers that intentionally make many external resource changes, `RhiResourceRegistry2D.BeginUpdateBatch()` is a public stack-only scope that collapses their `Changed` notifications to one event. It does not hide journal changes.

Notification decisions are made while the registry lock is already held, removing the previous second monitor enter/exit from every hot buffer/texture mutation.

## 7. Diagnostics

`RhiResourceRegistrySnapshot2D` exposes journal entry count, raw mutation count, coalesced mutation count, and emitted change-notification count. The Stage 8.3 Desktop/Browser showcase keeps the existing RHI timing split (`registry delta / backend prepare / backend execute`) and logs the cumulative journal/coalescing/notification counters every 120 rendered frames together with per-frame RHI change count and uploaded KiB.

Desktop structured log path: `logs/avalonia2d-stage83.jsonl`.

The existing frame profiler remains bounded and the diagnostics instrumentation intentionally avoids scanning the resource registry every rendered frame; the more expensive registry snapshot is sampled only by the periodic log path or feature-specific diagnostics.

## 8. Complexity target

After warm-up, the intended incremental RHI cost is approximately:

- resource mutation: O(bytes actually copied into retained state) plus O(1) journal append/coalescing;
- delta lookup/capture: O(log J), where J is retained journal entries; incremental capture returns a ring view without copying K change structs;
- backend change traversal: O(K), where K is logical changes newer than the backend serial;
- OpenGL buffer upload: O(K upload calls + uploaded bytes), with upload binds cached across the delta;
- WebGL packet preparation: O(command bytes + changed resource bytes), into persistent high-water storage;
- render scheduling: O(1) notification state per resource write, with current-frame writes producing no redundant render requests.

A genuine history overflow intentionally degrades to a full GPU-resource reconstruction. It must be observable as a full delta snapshot rather than silently executing an unrelated CPU renderer.

## 9. Regression coverage

`Stage83RhiStreamingRegistryTests` covers adjacent buffer coalescing, replay safety after a consumer advances, mutation-order boundaries, strided texture updates referencing the retained mirror, clone-free full snapshots, allocation-free steady incremental capture, wrapped-ring traversal without a K-record copy, public notification batching, current-frame invalidation suppression, and bounded-history recovery.

`RunRhiStreamingRegistry` benchmarks repeated adjacent dynamic-buffer writes and incremental delta capture. The benchmark expects each 32-write group to collapse to one logical RHI update; normal incremental capture borrows the ring and therefore does not depend on scratch capacity.

`eng/validate-stage83.mjs` chains the complete retained validation cascade and rejects reintroduction of the generic payload/queue/immutable-delta/temporary-tight-texture paths.

## 10. Runtime acceptance

The delivery environment used to package this stage has Node.js but no .NET SDK and no physical OpenGL/WebGL2 context. Static/source/WebGL2 contract validation can be run here, but managed compilation, xUnit execution, and GPU timings cannot be truthfully claimed from this environment.

On Windows and Browser, verify after warm-up that:

1. the 100k/1k sprite stress scene still reports no non-bootstrap sprite full rebuild when simulation outruns rendering;
2. `RHI changes` tracks actual coalesced resource mutations rather than the raw number of writes;
3. `RHI Δ/prep/exec` remains stable and record allocations remain near zero on steady frames;
4. camera/animation frames do not self-schedule additional frames merely because the renderer updated dynamic buffers;
5. texture hot reload/subregion updates remain correct on both OpenGL and WebGL2;
6. context loss/recreation rebuilds retained resources correctly;
7. no CPU/software/Canvas2D/WebGL1 rendering fallback appears.

Stage 8.4 should build on this RHI baseline and target camera-motion visibility/order cost for 100k–1M logical sprites; it should not reopen the Stage 8.3 allocation/notification paths.
