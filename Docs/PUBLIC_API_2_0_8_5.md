# Stage 8.5 — Public API 2.0 and unified entity/component model

> Stage 8.5.1 hardening note: the public API remains Stage 8.5, but ownership transitions, generational binding cleanup, published-camera rendering and Avalonia binding order were corrected. See `DEBUG_AUDIT_8_5_1.md`.

API milestone baseline: `0.1.0-alpha.8.5`; current hardening revision: `0.1.0-alpha.8.5.1`  
Avalonia: exactly `11.2.5`

Stage 8.5 replaces the old `EngineWorld2D` convenience façade with a deliberate application-facing runtime. The goal is not to hide the data-oriented engine internals behind allocation-heavy objects. The goal is to provide one coherent default API for ordinary application code while preserving explicit zero-allocation access to the Stage 8.1–8.4 hot paths.

The resulting split is:

- `Engine2D` / `Engine2DBuilder`: runtime construction, lifecycle and fixed-step orchestration;
- `EngineScene2D` / `Entity2D`: ergonomic scene authoring;
- built-in component façades: Sprite, Text, Shape, Tilemap, Camera, Physics and Animation;
- generic struct components through `Entity2D.Add<T>/Set<T>/Get<T>/Remove<T>`;
- `EngineWriters2D`: explicit high-throughput mutation APIs for simulation hot loops;
- `EngineCommandQueue2D`: cross-thread authoring queue;
- `EngineAdvanced2D`: explicit escape hatch to dense stores, physics, assets and serialization;
- `EngineRenderer2D`: high-level GPU frame source composed from the retained render subsystems;
- `GpuSurfaceControl2D.BindEngine`: Avalonia lifecycle adapter for desktop dedicated-thread and browser cooperative simulation.

There is no CPU raster fallback in this API. Rendering still terminates in the same OpenGL/WebGL2 RHI paths. `Engine2D` is an authoring/lifecycle layer, not a second renderer.

## Construction

Typical application construction is intentionally short:

```csharp
using var engine = Engine2D.CreateBuilder()
    .WithInitialCapacity(16_384)
    .WithComponentChangeJournalCapacity(16_384)
    .WithMaximumQueuedCommands(65_536)
    .Build();

var camera = engine.Scene.CreateEntity("Main Camera");
camera.AddCamera(new Camera2D
{
    VirtualResolution = new Vector2(1920, 1080),
    PixelSnapping = true
}, makePrimary: true);

var player = engine.Scene.CreateEntity(
    "Player",
    transform: new Transform2D(new Vector2(320, 180)));

player.AddSprite(SpriteDescriptor2D.Default with
{
    Size = new Vector2(64, 64)
});

player.AddPhysics(PhysicsBodyComponent2D.DynamicBox(new Vector2(64, 64)));
```

`Engine2DOptions` is construction policy. `Engine2D` snapshots it at build time, including a defensive copy of mutable `PhysicsWorldOptions2D`, so later changes to caller-owned option objects cannot mutate the running simulation behind owner-thread checks. Render/simulation state is not configured through mutable global singletons.

## Entity/component model

`Entity2D` is a small value handle over the existing generational `NodeHandle2D`. It does not allocate one engine-side object per entity. Hierarchy, transforms and enabled state remain in `World2D`; generic components remain in `ComponentWorld2D`; sprite data remains in `SpriteStore2D` SoA arrays.

The façade exposes:

```text
Entity2D
  Name / Transform / Enabled / Parent
  CreateChild() / Destroy()
  Sprite
  Text
  Shape
  Tilemap
  Camera
  Physics
  Animation
  Add<T>() / Set<T>() / Has<T>() / Get<T>() / Remove<T>()
```

Built-in render components use sparse slot-indexed handles and dense lists only where iteration is required. Entity destruction is synchronized from the `World2D` change journal. Normal cleanup cost is therefore proportional to actual `NodeDestroyed` records instead of scanning every entity. A full binding sweep is only a correctness recovery for a real world-journal history gap.

### Node attachment semantics in 8.5

Sprite and Physics are directly node-bound:

- Sprite descriptors are forced to carry the owning entity's `NodeHandle2D`, so node transforms continue through the retained sprite planner without wrapper synchronization.
- Physics bodies are authored as `PhysicsBodyComponent2D` on the same node and synchronized by `PhysicsComponentSystem2D`.

