# Stage 10.10 — Production hardening and hardware acceptance

Stage 10.10 implements the measurement and release-gating machinery. It does not fabricate GPU measurements in environments without a GPU/.NET runtime.

## Required matrix

Every tested target/device must provide steady-state evidence for all canonical workloads at 60, 120, 144, 165 and 240 Hz:

- Sprites10K
- Sprites100K
- Sprites1M
- MassiveTilemap
- Text
- Physics
- Lighting
- Particles

Each target also needs 60 Hz evidence for resize, context-loss/restore, hot reload, visibility suspend/resume, long soak and input stress. The release matrix requires at least one Desktop/OpenGL target and one Browser/WebGL2 target.

## Measured evidence

`ProductionAcceptanceSession2D` attaches `ProductionFrameRecorder2D` to a live `GpuSurfaceControl2D`. The session resets its pacing observation window and captures warmup + measured real frames. `ProductionRunEvidence2D` contains:

- p50/p95/p99 CPU and GPU frame timings;
- GPU timer sample count; bounded GPU workloads require one valid sample per captured frame;
- managed presenter/RHI allocations plus all fixed-step simulation allocations accumulated between presented frames;
- draw/command counts;
- physical render-pass count;
- pipeline and bind-group transition counts after RHI state deduplication;
- uploaded bytes and maximum per-frame upload;
- WebGL packet bytes plus packet-build/interop-execute timing;
- logical GPU and retained/staging CPU resource bytes;
- skipped deadlines, lateness, observed presentation jitter;
- context-generation changes and explicit recovery status.

Context-loss evidence cannot pass merely because a caller sets a boolean: a context-generation transition must actually be observed.

## Evidence evaluator

Store real JSON captures outside the source tree (or under a local ignored directory) and run:

```bash
node eng/evaluate-production-evidence.mjs <evidence-directory>
```

Missing evidence is a failure. The evaluator also rejects partial GPU-timer coverage on GPU-bounded workloads and requires non-zero WebGL transport bytes in steady-state browser captures.

The source archive intentionally contains only `evidence/README.md`; therefore static source validation is not an RC performance pass.

## Frame pacing

`RenderSurfaceScheduler2D` retains deadline-based cadence and adds `PresentationFeedback` mode. Completed presentations feed bounded phase correction (maximum one quarter interval) and accumulate average/maximum presentation jitter. Acceptance sessions reset statistics without resetting the existing deadline phase.

Continuous rendering is driven by Avalonia `TopLevel.RequestAnimationFrame`, so wakeups are synchronized to the compositor/render cycle instead of a `DispatcherTimer`. The deadline scheduler still decides whether the current animation-frame callback should request a render at the selected target rate. The hardware matrix determines whether a real display/browser can sustain 120/144/165/240 Hz; unsupported rates fail evidence rather than being emulated.

## Browser production profile

Set `Avalonia2DBrowserProduction=true` when publishing the Browser demo. It explicitly enables .NET 8 WASM AOT, SIMD, trimming and release debug-symbol settings. Use:

```bash
./eng/publish-browser-production.sh
# or
./eng/publish-browser-production.ps1
```

Optional `Avalonia2DBrowserThreads=true` additionally enables the .NET WASM thread build flag; runtime `DedicatedThread` still requires cross-origin isolation and SharedArrayBuffer. There is no Canvas2D/WebGL1/software-renderer fallback. Browser production still requires WebGL2.

## Desktop production profile

Desktop production publishing enables optimization, tiered PGO and ReadyToRun while preserving the .NET 8/Avalonia baseline. Use:

```bash
./eng/publish-desktop-production.sh win-x64
# or
./eng/publish-desktop-production.ps1 -RuntimeIdentifier win-x64
```

`win-arm64` is also accepted by the scripts. The production profile is framework-dependent so the pinned runtime remains explicit.

## Backpressure accounting

A WebGL submit that has already encoded/copied a packet but is not presented is not discarded from measurements. Packet bytes, build/interop CPU, command/resource counts and managed allocation are carried forward and merged into the next presented-frame interval. This prevents browser backpressure from making steady-state evidence look artificially cheap.

## Logging/support bundles

Desktop `FileEngineLogSink2D` is now a bounded asynchronous JSONL sink. Producer threads never perform filesystem writes or AutoFlush. Saturation drops the oldest queued entry and increments `DroppedEntries`; background I/O failures are captured in `WorkerFailure` rather than terminating the process from an unhandled logging-thread exception.

`ProductionAcceptanceSession2D.WriteDiagnosticBundle` packages evidence, recent structured logs, RHI resources, frame pacing and device capabilities for runtime issue reports.

## RC rule

Stage 10.10 implementation is complete when source/tests/build profiles/evidence tooling are present. **RC promotion is a separate state:** it is allowed only after real Windows/OpenGL and Browser/WebGL2 evidence passes the matrix. This archive therefore remains `0.1.0-alpha.10.10`, not RC.
