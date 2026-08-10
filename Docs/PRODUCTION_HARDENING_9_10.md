# Stage 9.10 — Production hardening and 1.0 RC readiness

Stage 9.10 creates release gates; it does not claim hardware measurements that were not actually collected. The archive build identity is `0.1.0-alpha.9.10`. Promote/tag `1.0.0-rc.1` only after managed CI and the real Windows/OpenGL + Browser/WebGL2 matrix are green.

Platform versions remain fixed: .NET 8, SDK 8.0.100, Avalonia 11.2.5.

## Frame pacing

`RenderSurfaceScheduler2D` uses accumulated deadlines instead of resetting the cadence to `now` after every wakeup. It reports requested frames, skipped deadlines and maximum/last lateness. Regression tests cover 60, 120, 144, 165 and 240 Hz plus delayed wakeups.

This hardens the existing Avalonia-compatible scheduler without changing the framework baseline. Simulation cadence remains independent from render cadence.

## Canonical production workloads

`ProductionWorkload2D` and `ProductionPerformanceProfiles2D` define acceptance targets for:

- 10k, 100k and 1M sprites;
- massive tilemap;
- text;
- physics;
- lighting;
- GPU particles.

Each observation includes CPU p50/p95/p99, GPU p50/p95/p99, managed allocations, draw/command counts, CPU-resident bytes, logical GPU bytes and frame-pacing data. GPU-heavy profiles have finite GPU budgets. If GPU timer samples are unavailable, those profiles fail readiness instead of producing a false green result.

The budget constants are release targets, not measurements embedded into the engine. `ProductionReadinessReport2D` serializes platform/backend/device plus pass/fail observations to JSON (including explicit NaN GPU values when timing is unavailable) for CI/diagnostic artifacts. Hardware baselines must be captured on the target machines and retained with the release artifacts.

## CI and static release gate

`eng/validate-control-debug.mjs` is the current highest static gate. It chains `eng/validate-stage910.mjs` (the complete Stage 2→9.10 successor-aware contract cascade, WebGL2 packet ABI test and frozen public-type snapshot check) and then validates the post-roadmap control-debug regressions. GitHub CI runs the control-debug gate on the static job, then .NET 8 restore/test/build on Linux/Windows and the WebAssembly browser build.

`eng/public-api-types-1.0-rc.txt` is the pre-RC public type identity baseline. Any intentional API identity change after freeze must be accompanied by an explicit changelog entry and snapshot update. Accidental additions/removals fail validation.

## Required real-device release matrix

A release candidate is not accepted until Release builds are exercised on Windows/OpenGL and Browser/WebGL2 for resize/DPI, background/foreground, context loss/recreation, shutdown, 60/120/144/165/240 Hz displays or equivalent synthetic cadence, simulation/render-rate mismatch, long soak/leak runs and all canonical workloads.

Collect CPU/GPU timings, memory, draw/state/upload counts and diagnostics. GPU-heavy workloads without real GPU timing remain unmeasured and fail the performance gate. Preserve JSONL logs and diagnostic bundles for every failure.

## No fallback policy

The RC gate rejects source types named as software/CPU raster fallbacks. GPU-defined features continue to fail explicitly when required GPU capabilities are absent. CPU work is allowed for simulation, physics, shaping and tessellation; rasterization, transform-feedback particle simulation and hardware MSAA resolve remain GPU paths only.