Text, Shape, Tilemap and Camera are entity-owned for lifetime/component lookup in Stage 8.5, but their own existing descriptor coordinates remain authoritative. Stage 8.5 deliberately does not add an O(N) per-step transform-copy layer merely to make those APIs look uniform. Cross-renderer transform/layer semantics are part of Stage 8.6 graphics-stack work.

## Simulation owner contract

Mutable simulation data has one owner thread. This rule is now part of the high-level API instead of an implementation detail.

Direct calls through `Engine2D`, `Entity2D`, component setters and `EngineWriters2D` are simulation-owner operations. On a normal desktop app bound to `GpuSurfaceControl2D`, that owner is the dedicated simulation worker while the simulation is running. In browser cooperative mode, the same ownership contract is used on the cooperative host thread.

For UI/network/background threads, use:

```csharp
engine.Commands.Post(runtime =>
{
    var enemy = runtime.Scene.CreateEntity("Enemy");
    enemy.AddSprite();
});
```

Posted commands are drained before the next fixed update. The queue has a configured capacity (`WithMaximumQueuedCommands`) and a separate per-step drain budget (`WithMaximumPostedCommandsPerStep`). `TryPost` returns `false` at capacity; `Post` fails fast. This is an authoring/control path and may allocate the delegate supplied by the caller. It is not intended for tens of thousands of per-frame sprite mutations.

For host integration without `BindEngine`, ownership can be explicitly transferred as one unit:

```csharp
engine.ReleaseSimulationOwnership();
// worker thread:
engine.ClaimSimulationOwnership();
engine.Step(1.0 / 120.0, input);
engine.ReleaseSimulationOwnership();
```

The ownership unit covers World, ComponentWorld, SpriteStore and PhysicsWorld. Inconsistent partial ownership fails fast. `Engine2D.Dispose()` may reclaim a completely released unit on the disposing thread, but it refuses to dispose while a different live simulation thread still owns the unit; the host/binding must be stopped first.

## High-throughput writers

The ergonomic entity API is for normal authoring. Hot loops use the explicit writer surface:

```csharp
using var writer = engine.Writers.BeginSpriteMutation();
for (var i = 0; i < activeCount; i++)
{
    writer.SetPosition(spriteHandles[i], positions[i]);
    writer.SetRotation(spriteHandles[i], rotations[i]);
}
```

This directly preserves the Stage 8.2 mutation contract:

- stack-only writer;
- no object façade traversal;
- direct SoA mutation;
- one coalesced change record per modified sprite slot;
- K-sized retained instance patch planning;
- no compatibility mirror and no O(N-visible) version scan.

`EngineWriters2D.SetSpriteTransforms(ReadOnlySpan<SpriteTransformUpdate2D>)` exposes the bulk transform path when the caller already owns a contiguous update span.

## Fixed-step orchestration

`Engine2D.Step` owns the default update order:

1. drain bounded posted authoring commands;
2. synchronize stale entity/component bindings from world change history;
3. invoke `Engine2D.Updating`;
4. update active sprite animation players;
5. synchronize physics components;
6. run native Physics2D;
7. flush sprite commands;
8. execute `Scene2D.Step` and publish world/camera/input state;
9. synchronize any lifecycle/component changes made by lower-level scene callbacks;
10. re-synchronize physics-component bindings for those post-scene changes;
11. publish Sprite/Text/Shape/Tilemap retained state;
12. invoke `Engine2D.Updated`.

`EngineStepResult2D` reports command-drain, scene, physics/component synchronization and publication results. Physics synchronization statistics merge both synchronization windows instead of discarding pre-step work.

## Camera lifecycle

`Scene2D` now owns a replaceable primary `Camera2D`. `CameraComponent2D.MakePrimary()` swaps the published camera without rebuilding world topology. Renderers subscribe to `CameraPublished`, not to every fixed update.

This matters for CPU scheduling: Text and Shape renderers no longer request a render just because simulation advanced. They invalidate only for their retained-scene publication or an actual camera publication, matching the Stage 8.1 targeted sprite invalidation model.

## GPU renderer composition

For non-Avalonia hosts:

```csharp
using var renderer = engine.CreateRenderer(resourceRegistry);
renderSurface.FrameSource = renderer;
```

`EngineRenderer2D` composes the existing GPU renderers in one frame source:

1. Sprite renderer owns target clear;
2. entity-owned Tilemap renderers load the target;
3. Shape renderer loads the target;
4. Text renderer loads the target.

