# Production hardware evidence

This directory is intentionally empty in source archives. Stage 10.10 does **not** manufacture release evidence in static validation.

Create `ProductionAcceptanceSession2D` captures from the Stage 10 showcase on real Windows/OpenGL and Browser/WebGL2 targets. Store individual `ProductionRunEvidence2D` JSON files under a separate evidence directory, then run:

```text
node eng/evaluate-production-evidence.mjs <evidence-directory>
```

The evaluator requires, for every supplied target/device, all eight canonical workloads at 60/120/144/165/240 Hz plus every lifecycle scenario at 60 Hz. It also requires both a Desktop/OpenGL target and a Browser/WebGL2 target, complete GPU timer coverage for bounded GPU workloads, WebGL packet-transport evidence, and an observed context-generation change for context-loss recovery.

Do not commit synthetic evidence or replace missing GPU timing with CPU timing. Missing measurements are an acceptance failure, not a skip.
