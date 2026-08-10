import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage85.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.5.1 debug contract missing: ${token}`);
    process.exit(1);
  }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) {
    console.error(message ?? `Stage 8.5.1 forbidden token present: ${token}`);
    process.exit(1);
  }
};

const scene = read('src/Avalonia2D.Scene/Scene2D.cs');
const spriteRenderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const tilemap = read('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs');
const engineRenderer = read('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs');
const componentRegistry = read('src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs');
const rhi = read('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs');
const rhiCommands = read('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs');
const rhiDescriptors = read('src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs');
const dynamicBuffer = read('src/Avalonia2D.Graphics/Rhi/RhiDynamicBuffer2D.cs');
const gl = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs');
const webgl = read('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs');
const engine = read('src/Avalonia2D.Engine/Engine2D.cs');
const binding = read('src/Avalonia2D.Avalonia/Controls/EngineSurfaceBinding2D.cs');
const stage81Tests = read('tests/Avalonia2D.Tests/Stage81CpuHotPathTests.cs');
const stage83Tests = read('tests/Avalonia2D.Tests/Stage83RhiStreamingRegistryTests.cs');
const stage84Tests = read('tests/Avalonia2D.Tests/Stage84GpuBiasedVisibilityTests.cs');
const stage85Tests = read('tests/Avalonia2D.Tests/Stage85PublicApiTests.cs');
const rhiCommandTests = read('tests/Avalonia2D.Tests/RhiCommandEncoder2DTests.cs');
const rhiDescriptorTests = read('tests/Avalonia2D.Tests/RhiDescriptor2DTests.cs');
const rhiRegistryTests = read('tests/Avalonia2D.Tests/RhiResourceRegistry2DTests.cs');
const demo68 = read('Demo/Avalonia2D.Demo/Scenes/Stage68SystemsDemo2D.cs');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

for (const token of [
  'public CameraSnapshot2D CapturePublishedCamera()',
  'lock (_stateGate) return _publishedCamera;',
  'public Camera2D CameraSource { get; }',
  'new SceneSnapshotLease2D(World.AcquireSnapshot(), _camera, _publishedCamera'
]) requireToken(scene, token, `Published-camera isolation regression: ${token}`);

for (const token of [
  'ReferenceEquals(view.Camera, sceneSnapshot.CameraSource)',
  '_scene.CameraPublished += OnSceneCameraPublished;',
  'private void RefreshViewCameraSubscriptions(',
  '_viewCameraSubscriptions',
  'if (!ReferenceEquals(sceneCamera, Volatile.Read(ref _viewSubscriptionSceneCamera)))'
]) requireToken(spriteRenderer, token, `Sprite multi-view published-camera contract missing: ${token}`);

const sceneBoundRenderers = [
  'src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs',
  'src/Avalonia2D.Render2D/Text/TextRenderer2D.cs',
  'src/Avalonia2D.Render2D/Clipping/ClipMaskRenderer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs',
  'src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs'
];
for (const file of sceneBoundRenderers) {
  const source = read(file);
  if (!source.includes('CapturePublishedCamera()') && !source.includes('_scene.AcquireSnapshot()')) {
    console.error(`${file} must consume the published camera snapshot.`);
    process.exit(1);
  }
  forbidToken(source, '_scene.Camera.CaptureSnapshot()', `${file} must not observe simulation-side camera mutation.`);
  forbidToken(source, '_scene.FixedUpdated', `${file} must not request rendering at the fixed-step rate.`);
}
for (const file of [
  'src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs',
  'src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs'
]) requireToken(read(file), '_scene.CameraPublished', `${file} must invalidate on published camera changes.`);

for (const token of [
  'public TilemapRenderer2D(Tilemap2D tilemap, Scene2D scene',
  '_scene.CameraPublished += OnInvalidated;'
]) requireToken(tilemap, token, `Scene-bound tilemap camera contract missing: ${token}`);
if (!tilemap.includes('_scene is null ? _camera.CaptureSnapshot() : _scene.CapturePublishedCamera()') && !tilemap.includes('_scene.AcquireSnapshot()')) {
  console.error('Scene-bound tilemap camera contract must consume published camera state.');
  process.exit(1);
}
if (!engineRenderer.includes('new TilemapRenderer2D(bindings[index].Tilemap, _engine.Advanced.Scene') &&
    !engineRenderer.includes('new TilemapRenderer2D(binding.Tilemap, _engine.Advanced.Scene')) {
  console.error('EngineRenderer2D must bind tilemaps to Scene2D publication state.');
  process.exit(1);
}
forbidToken(engineRenderer, '_tilemapCamera', 'Primary-camera replacement must not rebuild retained tilemap renderers.');
for (const token of [
  'var previous = _tilemaps;',
  '_tilemaps = replacements;',
  'EngineRenderer2D construction failed and renderer rollback was incomplete.',
  'EngineRenderer2D disposal encountered one or more renderer cleanup failures.'
]) requireToken(engineRenderer, token, `EngineRenderer2D lifecycle hardening missing: ${token}`);
if (!engineRenderer.includes('DisposeTilemapArray(previous);') && !engineRenderer.includes('DisposeTilemapArray(removedTilemaps);')) {
  console.error('EngineRenderer2D must dispose the previous tilemap renderer array when topology becomes empty.');
  process.exit(1);
}

for (const token of [
  'if (_nodes[slot] != node) return 0;',
  '_nodes[node.Index] == node',
  'RemoveAllForDestroyedNode(existing);'
]) requireToken(componentRegistry, token, `Generational sparse-slot lifetime guard missing: ${token}`);

requireToken(planner, 'var deliverPatches = masterUpdated.PlanChanged && _master.PatchCount > 0;', 'A fresh view must not suppress patches for the shared retained master mirror.');
forbidToken(planner, 'var deliverPatches = !masterStructureChangedForView &&', 'View-local cache state must not gate global retained-master patch delivery.');

const stage92Rhi = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) || stage10Successor;
if (stage92Rhi) {
  for (const token of [
    'RhiUploadArena2D', 'CaptureSubmissionDelta(', 'AcknowledgeSubmission(',
    'EnsureJournalAppendIsSafeLocked()', 'HasUnreconstructibleStreamingStateLocked()',
    '_dependents', 'GpuStateInvalidated', 'PrepareChangedNotificationLocked()'
  ]) requireToken(rhi, token, `Stage 9.2 RHI submission-state hardening missing: ${token}`);
  forbidToken(rhi, 'RhiRegistrySubmissionLease2D', 'Stage 9.2 must not retain the old long-lived registry submission lease.');
} else {
  for (const token of [
    'internal ref struct RhiRegistrySubmissionLease2D',
    'internal RhiRegistrySubmissionLease2D BeginSubmission(',
    'System.Threading.Monitor.Enter(_gate);',
    'System.Threading.Monitor.Exit(_gate);',
    'ThrowIfSubmissionActiveLocked();',
    'private RhiResourceHandle2D CreateLocked(',
    '_submissionOwnerThreadId',
    'if (_notificationDepth != 0 && _notificationOwnerThreadId == Environment.CurrentManagedThreadId)'
  ]) requireToken(rhi, token, `Borrowed RHI submission-state hardening missing: ${token}`);
}
requireToken(rhi, 'binding.Offset > buffer.SizeInBytes - binding.Size', 'Uniform binding range validation must be integer-overflow-safe.');
requireToken(rhiDescriptors, 'Offset > stride - SizeInBytes', 'Vertex attribute range validation must be integer-overflow-safe.');
for (const token of [
  'sourceOffset > sourceDescriptor.SizeInBytes - size',
  'offset > descriptor.SizeInBytes - size',
  '((long)firstIndex + indexCount) * indexSize'
]) requireToken(rhiCommands, token, `RHI command range validation hardening missing: ${token}`);
requireToken(dynamicBuffer, 'localOffset > _bytesPerFrame - data.Length', 'Dynamic RHI ring range validation must be integer-overflow-safe.');
requireToken(gl, 'update.Offset > buffer.Descriptor.SizeInBytes - update.Length', 'OpenGL streaming update validation must be integer-overflow-safe.');
for (const token of ['CreateRenderPipeline', 'CreateBindGroup', 'CreateRenderTarget']) {
  const start = rhi.indexOf(`public RhiResourceHandle2D ${token}`);
  const end = rhi.indexOf('\n    public ', start + 1);
  const body = rhi.slice(start, end < 0 ? rhi.length : end);
  requireToken(body, 'CreateLocked(', `${token} validation + creation must be atomic under the registry lock.`);
}
for (const [name, source] of [['OpenGL', gl], ['WebGL2', webgl]]) {
  if (stage92Rhi) {
    requireToken(source, 'CaptureSubmissionDelta(', `${name} backend must capture an owned Stage 9.2 submission delta.`);
    requireToken(source, 'AcknowledgeSubmission(', `${name} backend must ACK successful Stage 9.2 submission payloads.`);
    forbidToken(source, 'registry.BeginSubmission(', `${name} backend must not retain the old borrowed submission lease.`);
  } else {
    requireToken(source, 'registry.BeginSubmission(', `${name} backend must consume borrowed registry state under a submission lease.`);
    requireToken(source, 'using var submission =', `${name} backend must deterministically release the submission lease.`);
  }
  forbidToken(source, 'registry.Serial != _registrySerial', `${name} must not rely on a post-submit serial race check.`);
}

for (const token of [
  'var spritesReleased = false;',
  'var worldReleased = false;',
  'rollbackErrors.Insert(0, releaseError);',
  'var componentsClaimed = false;',
  'var spritesClaimed = false;',
  'var physicsClaimed = false;',
  'if (worldOwner == 0)\n                Advanced.World.ClaimOwnership();',
  'EnsureSimulationOwner();'
]) requireToken(engine, token, `Transactional Engine2D ownership unit hardening missing: ${token}`);
forbidToken(engine, 'TryReleaseAfterFailedClaim', 'Failed claims must not silently swallow rollback failures.');

for (const token of [
  'if (surface.Surface.FrameSource is not null)',
  'if (surface.Simulation.IsRunning || hostSnapshot.WorkerAlive)',
  'engine.ReleaseSimulationOwnership();',
  'surface.Surface.FrameSource = Renderer;',
  'Ownership reclamation is independent from GPU renderer cleanup.',
  'Engine2D surface binding disposal encountered cleanup failures.'
]) requireToken(binding, token, `Engine/Avalonia binding lifecycle hardening missing: ${token}`);
if (binding.indexOf('engine.ReleaseSimulationOwnership();') > binding.indexOf('surface.Surface.FrameSource = Renderer;')) {
  console.error('BindEngine must release the complete simulation ownership unit before exposing the renderer to the surface.');
  process.exit(1);
}

for (const token of [
  'PublishedCameraDoesNotExposeUnpublishedSimulationMutation',
  'SpriteCustomViewTracksPublishedPrimaryCameraIdentityAcrossReplacement'
]) requireToken(stage81Tests, token);
for (const token of stage92Rhi ? [
  'SubmissionCaptureOwnsPayloadWithoutHoldingRegistryLock',
  'AutomaticDynamicBufferIsStreamingAndHasNoFullManagedMirror',
  'BoundedJournalRefusesToDropUnacknowledgedStreamingWrites',
  'FrameTransactionSuppressionDoesNotHideForeignThreadMutation'
] : [
  'SubmissionLeaseFreezesBorrowedRegistryStateUntilBackendConsumptionEnds',
  'SubmissionLeaseRejectsReentrantMutationOnTheSubmissionThread',
  'FrameTransactionSuppressionDoesNotHideForeignThreadMutation'
]) requireToken(stage83Tests, token);
requireToken(stage84Tests, 'FreshViewCannotSuppressPatchForSharedRetainedMasterMirror');
for (const token of [
  'FailedOwnershipReleaseRollsBackTheWholeSimulationOwnershipUnit',
  'CompetingStoreClaimCannotLeaveHighLevelOwnershipPartiallyClaimed',
  'DelayedDestroyedGenerationCannotDeleteBindingsOfReusedWorldSlot'
]) requireToken(stage85Tests, token);
requireToken(rhiCommandTests, 'BufferSliceRangeValidationCannotBeBypassedByIntegerOverflow');
requireToken(rhiDescriptorTests, 'VertexAttributeRangeValidationCannotBeBypassedByIntegerOverflow');
requireToken(rhiRegistryTests, 'UniformBindingRangeValidationCannotBeBypassedByIntegerOverflow');

requireToken(demo68, '_scene.CapturePublishedCamera()', 'The systems demo must follow the same published-camera rendering contract as production renderers.');
forbidToken(demo68, '_scene.Camera.CaptureSnapshot()', 'The systems demo must not demonstrate a torn camera read.');

if (!props.includes('<Avalonia2DEngineVersion>0.1.0-alpha.8.5.1</Avalonia2DEngineVersion>') && !stage92Rhi) {
  console.error('Stage 8.5.1 debug hardening requires engine version 0.1.0-alpha.8.5.1.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.5.1 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}
if (!fs.existsSync(path.join(root, 'Docs/DEBUG_AUDIT_8_5_1.md'))) {
  console.error('Stage 8.5.1 debug audit document is missing.');
  process.exit(1);
}

console.log('Stage 8.5.1 debug/correctness hardening validation passed (Avalonia 11.2.5 pinned).');
