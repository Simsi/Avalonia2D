import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs',
  'src/Avalonia2D.Scene/Composition/ComponentWorld2D.cs',
  'src/Avalonia2D.Resources/Assets/StableAssetReference2D.cs',
  'src/Avalonia2D.Serialization/SceneSerialization2D.cs',
  'src/Avalonia2D.Core/Diagnostics/Profiling/FrameProfiler2D.cs',
  'src/Avalonia2D.Core/Diagnostics/Profiling/RuntimeHealthMonitor2D.cs',
  'src/Avalonia2D.Core/Diagnostics/EngineDiagnosticBundle2D.cs',
  'src/Avalonia2D.Editor/Tooling/EditorSession2D.cs',
  'src/Avalonia2D.Editor/Tooling/EditorAssetBrowser2D.cs',
  'src/Avalonia2D.Editor/Tooling/EditorAssetImportService2D.cs',
  'src/Avalonia2D.Editor/Tooling/EngineEditorPanel2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage70SystemsDemo2D.cs',
  'tests/Avalonia2D.Tests/Stage70PhysicsSerializationEditorTests.cs',
  'tests/Avalonia2D.Tests/Stage70ProductionHardeningTests.cs',
  'Docs/PHYSICS_COMPONENTS_SERIALIZATION_EDITOR_7_0.md',
  'Docs/PUBLIC_API_7_0.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) { console.error(`Missing Stage 7.0 files:\n${missing.join('\n')}`); process.exit(1); }

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage68.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const physics = read('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs');
const physicsTypes = read('src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs');
const physicsComponents = read('src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs');
const components = read('src/Avalonia2D.Scene/Composition/ComponentWorld2D.cs');
const world = read('src/Avalonia2D.Scene/World/World2D.cs');
const serialization = read('src/Avalonia2D.Serialization/SceneSerialization2D.cs');
const stableAssets = read('src/Avalonia2D.Resources/Assets/StableAssetReference2D.cs');
const legacyEngineFile = path.join(root, 'src/Avalonia2D.Engine/EngineWorld2D.cs');
const modernEngineFile = path.join(root, 'src/Avalonia2D.Engine/Engine2D.cs');
if (!fs.existsSync(legacyEngineFile) && !fs.existsSync(modernEngineFile)) {
  console.error('Stage 7.0+ requires a high-level engine facade (legacy EngineWorld2D or successor Engine2D).');
  process.exit(1);
}
const engine = fs.existsSync(legacyEngineFile)
  ? fs.readFileSync(legacyEngineFile, 'utf8')
  : [
      read('src/Avalonia2D.Engine/Engine2D.cs'),
      read('src/Avalonia2D.Engine/Entity2D.cs'),
      read('src/Avalonia2D.Engine/EngineAdvanced2D.cs'),
      read('src/Avalonia2D.Engine/Components/BuiltInComponents2D.cs')
    ].join('\n');
const profiler = read('src/Avalonia2D.Core/Diagnostics/Profiling/FrameProfiler2D.cs');
const health = read('src/Avalonia2D.Core/Diagnostics/Profiling/RuntimeHealthMonitor2D.cs');
const diagnostics = read('src/Avalonia2D.Core/Diagnostics/EngineDiagnosticBundle2D.cs');
const registry = read('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs');
const editor = read('src/Avalonia2D.Editor/Tooling/EditorSession2D.cs');
const assetBrowser = read('src/Avalonia2D.Editor/Tooling/EditorAssetBrowser2D.cs');
const assetImporter = read('src/Avalonia2D.Editor/Tooling/EditorAssetImportService2D.cs');
const editorPanel = read('src/Avalonia2D.Editor/Tooling/EngineEditorPanel2D.cs');
const demo = read('Demo/Avalonia2D.Demo/Scenes/Stage70SystemsDemo2D.cs');
const demoView = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const tests = read('tests/Avalonia2D.Tests/Stage70PhysicsSerializationEditorTests.cs') + '\n' + read('tests/Avalonia2D.Tests/Stage70ProductionHardeningTests.cs');
const packages = read('Directory.Packages.props');
const props = read('Directory.Build.props');
const physicsProject = read('src/Avalonia2D.Physics/Avalonia2D.Physics.csproj');
const serializationProject = read('src/Avalonia2D.Serialization/Avalonia2D.Serialization.csproj');
const engineProject = read('src/Avalonia2D.Engine/Avalonia2D.Engine.csproj');
const editorProject = read('src/Avalonia2D.Editor/Avalonia2D.Editor.csproj');

