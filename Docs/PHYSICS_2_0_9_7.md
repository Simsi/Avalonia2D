# Stage 9.7 — Physics2D 2.0

Stage 9.7 replaces the old body-equals-one-shape assumptions with a fixture/proxy architecture while preserving the owner-thread simulation model and the existing `PhysicsBodyDescriptor2D.DynamicBox/DynamicCircle` convenience entry points.

## Fixture and shape model

A body can own multiple generational `PhysicsFixtureHandle2D` fixtures. Each fixture owns shape, material, density, sensor state and collision layer/mask. Supported geometry is Circle, Box, Capsule, convex Polygon, Segment, Edge and Chain. Geometry supplied by callers is copied into immutable collider storage so later caller mutation cannot change physics state behind the owner's back.

`PhysicsBodyDescriptor2D.Fixtures` is the production compound-body path. The legacy single `Shape`/material fields remain only as a compact descriptor form for one-fixture bodies, not as a parallel physics engine. Component serialization is schema v2 and stores fixture arrays, continuous/fixed-rotation flags and sleep tuning; v1 data is migrated during decode.

## Broadphase and queries

Every fixture owns a retained proxy in `PhysicsBroadPhaseTree2D`, a flat-array dynamic AABB tree with fat bounds, predictive displacement and rotations/balancing. Fixture creation/destruction/update changes only the relevant proxy. `OverlapAabb`, `OverlapShape`, `Raycast` and `ShapeCast` query the retained tree first and perform exact/near-exact narrowphase only on the K candidates. Results are generation-checked and deterministically sorted at the API boundary.

The tree uses pooled traversal stacks rather than object-per-query collections. It is owner-thread state and intentionally does not use concurrent containers.

## Contacts, solver and sleeping

Contacts are persistent by fixture-pair key. Cached normal/tangent impulses are reused when the contact normal remains compatible, enabling warm starting. Velocity and position iterations are separate. Sensors participate in overlap/contact events but do not apply impulses. Collision filtering is fixture-level.

Distance, revolute and weld joints are generational retained constraints and participate in warm start, velocity solving and positional correction. Dynamic bodies expose linear/angular impulse operations, fixed-rotation support, sleeping thresholds and explicit wake behavior.

The current narrowphase stores one representative contact point per fixture pair. That is persistent and warm-started, but it is not yet a two-point clipped polygon manifold. This limitation is explicit because hiding it would overstate stacking stability; Stage 9.10 stress acceptance should decide whether a two-point polygon manifold is required before 1.0.

## CCD / TOI

Bodies can opt into `Continuous`. Stage 9.7 performs conservative swept-fixture broadphase against static/kinematic geometry and advances to a bounded time-of-impact fraction before the ordinary solver. `CcdIterations` and `MaximumToiEventsPerStep` bound work. The implementation intentionally prefers conservative early stopping to tunnelling.

The CCD path is not a full rotational GJK/shape-cast TOI solver for every shape pair. It is a bounded conservative translational TOI path and reports `ToiEvents` in step statistics. There is no hidden discrete fallback for a body marked continuous.

## Physics ↔ World synchronization

A physics step no longer calls `World2D.SetTransform` once per body. Dynamic body changes are collected into `WorldTransformUpdate2D[]` scratch and published through one `World2D.SetTransforms(ReadOnlySpan<WorldTransformUpdate2D>)` transaction. Validation occurs before the mutation lock, and one world change publication can therefore represent the entire physics step.

`PhysicsStepStatistics2D` exposes broadphase proxy count, candidate pairs, contacts, warm-started contacts, joint constraints, TOI events and published Node transforms for diagnostics/benchmarks.

## Performance validation

`Stage97Physics2Tests` covers compound fixtures, filtered tree queries, fixture-level ray/shape casts, continuous collision, persistent warm starting, distance-joint solving and one bulk World mutation. `Avalonia2D.Benchmarks` includes a 4,000-static-proxy + 256-dynamic-body broadphase/solver workload and repeated area queries. Hardware/managed performance budgets remain a Stage 9.10 acceptance gate.

## Platform policy

The platform baseline is unchanged: SDK 8.0.100 / .NET 8 / Avalonia 11.2.5. Physics is CPU simulation by design; the project's no-fallback rule applies to GPU-defined rendering/effect paths and does not require physics to run on the GPU.
