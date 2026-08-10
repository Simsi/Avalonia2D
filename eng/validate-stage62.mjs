import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiCommandRecordingStatistics2D.cs',
  'src/Avalonia2D.Core/Hosting/SimulationHost2D.cs',
  'src/Avalonia2D.Scene/World/World2D.cs',
  'src/Avalonia2D.Scene/World/WorldSnapshot2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'tests/Avalonia2D.Tests/Stage62CoreSimulationTests.cs',
  'Docs/CORE_SIMULATION_HARDENING_6_2.md',
  '.github/workflows/validate.yml'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6.2 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage61.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const rhi = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs'), 'utf8');
const surface = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/RenderSurface2D.cs'), 'utf8');
const simulation = fs.readFileSync(path.join(root, 'src/Avalonia2D.Core/Hosting/SimulationHost2D.cs'), 'utf8');
const control = fs.readFileSync(path.join(root, 'src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs'), 'utf8');
const world = fs.readFileSync(path.join(root, 'src/Avalonia2D.Scene/World/World2D.cs'), 'utf8');
const worldSnapshot = fs.readFileSync(path.join(root, 'src/Avalonia2D.Scene/World/WorldSnapshot2D.cs'), 'utf8');
const planner = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs'), 'utf8');
const renderer = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs'), 'utf8');
const store = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs'), 'utf8');
const demo = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs'), 'utf8');
const packages = fs.readFileSync(path.join(root, 'Directory.Packages.props'), 'utf8');
const tests = fs.readFileSync(path.join(root, 'tests/Avalonia2D.Tests/Stage62CoreSimulationTests.cs'), 'utf8');

for (const forbidden of ['object? Payload', 'List<RhiCommand2D>', 'HashSet<RhiResourceHandle2D>', 'Dictionary<int, RhiBufferSlice2D>', 'ToImmutableArray()']) {
  if (rhi.includes(forbidden)) {
    console.error(`Stage 6.2 RHI recorder still contains allocation/boxing path: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of ['public ref struct RhiRenderPassEncoder2D', 'public void Reset()', 'RhiCommand2D[] _commands', 'RhiResourceHandle2D[] _references', 'DrawCallCount', 'RenderPassCount']) {
  if (!rhi.includes(token)) {
    console.error(`Stage 6.2 typed reusable command recorder missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['readonly RhiCommandEncoder2D _encoder', '_encoder.Reset()', 'GC.GetAllocatedBytesForCurrentThread', 'RhiCommandRecordingStatistics2D']) {
  if (!surface.includes(token)) {
    console.error(`Stage 6.2 render-surface allocation telemetry missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['SimulationExecutionMode2D', 'DedicatedThread', 'OperatingSystem.IsBrowser()', 'Thread(WorkerMain)', 'WorkerShutdownTimeoutMilliseconds', 'SimulationFaultedEventArgs2D']) {
  if (!simulation.includes(token)) {
    console.error(`Stage 6.2 simulation worker contract missing token: ${token}`);
    process.exit(1);
  }
}
if (!control.includes('if (Simulation.RequiresHostAdvance) Simulation.Advance();')) {
  console.error('Avalonia host still advances dedicated simulation from the UI timer.');
  process.exit(1);
}
if (control.includes('Interval = TimeSpan.FromMilliseconds(4)')) {
  console.error('Legacy 4 ms UI DispatcherTimer wake-up remains.');
  process.exit(1);
}
for (const token of ['_dirtyWorldSlots', '_snapshotDirtySlots', 'MarkWorldDirty(index)', 'MarkSnapshotDirty(index)', 'if (_dirtyWorldCount == 0) return;', '_lastPublishedChangeVersion', 'PublishPatches']) {
  if (!world.includes(token)) {
    console.error(`Stage 6.2 incremental World2D transform contract missing token: ${token}`);
    process.exit(1);
  }
}

for (const token of ['WorldSnapshotPatch2D', 'PendingPatchIndexBySlot', 'QueuePatches', 'ApplyPendingPatches', 'PublishInitial', 'PublishPatches', 'WorldSnapshotChange2D', 'ReadChangedSlotsSince', '_renderChangeHistoryFloorPublicationVersion']) {
  if (!worldSnapshot.includes(token)) {
    console.error(`Stage 6.2 patch-only immutable world publication missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['_nodeHeadBySlot', '_spriteNodeNext', 'RefreshSpritesForWorldSlot', 'ApplyPendingWorldChanges', 'RefreshNodeAttachedSprite', 'ReadWorldChangedSlots', 'ApplyWorldChangedSlots', 'LastWorldLookupSlotCount']) {
  if (!planner.includes(token)) {
    console.error(`Stage 6.2 node→sprite reverse dependency contract missing token: ${token}`);
    process.exit(1);
  }
}

if (!renderer.includes('_planner.BeginFrame(in worldSnapshot)') || renderer.includes('_planner.BeginFrame(sceneSnapshot.World.Span')) {
  console.error('Production sprite renderer must consume WorldSnapshotLease2D deltas instead of rescanning World.Span on every publication.');
  process.exit(1);
}

if (planner.includes('BuildLegacy') || planner.includes('_legacyEntries')) {
  console.error('Legacy dense planner path remains in the production planner.');
  process.exit(1);
}
for (const token of ['ConcurrentQueue<SpriteStoreCommand2D>', 'SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D>', 'FlushCommands(', 'EnqueueSetTransform']) {
  if (!store.includes(token)) {
    console.error(`Stage 6.2 sprite ownership/mutation contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['NodeAttachedIncremental', 'CreateNodeGroups']) {
  if (!demo.includes(token)) {
    console.error(`Stage 6.2 showcase workload missing token: ${token}`);
    process.exit(1);
  }
}
if (!demo.includes('SetTransforms(_transformUpdates.AsSpan') &&
    !demo.includes('BeginMutationBatch()') &&
    !demo.includes('UpdateGpuDirtyAnimationBindings()')) {
  console.error('Stage 6.2 showcase must retain a high-throughput dynamic sprite workload (bulk mutation writer or successor GPU visual motion).');
  process.exit(1);
}
for (const token of ['MovingOneWorldNodePatchesOnlyItsAttachedSprites', 'WorldRenderChangeJournalAggregatesSkippedPublications', 'NestedDirtyRootsCollapseToHighestChangedAncestor', 'DedicatedSimulationCanStopFromItsOwnFixedUpdateCallback', 'WorldTransformUpdateTouchesAffectedSubtreeNotUnrelatedSibling', 'LeasedWorldSnapshotRemainsImmutableWhilePatchBuffersCatchUp', 'CommandRecorderReusesStorageAndHasNoBoxedPayloadProperty']) {
  if (!tests.includes(token)) {
    console.error(`Stage 6.2 regression test missing: ${token}`);
    process.exit(1);
  }
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || avaloniaVersions.some(version => !version.startsWith('11.'))) {
  console.error(`Avalonia major-version policy violated: ${avaloniaVersions.join(', ') || 'no Avalonia versions found'}`);
  process.exit(1);
}
if (!avaloniaVersions.every(version => version === '11.2.5')) {
  console.error(`Stage 6.2 delivery must remain pinned to Avalonia 11.2.5: ${avaloniaVersions.join(', ')}`);
  process.exit(1);
}

console.log('Stage 6.2 core/RHI and simulation-hardening contract validation passed (Avalonia 11.2.5 pinned).');
