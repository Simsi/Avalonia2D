import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage70.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const requireToken = (text, token, message) => { if (!text.includes(token)) { console.error(message ?? `Debug hardening contract missing: ${token}`); process.exit(1); } };

const physics = read('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs');
const physicsCollisionPath = path.join(root, 'src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs');
const physicsCollision = fs.existsSync(physicsCollisionPath) ? fs.readFileSync(physicsCollisionPath, 'utf8') : physics;
const physicsComponents = read('src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs');
const assets = read('src/Avalonia2D.Resources/Assets/AssetManager2D.cs');
const assetProviders = read('src/Avalonia2D.Resources/Assets/AssetProviders2D.cs');
const serialization = read('src/Avalonia2D.Serialization/SceneSerialization2D.cs');
const simulation = read('src/Avalonia2D.Core/Hosting/SimulationHost2D.cs');
const surface = read('src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs');
const profiler = read('src/Avalonia2D.Core/Diagnostics/Profiling/FrameProfiler2D.cs');
const editor = read('src/Avalonia2D.Editor/Tooling/EditorSession2D.cs');
const streaming = read('src/Avalonia2D.Render2D/Tilemaps/TilemapStreaming2D.cs');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoApp = read('Demo/Avalonia2D.Demo/App.axaml.cs');
const tests = [
  'tests/Avalonia2D.Tests/Stage70PhysicsSerializationEditorTests.cs',
  'tests/Avalonia2D.Tests/Stage66AssetsTilemapsInputTests.cs',
  'tests/Avalonia2D.Tests/SimulationHost2DTests.cs'
].map(read).join('\n');
const packages = read('Directory.Packages.props');