const stage97BroadPhasePath = path.join(root, 'src/Avalonia2D.Physics/Dynamics/PhysicsBroadPhaseTree2D.cs');
const stage97CollisionPath = path.join(root, 'src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs');
const hasStage97Physics = fs.existsSync(stage97BroadPhasePath) && fs.existsSync(stage97CollisionPath);
if (hasStage97Physics) {
  const broadPhase = fs.readFileSync(stage97BroadPhasePath, 'utf8');
  const collision = fs.readFileSync(stage97CollisionPath, 'utf8');
  for (const token of ['BuildContacts', 'SolveVelocity', 'SolvePosition', 'UpdateSleep', 'Raycast', 'OverlapAabb', 'ReleaseOwnership', 'ClaimOwnership', 'PublishStatistics', 'CaptureStatistics', '_statisticsSequence']) {
    if (!physics.includes(token)) { console.error(`Stage 7.0+ native Physics2D contract missing: ${token}`); process.exit(1); }
  }
  for (const token of ['Insert(', 'Remove(', 'Update(', 'Query(', 'RayQuery(']) {
    if (!broadPhase.includes(token)) { console.error(`Stage 9.7 retained broad-phase successor missing: ${token}`); process.exit(1); }
  }
  for (const token of ['TryCollide', 'CircleCircle', 'CirclePolygon', 'PolygonPolygon', 'Capsule']) {
    if (!collision.includes(token)) { console.error(`Stage 9.7 collision successor missing: ${token}`); process.exit(1); }
  }
} else {
  for (const token of ['CircleCircle', 'BoxBox', 'CircleBox', 'BuildContacts', 'AddToSweep', 'RemoveFromSweep', 'SolveVelocity', 'SolvePosition', 'UpdateSleep', 'Raycast', 'OverlapAabb', 'ReleaseOwnership', 'ClaimOwnership', 'PublishStatistics', 'CaptureStatistics', '_statisticsSequence']) {
    if (!physics.includes(token)) { console.error(`Stage 7.0 native Physics2D contract missing: ${token}`); process.exit(1); }
  }
}
if (!physicsTypes.includes('PublishedNodeTransforms')) { console.error('Stage 7.0 physics statistics must expose PublishedNodeTransforms.'); process.exit(1); }
for (const token of ['public bool IsAlive(PhysicsBodyHandle2D handle)', 'public PhysicsBodyDescriptor2D GetDescriptor', 'public int OverlapAabb', 'public bool Raycast']) {
  if (!physics.includes(token)) { console.error(`Stage 7.0 physics ownership/query hardening missing: ${token}`); process.exit(1); }
}
if (!hasStage97Physics) {
  for (const token of ['var sourceOptions = options ?? new PhysicsWorldOptions2D()', 'public int Count { get { EnsureOwner();']) {
    if (!physics.includes(token)) { console.error(`Stage 7.0 physics ownership/query hardening missing: ${token}`); process.exit(1); }
  }
  const buildContactsStart = physics.indexOf('private int BuildContacts()');
  const buildContactsEnd = physics.indexOf('private bool TryCollide', buildContactsStart);
  const buildContactsBody = buildContactsStart >= 0 && buildContactsEnd > buildContactsStart ? physics.slice(buildContactsStart, buildContactsEnd) : '';
  if (!buildContactsBody || buildContactsBody.includes('_sweepCount = 0') || buildContactsBody.includes('AddToSweep(')) {
    console.error('Stage 7.0 broad phase must retain sweep membership/order across fixed steps instead of rebuilding the active-body array every frame.'); process.exit(1);
  }
} else if (!physics.includes('_broadPhase') || !physics.includes('PhysicsBroadPhaseTree2D')) {
  console.error('Stage 9.7 successor must keep retained broad-phase state in PhysicsWorld2D.'); process.exit(1);
}
for (const token of ['PhysicsBodyType2D', 'ColliderShapeKind2D', 'PhysicsMaterial2D', 'PhysicsContactPhase2D', 'PhysicsWorldOptions2D']) {
  if (!physicsTypes.includes(token)) { console.error(`Stage 7.0 physics type contract missing: ${token}`); process.exit(1); }
}
for (const forbidden of ['Jitter', 'Box2D.NetStandard', 'Farseer', 'VelcroPhysics', 'BEPU']) {
  if ((physics + physicsTypes + physicsProject).includes(forbidden)) { console.error(`Stage 7.0 Physics2D must not wrap an external/3D physics engine: ${forbidden}`); process.exit(1); }
}
for (const token of ['ComponentTypeId2D', 'ComponentChangeReadResult2D', 'Store<T>', '_sparse', '_changeJournal', 'RecordChange', 'ReadChanges<T>', 'CopyNodes', 'GetChangeVersion<T>', 'SynchronizeLifetime', 'Serialize(NodeHandle2D', 'Deserialize(NodeHandle2D', 'ValidateSerialized', 'OwnerThreadId', 'ReleaseOwnership', 'ClaimOwnership', 'EnsureOwnerThread']) {
  if (!components.includes(token)) { console.error(`Stage 7.0 component-store contract missing: ${token}`); process.exit(1); }
}
if (components.includes('public ref T Get<T>') || components.includes('public ref T Set<T>') || components.includes('public ref T Add<T>')) {
  console.error('Stage 7.0 public component mutation must not bypass tracked Set/Add semantics through ref returns.'); process.exit(1);
}
for (const token of ['StructureVersion', '_structureVersion++']) {
  if (!world.includes(token)) { console.error(`Stage 7.0 structural lifetime contract missing: ${token}`); process.exit(1); }
}
for (const token of ['GetChangeVersion<PhysicsBodyComponent2D>', 'ReadChanges<PhysicsBodyComponent2D>', '_observedComponentVersion', '_applied', 'PhysicsComponentSynchronizationStatistics2D', 'FullSynchronize', 'HistoryGap', 'SynchronizeLifetime', 'PublishStatistics', 'CaptureStatistics', '_statisticsSequence']) {
  if (!physicsComponents.includes(token)) { console.error(`Stage 7.0 incremental physics-component synchronization missing: ${token}`); process.exit(1); }
}
for (const token of ['ISceneMigration2D', 'SceneMigrationRegistry2D', 'SceneLoadMode2D', 'ReplaceChildren', 'Avalonia2D.Scene', 'Avalonia2D.Prefab', 'Prefab2D', 'public void Save(Stream destination', 'public static Prefab2D Load(Stream source)', 'ValidateDocument(rootNode, components, assets, mode)', 'ReadSerializedComponent', 'ReadAssetReference', 'components.ValidateSerialized']) {
  if (!serialization.includes(token)) { console.error(`Stage 7.0 serialization/prefab contract missing: ${token}`); process.exit(1); }
}
if (!serialization.includes('assets?.Clear();')) { console.error('Stage 7.0 ReplaceChildren loading must reset stable asset aliases.'); process.exit(1); }
for (const token of ['StableAssetReference2D', 'AssetContentId2D?', 'ResourceKey2D']) {
  if (!stableAssets.includes(token)) { console.error(`Stage 7.0 stable asset-reference contract missing: ${token}`); process.exit(1); }
}
const modernPublicApi = engine.includes('public sealed class Engine2D');
const highLevelTokens = modernPublicApi
  ? ['Engine2D', 'CreateEntity', 'AddSprite', 'DestroyEntity', 'ReleaseSimulationOwnership', 'ClaimSimulationOwnership', 'Components.ReleaseOwnership', 'Components.ClaimOwnership', 'PhysicsComponents', 'Serializer']
  : ['EngineWorld2D', 'CreateEntity', 'CreateSprite', 'DestroyEntity', 'ReleaseSimulationOwnership', 'ClaimSimulationOwnership', 'Components.ReleaseOwnership', 'Components.ClaimOwnership', 'PhysicsComponents', 'Serializer'];
