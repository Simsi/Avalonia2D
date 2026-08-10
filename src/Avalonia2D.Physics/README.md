# Avalonia2D.Physics

Native cross-platform 2D rigid-body simulation for `net8.0` and `net8.0-browser`.

Stage 7.0 provides generation-checked body handles, circle and oriented-box colliders, a retained sweep-and-prune broad phase, circle/circle + OBB SAT + circle/OBB narrow phase, sequential impulse solving with friction/restitution, positional correction, triggers, sleeping, AABB overlap, rotated-shape raycast and contact lifecycle events.

`PhysicsWorld2D` is a CPU simulation subsystem, not a rendering fallback. It follows the engine single-writer ownership contract and may transfer ownership to the dedicated desktop simulation worker. Only transforms that actually change are written back to `World2D`, preserving incremental renderer publication.

`PhysicsBodyComponent2D` is the serializable authoring component. `PhysicsComponentSystem2D` consumes the bounded component mutation journal and normally synchronizes only changed entities; journal overrun is explicit and causes one correctness-preserving full resync.

Current intentional boundaries are documented in the root `KNOWN_ISSUES.md`: no joints or continuous collision detection are included in this milestone.