Tilemap renderer objects are rebuilt only when tilemap component topology changes. Primary-camera replacement is consumed through Scene2D camera publication and does not rebuild tilemap GPU objects. Sprite/Text/Shape/Physics/Animation component topology likewise does not rebuild tilemap GPU objects. Normal tile edits update retained chunks.

Stage 8.5 does not claim global cross-type layer interleaving between Sprite/Tilemap/Shape/Text. That requires a unified render-layer/compositing model and is explicitly Stage 8.6 work.

## Avalonia integration

The default Avalonia integration is:

```csharp
private readonly Engine2D _engine;
private readonly EngineSurfaceBinding2D _binding;

public MainView()
{
    InitializeComponent();
    _engine = Stage85EngineApiExample2D.Create();
    _binding = GpuSurface.BindEngine(_engine);
}
```

`BindEngine`:

- creates `EngineRenderer2D` against the surface RHI registry;
- installs it as `FrameSource`;
- releases construction-thread simulation ownership;
- claims ownership on the real simulation execution thread on the first fixed update;
- calls `Engine2D.Step` with the surface input snapshot;
- releases ownership in `SimulationHost2D.ExecutionEnding`;
- disposes renderer resources before the engine;
- returns ownership to the caller thread when a clean binding shutdown leaves stores unowned;
- defers teardown after a bounded dedicated-worker shutdown timeout, retaining renderer/callback state rather than racing a live fixed-update callback.

It does not silently move failed GPU functionality to the CPU.

## Advanced escape hatch

`engine.Advanced` deliberately makes lower-level systems explicit:

```text
Scene / World
Components
Sprites
Text / Shapes
Assets
Physics / PhysicsComponents
Serializer / AssetReferences
```

Using `Advanced` means opting into those subsystem contracts. It is the correct route for engine extensions, custom renderers, importers and profilers. Ordinary application code should not need RHI/store plumbing.

Direct destruction/mutation through `Advanced` can invalidate a corresponding high-level component handle. Generational handles and `IsAlive` checks remain the authority; no compatibility shadow state is maintained.

## Serialization scope

`Engine2D.Save/Load` continues the Stage 7 hierarchy + `ComponentWorld2D` serialization contract. It serializes hierarchy and registered component codecs such as Physics. Stage 8.5's sparse authoring bindings for Sprite/Text/Shape/Tilemap/Camera/Animation are not yet a complete asset-backed scene format. Full production import/serialization/migration for those resources remains Stage 8.9.

This limitation is explicit rather than implemented through partial CPU-side fallback objects.

## Breaking changes

`EngineWorld2D` is removed. There is no compatibility wrapper.

Migration direction:

```text
new EngineWorld2D()                 -> Engine2D.CreateBuilder().Build()
engine.CreateEntity(...)            -> engine.Scene.CreateEntity(...)
engine.CreateSprite(...)            -> entity.AddSprite(...)
engine.Components                   -> engine.Advanced.Components or entity generic components
engine.PhysicsComponents            -> engine.Advanced.PhysicsComponents
engine.Sprites                      -> engine.Advanced.Sprites / engine.Writers
```

This is intentional: Stage 8.5 is the point at which the public API is allowed to break before pre-1.0 freeze.

## Performance invariants preserved from Stages 8.1–8.4

The new API must not reintroduce work proportional to total scene size for K local mutations. Specifically:

- skipped sprite publications still aggregate through the render-visible history journal;
- sprite hot mutations still coalesce to K changed slots;
- retained GPU mirrors still consume direct patch indices;
- spatial cells remain allocation-stable flat tables;
- RHI streaming remains typed/bounded/coalesced without boxed payloads;
- resource writes during frame recording remain transaction-suppressed for render invalidation;
- camera pan/zoom still traverses persistent retained render chunks rather than sorting visible sprites;
- camera-only frames still reuse the common retained instance mirror.

The Stage 8.4 100k/250k/1M benchmarks and 100k showcase remain in the repository specifically as regression gates for this API layer.

## Logging and diagnostics

Desktop Stage 8.5 structured log:

```text
logs/avalonia2d-stage85.jsonl
```

The existing `Performance.Frame` CPU/GPU/RHI/sprite/chunk diagnostics remain intact. New lifecycle categories include `Engine.Lifecycle`, `Engine.Threading`, `Engine.Commands`, `Engine.Camera` and `Engine.Avalonia`, which make ownership errors and shutdown behavior diagnosable from a user-provided log.
