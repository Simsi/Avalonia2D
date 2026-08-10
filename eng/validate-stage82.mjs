import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage81.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.2 contract missing: ${token}`);
    process.exit(1);
  }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) {
    console.error(message ?? `Stage 8.2 forbidden legacy token remains: ${token}`);
    process.exit(1);
  }
};

const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const retained = read('src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs');
const spatial = read('src/Avalonia2D.Render2D/Sprites/SpriteSpatialIndex2D.cs');
const store = read('src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs');
const writer = read('src/Avalonia2D.Render2D/Sprites/SpriteMutationWriter2D.cs');
const renderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage82ZeroAllocationSpritePipelineTests.cs');
const benchmark = read('benchmarks/Avalonia2D.Benchmarks/Program.cs');
const demoScene = read('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const demoApp = read('Demo/Avalonia2D.Demo/App.axaml.cs');
const desktopDemo = read('Demo/Avalonia2D.Demo.Desktop/Program.cs');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

for (const token of [
  'int[] PatchIndices',
  'int PatchCount',
  'long StructureVersion',
  'EnsurePatchCapacity'
]) requireToken(planner, token, `Stage 8.2 direct planner patch contract missing: ${token}`);
const hasStage82ViewPatch = planner.includes('view.PatchIndices[view.PatchCount++] = output') && planner.includes('view.StructureVersion++');
const hasStage101MasterPatch = planner.includes('_master.PatchIndices[_master.PatchCount++] = output') && planner.includes('_master.StructureVersion++') && planner.includes('MasterStructureVersion');
if (!hasStage82ViewPatch && !hasStage101MasterPatch) {
  console.error('Stage 8.2 direct planner patch contract is missing both the historical per-view patch path and the Stage 10.1 retained master-plan successor.');
  process.exit(1);
}
forbidToken(planner, 'InstanceVersions', 'Stage 8.2 planner must not materialize per-visible-instance version mirrors.');
forbidToken(planner, 'InstanceVersion,', 'Stage 8.2 cached sprites must not carry retained-upload version state.');

for (const token of [
  'ReadOnlySpan<int> patchIndices',
  'BroadcastPlanChanges(',
  'state.AddDirty(patchIndices, instanceCount)',
  'state.StructureVersion != structureVersion',
  'InvalidateViewStates(viewSlot)'
]) requireToken(retained, token, `Stage 8.2 retained patch-mirror contract missing: ${token}`);
const hasStage82DirtyArrays = retained.includes('bool[] DirtyFlags') && retained.includes('int[] DirtyIndices') && retained.includes('Array.Sort(state.DirtyIndices, 0, dirtyCount)');
const hasStage94DirtyBitset = retained.includes('DirtyIndexSet2D') && retained.includes('state.Dirty.BuildRanges') && !retained.includes('Array.Sort(state.DirtyIndices');
if (!hasStage82DirtyArrays && !hasStage94DirtyBitset) {
  console.error('Stage 8.2 retained patch mirror is missing both the historical dirty arrays and the Stage 9.4 bitset successor.');
  process.exit(1);
}
forbidToken(retained, 'InstanceVersions', 'Stage 8.2 retained storage must not scan per-visible-instance versions.');
forbidToken(retained, 'ReadOnlySpan<long> versions', 'Stage 8.2 retained storage must consume direct patch indices, not version spans.');
forbidToken(retained, 'for (var i = 0; i < versions.Length; i++)', 'Stage 8.2 O(visible-N) retained version scan is forbidden.');
for (const token of ['plan.PatchIndices.AsSpan(0, plan.PatchCount)', 'plan.StructureVersion'])
  requireToken(renderer, token, `Stage 8.2 renderer does not forward direct planner patches: ${token}`);

for (const token of [
  'private sealed class CellTable',
  'private readonly CellTable _fineCells = new(256)',
  'private readonly CellTable _coarseCells = new(64)',
  'GetOrAddBucket(',
  'ProbeDistance(',
  'CellKey',
  'backward-shift deletion',
  'covered cell range actually changes'
]) requireToken(spatial, token, `Stage 8.2 allocation-stable spatial table contract missing: ${token}`);
forbidToken(spatial, 'Dictionary<long, Cell>', 'Stage 8.2 spatial index must not allocate reference cells through Dictionary<long, Cell>.');
forbidToken(spatial, 'new Cell()', 'Stage 8.2 spatial hot path must not allocate managed Cell objects.');

for (const token of [
  'public SpriteMutationWriter2D BeginMutationBatch()',
  'BeginMutationBatchCore()',
  'TrackMutation(',
  '_mutationMarks',
  '_mutationIndices',
  '_mutationKinds',
  'CommitMutationBatch(int token)',
  'Direct SpriteStore2D mutation is not allowed while SpriteMutationWriter2D is active.'
]) requireToken(store, token, `Stage 8.2 mutation-coalescing store contract missing: ${token}`);
for (const token of [
  'public ref struct SpriteMutationWriter2D',
  'SetTransform(',
  'SetPosition(',
  'SetTint(',
  'SetTransforms(ReadOnlySpan<SpriteTransformUpdate2D> updates)',
  'public void Dispose()'
]) requireToken(writer, token, `Stage 8.2 bulk mutation writer API missing: ${token}`);
if (!demoScene.includes('using var mutations = _sprites.BeginMutationBatch();') &&
    !demoScene.includes('UpdateGpuDirtyAnimationBindings()'))
  fail('Stage 8.2 primary stress demo must exercise the mutation-coalescing path or its Stage 10 GPU visual-motion successor.');

for (const token of [
  'RetainedMirrorsAccumulateDirectPatchIndicesAcrossFramesInFlight',
  'StructureVersionInvalidatesEveryFrameMirrorEvenWhenInstanceCountIsUnchanged',
  'PlannerEmitsOnlyDirectVisibleInstancePatchIndices',
  'MutationWriterCoalescesPropertyChangesToOneJournalRecordPerSprite',
  'SetTransformsCoalescesDuplicateHandles',
  'MutationWriterSteadyStateAllocatesZeroAfterScratchWarmup',
  'SpatialGridClearAndRepopulateReusesFlatCellStorage',
  'SpatialGridSteadyStateMovementAllocatesNoManagedCellObjects'
]) requireToken(tests, token, `Stage 8.2 regression coverage missing: ${token}`);
for (const token of ['RunSpriteMutationWriter', 'sprite-mutation-writer-', 'RunRetainedSpriteRateMismatch'])
  requireToken(benchmark, token, `Stage 8.2 benchmark coverage missing: ${token}`);

// Successor stages retain the Stage 8.2 architecture while advancing showcase identity/version.
if (!/(Stage 8\.(?:[2-9]|[1-9][0-9]+)|Stage 9\.(?:[2-9]|[1-9][0-9]+)|Stage 10\.)/.test(demo + '\n' + demoXaml + '\n' + demoApp)) {
  console.error('Stage 8.2+ showcase identity is stale.');
  process.exit(1);
}
if (!/avalonia2d-stage8(?:[2-9]|[1-9][0-9]+)\.jsonl/.test(desktopDemo) && !/avalonia2d-stage9[2-9]\.jsonl/.test(desktopDemo) && !/avalonia2d-stage10\.jsonl/.test(desktopDemo) && !/avalonia2d-stage11\.jsonl/.test(desktopDemo)) {
  console.error('Stage 8.2+ Desktop structured-log filename is stale.');
  process.exit(1);
}

const engineVersion = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.8\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if ((!engineVersion || Number(engineVersion[1]) < 2) && !/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) {
  console.error('Stage 8.2 requires engine version 0.1.0-alpha.8.2 or a later Stage 8.x successor.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.2 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

console.log('Stage 8.2 zero-allocation sprite pipeline validation passed (Avalonia 11.2.5 pinned).');