for (const token of highLevelTokens) {
  if (!engine.includes(token)) { console.error(`Stage 7.0+ high-level engine API missing: ${token}`); process.exit(1); }
}
for (const token of ['CpuP50Milliseconds', 'CpuP95Milliseconds', 'CpuP99Milliseconds', 'GpuP50Milliseconds', 'GpuP95Milliseconds', 'GpuP99Milliseconds', 'ManagedAllocatedBytesAverage', 'MaximumCommands', 'CpuP50Passed', 'CpuP99Passed', 'GpuP50Passed', 'GpuP99Passed', 'CommandsPassed', 'PerformanceBudget2D']) {
  if (!profiler.includes(token)) { console.error(`Stage 7.0 profiling/budget contract missing: ${token}`); process.exit(1); }
}
for (const token of ['ContextResetCount', 'ResizeCount', 'PerformanceBudgetFailures', 'ObserveFrame', 'ObserveBudget']) {
  if (!health.includes(token)) { console.error(`Stage 7.0 runtime health contract missing: ${token}`); process.exit(1); }
}
for (const token of ['Avalonia2D.Diagnostics', 'engineVersion', 'exceptionStackTrace', 'AddException', 'writer.WriteStartObject("exception")']) {
  if (!diagnostics.includes(token)) { console.error(`Stage 7.0 diagnostic-bundle contract missing: ${token}`); process.exit(1); }
}
for (const token of ['CaptureStatistics', 'RhiResourceRegistrySnapshot2D', 'retainedCpuBytes']) {
  if (!registry.includes(token)) { console.error(`Stage 7.0 RHI inspection contract missing: ${token}`); process.exit(1); }
}
const captureStats = registry.slice(registry.indexOf('public RhiResourceRegistrySnapshot2D CaptureStatistics'), registry.indexOf('public void Dispose'));
if (captureStats.includes('new int[')) { console.error('Stage 7.0 RHI statistics query reintroduced an avoidable temporary counter allocation.'); process.exit(1); }
for (const token of ['EditorCommandStack2D', 'CaptureHierarchy', 'SetTransform', 'SetParent', 'CapturePrefab', 'ValidateScene', 'WriteDiagnosticBundle', 'EditorDebugDraw2D']) {
  if (!editor.includes(token)) { console.error(`Stage 7.0 editor/toolchain contract missing: ${token}`); process.exit(1); }
}
for (const token of ['EditorAssetBrowser2D', 'StableAssetReference2D', 'Capture()', 'Set(', 'Remove(']) {
  if (!assetBrowser.includes(token)) { console.error(`Stage 7.0 asset-browser contract missing: ${token}`); process.exit(1); }
}
for (const token of ['EditorAssetImportService2D', 'ImportAsync<T>', 'ReloadAsync<T>', '_manager.LoadAsync<T>', '_manager.GetInfo(handle)', 'StableAssetReference2D', '_manager.Release(handle)', '_manager.Invalidate(key)']) {
  if (!assetImporter.includes(token)) { console.error(`Stage 7.0 editor asset-import pipeline contract missing: ${token}`); process.exit(1); }
}
for (const token of ['CreateEntity(false)', 'CreateEntity(true)', 'ApplyInspector', 'SetParent', 'SetTransform', 'SetName', 'SetEnabled', 'ValidateScene', 'ApplyAsset', 'RemoveAsset']) {
  if (!editorPanel.includes(token)) { console.error(`Stage 7.0 live editor panel contract missing: ${token}`); process.exit(1); }
}
for (const token of ['96', 'PhysicsWorld2D', 'PhysicsBodyComponent2D', 'SceneSerializer2D', 'StableAssetReference2D', 'public ComponentWorld2D Components => _components', '_resetRequested', 'ResetCore']) {
  if (!demo.includes(token)) { console.error(`Stage 7.0 demo physics/serialization showcase missing: ${token}`); process.exit(1); }
}
for (const token of ['FrameProfiler2D', 'RuntimeHealthMonitor2D', 'CaptureStatistics', 'Physics CPU', 'Component sync:', 'Context resets/resizes', '_stage70Demo.Components.ReleaseOwnership()', '_stage70Demo.Components.ClaimOwnership()']) {
  if (!demoView.includes(token)) { console.error(`Stage 7.0 demo hardening HUD missing: ${token}`); process.exit(1); }
}
for (const token of ['DenseComponentsSurviveSwapRemoveAndNodeGenerationReuse', 'PhysicsResolvesDynamicBoxAgainstStaticGroundAndPublishesOnlyMovedNode', 'PrefabFormatRoundTripsVersionedComponentPayloads', 'SceneMigrationRegistryUpgradesSequentially', 'RuntimeHealthCountsContextResetResizeAndBudgetFailure', 'DiagnosticBundleIsStructuredAndContainsLogs', 'PhysicsSoakRemainsFiniteAcrossRepeatedContactsAndSleepCycles', 'RhiResourceLifetimeSoakReturnsToZero', 'ComponentChangeJournalReportsOnlyMutationsAndExplicitHistoryGap', 'PhysicsComponentSynchronizationUsesMutationDeltaAfterInitialScan', 'ComponentWorldOwnershipTransfersToSimulationThreadWithoutSharedMutation', 'AppendSceneLoadPreservesExistingStableAssetAliases', 'ReplaceSceneLoadPreflightsComponentsBeforeDestroyingLiveScene']) {
  if (!tests.includes(token)) { console.error(`Stage 7.0 regression test missing: ${token}`); process.exit(1); }
}

