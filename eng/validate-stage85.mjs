import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage84.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const required = [
  'src/Avalonia2D.Engine/Engine2D.cs',
  'src/Avalonia2D.Engine/Engine2DBuilder.cs',
  'src/Avalonia2D.Engine/Engine2DOptions.cs',
  'src/Avalonia2D.Engine/EngineScene2D.cs',
  'src/Avalonia2D.Engine/EngineAdvanced2D.cs',
  'src/Avalonia2D.Engine/Entity2D.cs',
  'src/Avalonia2D.Engine/Components/BuiltInComponents2D.cs',
  'src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs',
  'src/Avalonia2D.Engine/Threading/EngineCommandQueue2D.cs',
  'src/Avalonia2D.Engine/Threading/EngineWriters2D.cs',
  'src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs',
  'src/Avalonia2D.Avalonia/Controls/EngineSurfaceBinding2D.cs',
  'tests/Avalonia2D.Tests/Stage85PublicApiTests.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage85EngineApiExample2D.cs',
  'Docs/PUBLIC_API_2_0_8_5.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 8.5 files:\n${missing.join('\n')}`);
  process.exit(1);
}
if (fs.existsSync(path.join(root, 'src/Avalonia2D.Engine/EngineWorld2D.cs'))) {
  console.error('Stage 8.5 breaking API cleanup must remove the legacy EngineWorld2D implementation.');
  process.exit(1);
}

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.5 contract missing: ${token}`);
    process.exit(1);
  }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) {
    console.error(message ?? `Stage 8.5 forbidden token present: ${token}`);
    process.exit(1);
  }
};

const engine = read('src/Avalonia2D.Engine/Engine2D.cs');
const builder = read('src/Avalonia2D.Engine/Engine2DBuilder.cs');
const entity = read('src/Avalonia2D.Engine/Entity2D.cs');
const advanced = read('src/Avalonia2D.Engine/EngineAdvanced2D.cs');
const registry = read('src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs');
const components = read('src/Avalonia2D.Engine/Components/BuiltInComponents2D.cs');
const spriteRenderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const queue = read('src/Avalonia2D.Engine/Threading/EngineCommandQueue2D.cs');
const writers = read('src/Avalonia2D.Engine/Threading/EngineWriters2D.cs');
const renderer = read('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs');
const binding = read('src/Avalonia2D.Avalonia/Controls/EngineSurfaceBinding2D.cs');
const scene = read('src/Avalonia2D.Scene/Scene2D.cs');
const textRenderer = read('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs');
const shapeRenderer = read('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage85PublicApiTests.cs');
const demoExample = read('Demo/Avalonia2D.Demo/Scenes/Stage85EngineApiExample2D.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const desktopDemo = read('Demo/Avalonia2D.Demo.Desktop/Program.cs');
const docs = read('Docs/PUBLIC_API_2_0_8_5.md');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

for (const token of [
  'public sealed class Engine2D',
  'public static Engine2DBuilder CreateBuilder()',
  'public EngineScene2D Scene { get; }',
  'public EngineCommandQueue2D Commands { get; }',
  'public EngineWriters2D Writers { get; }',
  'public EngineAdvanced2D Advanced { get; }',
  'public EngineStepResult2D Step(',
  'ReleaseSimulationOwnership()',
  'ClaimSimulationOwnership()',
  'MergePhysicsComponentStatistics',
  'CreateRenderer(RhiResourceRegistry2D resources)',
  'SnapshotOptions(options)',
  'if (ownerThread == 0)',
  'ClaimSimulationOwnership();'
]) requireToken(engine, token, `Stage 8.5 Engine2D façade missing: ${token}`);

for (const token of [
  'WithInitialCapacity',
  'WithComponentChangeJournalCapacity',
  'WithMaximumPostedCommandsPerStep',
  'WithMaximumQueuedCommands',
  'WithPhysics',
  'WithSpriteRenderer',
  'public Engine2D Build()'
]) requireToken(builder, token, `Stage 8.5 builder contract missing: ${token}`);

for (const token of [
  'public readonly struct Entity2D',
  'CreateChild',
  'AddSprite', 'AddText', 'AddShape', 'AddTilemap', 'AddCamera', 'AddPhysics', 'AddAnimation',
  'public void Add<T>', 'public void Set<T>', 'public bool Has<T>()', 'public T Get<T>()', 'public bool Remove<T>()'
]) requireToken(entity, token, `Stage 8.5 unified entity/component API missing: ${token}`);

for (const token of ['SpriteStore2D Sprites', 'TextScene2D Text', 'ShapeScene2D Shapes', 'PhysicsWorld2D Physics', 'SceneSerializer2D Serializer'])
  requireToken(advanced, token, `Stage 8.5 Advanced escape hatch missing: ${token}`);

for (const token of [
  'ReadChanges(_observedWorldChangeVersion, _worldChanges)',
  'if (change.Kind == WorldChangeKind2D.NodeDestroyed)',
  'if (read.HasGap)',
  'FullSweepDeadBindings()',
  '_animationDenseBySlot',
  '_tilemapDenseBySlot',
  'CaptureTilemapBindings()',
  'PublishTilemaps()',
  'TilemapTopologyVersion',
  'NotifyTilemapTopologyChanged()'
]) requireToken(registry, token, `Stage 8.5 sparse built-in component registry missing: ${token}`);

for (const token of ['SpriteComponent2D', 'TextComponent2D', 'ShapeComponent2D', 'TilemapComponent2D', 'CameraComponent2D', 'PhysicsComponent2D', 'AnimationComponent2D'])
  requireToken(components, token, `Stage 8.5 built-in component façade missing: ${token}`);
requireToken(components, 'descriptor with { Node = EntityNode }', 'Stage 8.5 sprite component must remain attached to its entity node.');

for (const token of [
  'ConcurrentQueue<Action<Engine2D>>',
  'Interlocked.CompareExchange(ref _pendingCount, pending + 1, pending)',
  'Interlocked.Decrement(ref _pendingCount)',
  'public void Post(Action<Engine2D> command)',
  'public bool TryPost(Action<Engine2D> command)',
  'public int Capacity => _capacity',
  'EngineCommandDrainResult2D'
]) requireToken(queue, token, `Stage 8.5 cross-thread command queue missing: ${token}`);
forbidToken(queue, '_commands.Count', 'Stage 8.5 PendingCount/drain must not traverse ConcurrentQueue.Count on the authoring path.');

for (const token of ['BeginSpriteMutation()', 'BeginMutationBatch()', 'SetSpriteTransforms(ReadOnlySpan<SpriteTransformUpdate2D> updates)'])
  requireToken(writers, token, `Stage 8.5 explicit hot-writer surface missing: ${token}`);

requireToken(spriteRenderer, 'public void Validate()', 'Stage 8.5 Engine2D options must be able to validate the public SpriteRendererOptions2D contract across assembly boundaries.');

for (const token of [
  'public sealed class EngineRenderer2D : IRhiFrameSource2D',
  'new SpriteRenderer2D',
  'new ShapeRenderer2D',
  'new TextRenderer2D',
  'new TilemapRenderer2D',
  'RhiLoadOperation2D.Load',
  'RefreshTilemapRenderers()',
  '_engine.TilemapTopologyVersion',
  '_engine.TilemapTopologyChanged'
]) requireToken(renderer, token, `Stage 8.5 GPU renderer composition missing: ${token}`);
for (const forbidden of ['Canvas2D', 'SoftwareRenderer', 'CPU raster', 'WebGL1'])
  forbidToken(renderer, forbidden, `Stage 8.5 high-level renderer reintroduced a forbidden fallback: ${forbidden}`);

for (const token of [
  'BindEngine(this GpuSurfaceControl2D surface, Engine2D engine)',
  'engine.ReleaseSimulationOwnership()',
  '_engine.ClaimSimulationOwnership()',
  '_engine.Step(e.DeltaSeconds, _surface.InputSnapshot)',
  'ExecutionEnding',
  'Renderer.Dispose()',
  'simulation.WorkerAlive',
  'disposal deferred'
]) requireToken(binding, token, `Stage 8.5 Avalonia lifecycle binding missing: ${token}`);

for (const token of ['private Camera2D _camera;', 'public Camera2D Camera => Volatile.Read(ref _camera);', 'public void SetPrimaryCamera(Camera2D camera)', 'CameraPublished?.Invoke'])
  requireToken(scene, token, `Stage 8.5 replaceable primary camera contract missing: ${token}`);
for (const [name, source] of [['TextRenderer2D', textRenderer], ['ShapeRenderer2D', shapeRenderer]]) {
  requireToken(source, '_scene.CameraPublished', `Stage 8.5 ${name} must invalidate from camera publication.`);
  forbidToken(source, '_scene.FixedUpdated', `Stage 8.5 ${name} must not request rendering for every fixed simulation step.`);
}

for (const token of [
  'BuilderCreatesUnifiedEntityAndBuiltInComponentsWithoutStorePlumbing',
  'BuilderSnapshotsMutablePhysicsOptionsInsteadOfRetainingCallerState',
  'DestroyingParentCleansChildBuiltInsFromDenseStores',
  'HighThroughputWriterCoalescesSeveralSpriteMutationsToOneJournalRecord',
  'PostedAuthoringRunsOnSimulationOwnerBeforeFixedUpdate',
  'PostedCommandQueueIsCapacityBoundedWithoutTraversingTheConcurrentQueue',
  'ReleasedRuntimeRejectsDirectMutationUntilOwnershipIsClaimed',
  'DisposeReclaimsAReleasedOwnershipUnitBeforeDestroyingPhysicsBindings',
  'AnimationComponentTargetsSameEntitySpriteAndPublishesThroughNormalStep',
  'CameraComponentCanReplacePrimaryCameraWithoutWorldRebuild'
]) requireToken(tests, token, `Stage 8.5 regression coverage missing: ${token}`);

for (const token of ['Engine2D.CreateBuilder()', 'AddCamera', 'AddSprite', 'AddPhysics', 'AddAnimation', 'AddShape', 'AddTilemap', 'engine.Commands.Post', 'engine.Writers.BeginSpriteMutation'])
  requireToken(demoExample, token, `Stage 8.5 canonical API example missing: ${token}`);
for (const token of ['Engine2D', 'Commands.Post', 'Writers.BeginSpriteMutation', 'GPU-biased'])
  requireToken(demoXaml + '\n' + demoExample, token, `Stage 8.5 showcase/API identity missing: ${token}`);
if (!demoXaml.includes('Stage 8.5') && !/Stage 9\.(?:[2-9]|[1-9][0-9]+)/.test(demoXaml) && !demoXaml.includes('Stage 10.') && !demoXaml.includes('Stage 11.')) { console.error('Stage 8.5+ showcase identity is stale.'); process.exit(1); }
if (!desktopDemo.includes('avalonia2d-stage85.jsonl') && !/avalonia2d-stage9[2-9]\.jsonl/.test(desktopDemo) && !desktopDemo.includes('avalonia2d-stage10.jsonl') && !desktopDemo.includes('avalonia2d-stage11.jsonl')) { console.error('Stage 8.5+ Desktop structured log filename is stale.'); process.exit(1); }

for (const token of ['Engine2D', 'simulation owner', 'Commands.Post', 'BeginSpriteMutation', 'EngineRenderer2D', 'BindEngine', 'Advanced', 'no CPU raster fallback'])
  requireToken(docs.toLowerCase(), token.toLowerCase(), `Stage 8.5 public API document missing topic: ${token}`);

if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.8\.5(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) && !/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) {
  console.error('Stage 8.5 requires engine version 0.1.0-alpha.8.5 or a Stage 8.5.x hardening successor.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.5 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

console.log('Stage 8.5 Public API 2.0 / unified entity-component / lifecycle validation passed (Avalonia 11.2.5 pinned).');
