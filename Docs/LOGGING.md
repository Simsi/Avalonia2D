# Runtime diagnostics

Every engine record is one JSON object per line with UTC timestamp, severity, category, message, exception details and managed thread ID.

Stage 9.4 Desktop output:

```text
<application output>/logs/avalonia2d-stage10.jsonl
```

The demo also keeps 1024 recent records and can copy either the raw structured log stream or a Stage 9.4 diagnostic bundle to the clipboard.

Frame diagnostics expose backend/context, pixel size, CPU/GPU timing, command/pass/draw counts, uploaded bytes and fence values. The retained sprite diagnostics include render-view count, submitted GPU candidates, retained logical sprites, sprite publication version, batch/draw count, texture/filter/blend/shader/pipeline transitions, retained instance GPU bytes, dirty upload ranges/bytes and persistent render chunk statistics.

Relevant categories include `Platform`, `Avalonia.Lifecycle`, `World.Commands`, `World.Snapshot`, `SpriteRenderer.RetainedCapacity`, `SpriteRenderer.RetainedCompact`, `TextureAtlas.Page`, `RHI.OpenGL`, `RHI.WebGL`, `WebGL.Interop`, `WebGL.Lifecycle` and `Demo`.

## Stage 8.5 Engine2D lifecycle categories

The Public API 2.0 runtime adds/uses these categories to make simulation-ownership and host-lifecycle faults diagnosable:

- `Engine.Lifecycle` — runtime creation/disposal;
- `Engine.Threading` — simulation ownership release/claim;
- `Engine.Commands` — rejected posted authoring commands and exceptions;
- `Engine.Camera` — primary-camera replacement;
- `Engine.Avalonia` — `GpuSurfaceControl2D.BindEngine` ownership/lifecycle transitions.

A direct mutation exception that reports the simulation is owned by another thread should be investigated together with `Engine.Threading` / `Engine.Avalonia` records. Do not work around it by making mutable stores multi-writer; use `Engine2D.Commands.Post` for cross-thread authoring.

## Stage 8.4/8.5 massive-sprite fields

`Performance.Frame` reports `spriteRetained`, `spriteChunks`, `spriteChunkHits`, `spriteChunkTests`, `gpuCandidates` and `chunkCullMs`. These distinguish the camera-independent retained population from coarse chunk survivors submitted to GPU clipping. `orderingMs` should remain near zero on camera-only frames after bootstrap.

The Stage 8.1 publication-gap and CPU phase diagnostics remain active, including skipped publications, sprite change records/changed slots, full-rebuild flag, snapshot/spatial/order/upload planning, frame record/submit, RHI delta/prepare/execute and simulation timing.

When reporting a runtime failure, include the JSONL file, selected demo mode, simulation/render cadence, operating system/browser, GPU/driver, viewport/DPI, and whether context generation changed before the fault.