for (const [name, project] of [['Physics', physicsProject], ['Serialization', serializationProject], ['Engine', engineProject]]) {
  if (!project.includes('<TargetFrameworks>net8.0;net8.0-browser</TargetFrameworks>')) { console.error(`${name} must remain portable across desktop and browser.`); process.exit(1); }
}
if (!editorProject.includes('<TargetFramework>net8.0</TargetFramework>') || editorProject.includes('net8.0-browser')) { console.error('Editor package must remain desktop-only; browser runtime must not depend on it.'); process.exit(1); }

const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5')) { console.error(`Stage 7.0 must remain exactly pinned to Avalonia 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`); process.exit(1); }
if (/Version="12\./.test(packages)) { console.error('Avalonia 12 is explicitly forbidden for this engine.'); process.exit(1); }
const stage70VersionMatch = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.(\d+)\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if (!stage70VersionMatch || Number(stage70VersionMatch[1]) < 7) {
  console.error('Stage 7.0 validation requires engine version 0.1.0-alpha.7.0 or a later milestone.');
  process.exit(1);
}

const productionSources = [physics, physicsTypes, physicsComponents, components, serialization, engine, editor, assetImporter].join('\n');
for (const forbidden of ['Canvas2D', 'WebGL1', 'SoftwareRenderer', 'CPU raster fallback', 'software raster fallback']) {
  if (productionSources.includes(forbidden)) { console.error(`Stage 7.0 reintroduced forbidden render fallback terminology/path: ${forbidden}`); process.exit(1); }
}
console.log('Stage 7.0 Physics2D, components/prefabs/serialization, editor/toolchain and production-hardening validation passed (Avalonia 11.2.5 pinned).');
