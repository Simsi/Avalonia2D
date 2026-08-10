# Stage 9.1 + 9.2 — diagnostics/showcase and RHI residency 4.0

## Baseline

This stage intentionally keeps .NET 8 and Avalonia 11.2.5. The project owner explicitly rejected the migration proposed by the audit; `global.json` remains 8.0.100 and central Avalonia versions remain 11.2.5.

## Stage 9.1

`EngineDiagnostics2D` separates Production, Development and Profiling instrumentation. Production does not sample `GC.GetAllocatedBytesForCurrentThread()` for every recorded frame and does not request GPU timer queries. Profiling enables both. The demo explicitly runs Profiling so its HUD/logs remain useful during engine development.

The canonical showcase remains a single Desktop + Browser demo project because it already exercises all major systems. It now exposes 10k/100k/1M sprite profiles; the million-sprite population is not built at startup but is materialized on the simulation-owner thread only when selected. The existing GPU text/vector/clipping, tilemap/assets/picking, transform-feedback particles, lighting/post-FX and physics/component/serialization scenes remain the cross-platform acceptance surface.

Runtime diagnostics now distinguish logical GPU allocation from retained CPU mirrors and transient upload memory: retained CPU, bootstrap, pending journal upload, staging-page high-water, residency counts, context generation, registry serial and successful-submit ACK serial. Desktop emits JSONL to `logs/avalonia2d-stage92.jsonl`; the UI can copy a structured diagnostic bundle JSON.

## Stage 9.2 resource model

`RhiResourceResidency2D` makes source-of-truth semantics explicit:

- Retained: the registry owns authoritative reconstructible CPU bytes. Suitable for immutable/reconstructible data and resources whose current state must survive context reconstruction.
- Streaming: GPU content is updated through bounded staging uploads. The subsystem owning the resource is authoritative; the registry does not keep a full mirror after bootstrap ACK.
- GpuMutable: the GPU mutates state (for example transform feedback). A stale CPU image must never be treated as authoritative. Context recreation requires owner reset/reseed/republication.
- GpuOnly: no CPU payload exists; render targets and metadata-only GPU resources normally use this policy.
- Automatic: buffer/texture descriptors resolve to one of the above policies based on usage.

Dynamic/copy-destination buffers default to Streaming. Transform-feedback buffers default to GpuMutable. Ordinary non-render-target textures currently remain Retained; texture residency/import pipeline refinement is deliberately reserved for the later asset stage.

## Upload ownership and submission

The old `RhiRegistrySubmissionLease2D` kept the registry Monitor held while a backend consumed borrowed registry arrays. Stage 9.2 removes it. `CaptureSubmissionDelta` validates referenced handles and copies only typed change records into reusable backend scratch while retaining immutable `RhiUploadSlice2D` references. The registry lock is released before OpenGL/WebGL calls.

Upload bytes are copied once into reusable `RhiUploadArena2D` pages. A page can be reused only after every journal/bootstrap/backend reference to its slices is released. Backends call `AcknowledgeSubmission(endSerial)` only after successful consumption. ACK trims journal references and releases obsolete streaming bootstrap payloads through a creation-ordered pending-bootstrap queue rather than scanning every RHI resource. Backend delta scratch is released immediately after synchronous OpenGL upload/command execution or WebGL packet submission so large staging pages are available to the next frame.

The bounded journal may evict reconstructible Retained history, because a full retained snapshot is authoritative. It may never evict an unacknowledged Streaming/GpuMutable update. Capacity exhaustion fails before mutating resource state. A non-forced consumer history gap with unreconstructible non-retained state also fails explicitly instead of silently producing a corrupted full snapshot.

## Context restore

`RenderSurface2D` publishes context-generation changes before frame recording. A fresh OpenGL device forces its first registry submission to be a full reconstruction; WebGL context restore sets the same explicit full-snapshot requirement. Resource owners subscribed to `GpuStateInvalidated` republish their authoritative state. Retained sprite instance mirrors invalidate all frame states; text, shapes/vector meshes and tilemap caches mark GPU content dirty. Transform-feedback particles are GpuMutable and deterministically reseed both ping-pong state buffers. There is no CPU simulation/raster fallback.

## Backend synchronization

OpenGL GPU timing is opt-in through Profiling. Ordinary frames no longer create a sync object or call `glFlush`. Resource destruction is queued; a retirement fence is emitted only if pending GL objects need a safe lifetime boundary, and deletion occurs after that fence completes.

WebGL packet ABI v4 adds flag bit 1 for GPU timing and bit 2 for retirement fencing (bit 0 remains full snapshot). The JavaScript executor only starts timer queries or calls `fenceSync`/`flush` when the corresponding flag is present. Resource payload bytes remain inside the single persistent C#→JS packet transport.

## Known limits after this stage

The renderer still has fixed subsystem ordering (Sprite → Tilemap → Shape → Text), which is the primary target for Stage 3. Text shaping, vector production features, large-world spatial systems, Physics2D 2.0, scalable lighting and final public-API surgery are intentionally later stages. Texture assets still commonly use Retained CPU pixels; a unified imported/source/GPU residency policy belongs to the asset stage.