// Compiler-regression guards learned from the first real Windows build after Stage 7.0.
// Multiline raw strings cannot place shader content on the same line as the opening delimiter.
const managedSourceRoots = [path.join(root, 'src'), path.join(root, 'Demo')];
const csFiles = [];
const collectCs = directory => {
  for (const entry of fs.readdirSync(directory, { withFileTypes: true })) {
    const full = path.join(directory, entry.name);
    if (entry.isDirectory()) collectCs(full);
    else if (entry.isFile() && entry.name.endsWith('.cs')) csFiles.push(full);
  }
};
for (const directory of managedSourceRoots) collectCs(directory);
for (const file of csFiles) {
  const text = fs.readFileSync(file, 'utf8');
  if (/"""#version\s+300\s+es\r?\n/.test(text)) {
    console.error(`Compiler regression: invalid multiline GLSL raw-string opening in ${path.relative(root, file)}. Put the opening delimiter on its own line or use a valid verbatim string.`);
    process.exit(1);
  }
}
const componentWorld = read('src/Avalonia2D.Scene/Composition/ComponentWorld2D.cs');
const inputState = read('src/Avalonia2D.Scene/Input/InputState2D.cs');
for (const [name, text] of [['ComponentWorld2D.cs', componentWorld], ['InputState2D.cs', inputState]]) {
  if (/(^|[^:\w.])Math\.Min\(/m.test(text)) {
    console.error(`Compiler regression: ${name} must qualify System.Math.Min because Avalonia2D.Scene.Math shadows System.Math.`);
    process.exit(1);
  }
}
requireToken(componentWorld, 'namespace Avalonia2D.Scene.Composition;', 'Component composition namespace must remain compiled into Avalonia2D.Scene.');
for (const token of ['public readonly record struct SerializedComponent2D', 'public sealed class ComponentCodec2D<T>', 'public sealed class ComponentWorld2D'])
  requireToken(componentWorld, token, `Component composition public type missing: ${token}`);
const inputTypes = read('src/Avalonia2D.Scene/Input/InputTypes2D.cs');
requireToken(inputTypes, 'public enum PointerDeviceKind2D', 'PointerDeviceKind2D must remain public for the Avalonia input bridge.');

const legacyPhysicsDebug = physics.includes('RemoveContactPairsForBody') && physics.includes('PairContainsSlot');
const stage97PhysicsDebug = physics.includes('RemoveContactPairsForFixture') && physics.includes('PairContains(') && physics.includes('_manifoldCache.Remove');
if (!legacyPhysicsDebug && !stage97PhysicsDebug) throw new Error('Physics contact-pair removal hardening is missing.');
if (!physics.includes('c.Penetration = MathF.Max') && !(physics.includes('point.Penetration = MathF.Max') && physics.includes('SolvePositionPoint'))) throw new Error('Physics penetration correction hardening or Stage 10.7 point-wise successor is missing.');
if (!physics.includes('radial.LengthSquared() > 1e-12f') && !physicsCollision.includes('LengthSquared()')) throw new Error('Physics zero-length radial/normal hardening is missing.');
if (!physics.includes('if (hitNormal == Vector2.Zero) hitNormal = -localDirection') && !physicsCollision.includes('hitNormal == Vector2.Zero ? -direction : hitNormal')) throw new Error('Physics ray hit-normal fallback hardening is missing.');
if (!physics.includes('public Vector2 Gravity') || !physics.slice(physics.indexOf('public Vector2 Gravity'), physics.indexOf('public Vector2 Gravity') + 240).includes('get { EnsureOwner();')) throw new Error('Physics Gravity getter must respect owner-thread access.');
for (const token of ['public int BoundBodyCount { get { EnsureOwner();', 'public bool TryGetBody(NodeHandle2D node, out PhysicsBodyHandle2D body)', 'private void EnsureOwner()'])
  requireToken(physicsComponents, token, `Physics component ownership hardening missing: ${token}`);

for (const token of ['private sealed class PendingLoad', 'WaiterCount', 'ProducerCompleted', 'FinishWaiter', 'FinishProducer', 'importedValue = null', 'pending.Completion.Task.WaitAsync', 'ObserveAsyncDisposal', 'Synchronous asset disposal failed.'])
  requireToken(assets, token, `Asset shared-load lifecycle hardening missing: ${token}`);
requireToken(assetProviders, 'OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal', 'Desktop asset root containment must respect platform path case-sensitivity.');

for (const token of ['if (!scene.World.PublishSnapshot())', 'ValidateDocument(rootNode, components, assets, mode)', 'ReadRequiredVector', 'RequireFiniteFloat'])
  requireToken(serialization, token, `Serialization debug hardening missing: ${token}`);
if (!serialization.includes('Append would overwrite existing asset alias') &&
    !(serialization.includes('existingAssets?.TryGet(alias, out var existingReference)') && serialization.includes('existingReference != reference') && serialization.includes('conflicts with the existing stable asset reference')))
  fail('Serialization debug hardening missing: Append must reject conflicting stable asset aliases while allowing an identical successor reference.');

for (const token of ['ExecutionEnding', '_executionEndingState', 'previous simulation worker is still shutting down', 'NotifyExecutionEnding'])
  requireToken(simulation, token, `Simulation lifecycle hardening missing: ${token}`);
const cooperativeFault = simulation.indexOf('catch (Exception exception)', simulation.indexOf('private int AdvanceCore'));
const cooperativeStop = simulation.indexOf('_running = false;', cooperativeFault);
const cooperativeRethrow = simulation.indexOf('if (rethrowFault) throw;', cooperativeFault);
if (cooperativeFault < 0 || cooperativeStop < 0 || cooperativeRethrow < 0 || cooperativeStop > cooperativeRethrow) { console.error('Cooperative simulation fault must stop execution before rethrowing to the host.'); process.exit(1); }
requireToken(surface, 'LogicalViewportSize', 'Dedicated simulation must not read Avalonia Bounds directly.');
requireToken(surface, 'Simulation start failed', 'GpuSurface must surface safe simulation restart failures instead of throwing from visual-tree lifecycle.');
requireToken(demo, 'OnSimulationExecutionEnding', 'Demo must release mutable ownership when a simulation execution ends.');
requireToken(demo, 'var worldFlush = _engineScene.World.FlushCommands();', 'Demo must drain queued World2D mutations on the owning simulation thread before ownership release.');
requireToken(demo, 'var spriteFlush = _spriteDemo.Sprites.FlushCommands();', 'Demo must drain queued sprite mutations before ownership release.');
requireToken(demo, 'Demo systems initialization failed.', 'Async demo initialization failures must be caught and logged instead of escaping async void.');
requireToken(demo, 'public partial class MainView : UserControl, IDisposable', 'Demo view must own and dispose its showcase systems explicitly.');
requireToken(demo, 'GpuSurface.Surface.FrameSource = null;', 'Demo disposal must detach frame sources before destroying GPU consumers.');
requireToken(demoApp, 'desktop.Exit += (_, _) => mainView.Dispose();', 'Desktop lifetime must dispose MainView and its GPU/demo resources on application exit.');
requireToken(physicsComponents, 'value.Validate();\n            writer.WriteStartObject();', 'Physics codec must reject invalid authoring values before serialization.');

for (const token of ['GpuSampleCount', 'gpuCount == 0 ? double.NaN', 'gpuAvailable = summary.GpuSampleCount > 0'])
  requireToken(profiler, token, `GPU timer sentinel hardening missing: ${token}`);
for (const token of ['ApplyTransform', 'ApplyName', 'ApplyEnabled', 'ApplyParent', 'Scene.World.PublishSnapshot();'])
  requireToken(editor, token, `Editor publication hardening missing: ${token}`);

const updateStart = streaming.indexOf('public async ValueTask<TilemapStreamingStatistics2D> UpdateAsync');
const updateEnd = streaming.indexOf('private int ApplyPayload', updateStart);
const updateBody = updateStart >= 0 && updateEnd > updateStart ? streaming.slice(updateStart, updateEnd) : '';
if (!updateBody || updateBody.includes('.Span') || /\bSpan\s*</.test(updateBody) || /stackalloc/.test(updateBody)) {
  console.error('C# 12 compiler hardening failed: async tile streaming must not materialize ref-like Span values in the async state-machine method.'); process.exit(1);
}
requireToken(streaming, 'private int ApplyPayload(in TileChunkPayload2D payload)', 'Tile streaming Span access must be isolated in a synchronous helper.');

// Compiler-regression guards learned from the second real Windows build.
const shapeRenderer = read('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs');
const vectorRenderer = read('src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs');
const textRenderer = read('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs');
const textLayout = read('src/Avalonia2D.Render2D/Text/TextLayoutEngine2D.cs');
const postProcess = read('src/Avalonia2D.Render2D/PostProcessing/PostProcess2D.cs');
const stage6Demo = read('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs');
const stage70Demo = read('Demo/Avalonia2D.Demo/Scenes/Stage70SystemsDemo2D.cs');
const openGlPresenter = read('src/Avalonia2D.Backends.OpenGL/OpenGlSurfacePresenter2D.cs');
const webGlPresenter = read('src/Avalonia2D.Backends.WebGL/WebGlSurfacePresenter2D.cs');
const presenterContract = read('src/Avalonia2D.Avalonia/Hosting/IRenderSurfacePresenter2D.cs');
for (const [name, text] of [['ShapeRenderer2D.cs', shapeRenderer], ['VectorMeshRenderer2D.cs', vectorRenderer], ['TextRenderer2D.cs', textRenderer]]) {
  // Stage 8.5 removes redundant per-fixed-step invalidations from retained renderers. The historical
  // exact-overload guard still applies when a renderer consumes FixedUpdated; a renderer that only
  // consumes CameraPublished uses EventArgs and no longer needs the SceneFixedUpdateEventArgs2D overload.
  if (!text.includes('SceneFixedUpdateEventArgs2D e') && !text.includes('_scene.CameraPublished')) {
    console.error(`${name} must expose an exact fixed-update handler or the successor CameraPublished invalidation path.`);
    process.exit(1);
  }
}
if (/ref readonly var glyph\s*=\s*ref glyphs\[index\]/.test(textLayout) && !textLayout.includes('ReadOnlySpan<ShapedGlyph2D> glyphs')) {
  console.error('Compiler regression: ref glyph indexing is legal only after the successor layout moved the hot path to ReadOnlySpan<T>.');
  process.exit(1);
}
if (/ref RhiRenderPassEncoder2D pass/.test(postProcess) || /Record\(ref pass/.test(postProcess)) {
  console.error('Compiler regression: post-process helpers must pass the stack-only render-pass facade by value so using variables are legal.');
  process.exit(1);
}
if (/existing\.LastDesiredUpdate\s*=/.test(streaming)) {
  console.error('Compiler regression: ResidentChunk is readonly; update it with a record with-expression.');
  process.exit(1);
}
requireToken(stage6Demo, 'using Avalonia2D.Scene.World;', 'Stage6 demo must import NodeHandle2D from Avalonia2D.Scene.World.');

if (/OrthographicHeight/.test(stage70Demo)) {
  console.error('Compiler regression: Camera2D has no OrthographicHeight API; Stage70 demo must express the target world height through Camera2D.Zoom/VirtualResolution.');
  process.exit(1);
}
requireToken(stage70Demo, 'scene.Camera.Zoom = scene.Camera.VirtualResolution.Y / 520f;', 'Stage70 camera setup must use the actual Camera2D API.');
for (const token of ['Dispatcher.UIThread.CheckAccess()', 'Dispatcher.UIThread.Post(_requestRenderOnUiThread, DispatcherPriority.Render)', 'private void RequestRenderOnUiThread()', 'Interlocked.CompareExchange(ref _renderRequestScheduled, 1, 0)'])
  requireToken(openGlPresenter, token, `OpenGL presenter cross-thread render invalidation hardening missing: ${token}`);
for (const token of ['ApplyRenderRequestOnUiThread', 'Interlocked.CompareExchange(ref _invalidateScheduled, 1, 0)', 'Volatile.Write(ref _renderPending, true)'])
  requireToken(webGlPresenter, token, `WebGL presenter cross-thread render invalidation hardening missing: ${token}`);
requireToken(presenterContract, 'Implementations must accept calls from non-UI simulation threads', 'Presenter RequestRender contract must explicitly remain cross-thread safe.');

for (const token of [
  'PhysicsRaycastStartingInsideColliderReturnsFiniteNormal',
  'DestroyBodyEndsOnlyItsContactsAndPreservesUnrelatedPairHistory',
  'CancelledOnlySharedLoadIsTrimmedAfterProducerCompletes',
  'ImportedDisposableIsReleasedWhenManagerDiesBeforeCacheCommit',
  'ThrowingAssetDisposalDoesNotAbortBudgetEviction',
  'CooperativeStopRaisesExecutionEndingExactlyOnceAndAllowsRestart',
  'CooperativeFaultStopsExecutionAndRaisesEndingBeforeRethrow',
  'ProfilerDoesNotTreatUnavailableGpuTimerAsFastGpu',
  'SceneSavePublishesLatestAuthoringMutations',
  'SceneSaveRejectsInvalidPhysicsAuthoringBeforeWritingPayload',
  'PrefabCaptureAndInstantiatePublishLatestAuthoringState'
]) requireToken(tests, token, `Debug regression test missing: ${token}`);

const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Debug pass must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`); process.exit(1);
}
console.log('Control debug-hardening validation passed (Avalonia 11.2.5 pinned).');
