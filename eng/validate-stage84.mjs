import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage83.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.4 contract missing: ${token}`);
    process.exit(1);
  }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) {
    console.error(message ?? `Stage 8.4 forbidden token present: ${token}`);
    process.exit(1);
  }
};

const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const renderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const types = read('src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage84GpuBiasedVisibilityTests.cs');
const benchmark = read('benchmarks/Avalonia2D.Benchmarks/Program.cs');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const demoApp = read('Demo/Avalonia2D.Demo/App.axaml.cs');
const demoScene = read('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs') + '\n' + read('Demo/Avalonia2D.Demo/Scenes/Stage6DemoScenes2D.cs');
const desktopDemo = read('Demo/Avalonia2D.Demo.Desktop/Program.cs');
const docs = read('Docs/GPU_BIASED_VISIBILITY_8_4.md');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

for (const token of [
  'MasterOrderState',
  'RenderChunkState',
  'RepartitionMasterChunks()',
  'RebuildChunkHierarchy()',
  'ChunkTreeBounds',
  'ChunkTreeOccupied',
  'AppendVisibleChunksFromHierarchy(view, cullBounds)',
  'UpdateChunkHierarchyLeaf(chunkIndex)',
  'RebuildChunkBatches(chunkIndex)',
  '_renderChunkTargetSize',
  '_renderChunkMaximumExtent',
  'RetainedInstanceCount',
  'SubmittedRenderChunkCount',
  'ChunkTests',
  'OutputIndexBySlot',
  '_master.PatchIndices[_master.PatchCount++] = output',
  '_master.StructureVersion++',
  'foreach (var view in _views) view.Valid = false'
]) requireToken(planner, token, `Stage 8.4 persistent master/chunk contract missing: ${token}`);

const buildStart = planner.indexOf('public SpriteRenderPlan2D BuildView(');
const buildEnd = planner.indexOf('public bool TryPickWorldPoint', buildStart);
if (buildStart < 0 || buildEnd <= buildStart) {
  console.error('Stage 8.4 could not isolate SpriteRenderPlanner2D.BuildView.');
  process.exit(1);
}
const buildView = planner.slice(buildStart, buildEnd);
for (const token of ['EnsureMasterOrder(defaultTexture)', 'AppendVisibleChunksFromHierarchy(view, cullBounds)'])
  requireToken(buildView, token, `Stage 8.4 camera view path missing retained behavior: ${token}`);
if (!buildView.includes('view.MasterPlanVersion == _master.PlanVersion') && !buildView.includes('view.MasterViewVersion == _master.ViewVersion')) {
  console.error('Stage 8.4 camera view path must retain a master-version cache guard.');
  process.exit(1);
}
for (const token of ['_spatial.Query(', 'RadixSortStrictOrder(', 'RebuildView('])
  forbidToken(buildView, token, `Stage 8.4 camera view path must not perform per-sprite visibility/order rebuild: ${token}`);

for (const token of [
  'RenderChunkTargetSize',
  'RenderChunkMaximumExtent',
  '_retainedInstances.ConfigureViewCount(1)',
  'plan.Instances.AsSpan(0, plan.RetainedInstanceCount)',
  'Prepare(\n            0,',
  'var currentBindGroup = RhiResourceHandle2D.Invalid;',
  'if (bindGroup != currentBindGroup)',
  'retainedLogicalSprites',
  'submittedRenderChunks',
  'chunkTests'
]) requireToken(renderer, token, `Stage 8.4 shared retained-renderer contract missing: ${token}`);

for (const token of ['RetainedLogicalSprites', 'RenderChunkCount', 'SubmittedRenderChunks', 'ChunkTests'])
  requireToken(types, token, `Stage 8.4 runtime statistics contract missing: ${token}`);

for (const token of [
  'CameraMotionReusesPersistentMasterOrderWithoutSortingOrInstancePatches',
  'TransformMutationPatchesMasterInstanceWithoutChangingOrderStructure',
  'OrderingMutationUsesExplicitStructuralPathAndPreservesStrictOrder',
  'SpatiallyDistantOrderedSpritesSplitIntoIndependentGpuClipChunks',
  'TransformMutationUpdatesChunkHierarchyWithoutStructuralRebuild',
  'CameraOnlyFramesAllocateNoManagedPlannerMemoryAfterChunkWarmup',
  'MultipleCamerasShareOneFrameInFlightRetainedInstanceMirror',
  'CameraPanAfterFrameMirrorWarmupUploadsNoSpriteInstanceBytes'
]) requireToken(tests, token, `Stage 8.4 regression coverage missing: ${token}`);

for (const token of [
  'RunMassiveCameraChunkCulling();',
  'sprite-camera-chunks-',
  '100_000, 250_000, 1_000_000',
  'plan.ChunkTests',
  'plan.SubmittedRenderChunkCount',
  'plan.OrderingMilliseconds'
]) requireToken(benchmark, token, `Stage 8.4 massive-camera benchmark contract missing: ${token}`);

if (!/(Stage 8\.(?:[4-9]|[1-9][0-9]+)|Stage 9\.(?:[2-9]|[1-9][0-9]+)|Stage 10\.|Stage 11\.)/.test(demo + '\n' + demoXaml + '\n' + demoApp + '\n' + demoScene)) {
  console.error('Stage 8.4+ showcase identity is stale.');
  process.exit(1);
}
requireToken(demo + '\n' + demoXaml + '\n' + demoApp + '\n' + demoScene, 'GPU-biased', 'Stage 8.4+ showcase must preserve GPU-biased visibility identity.');
for (const token of ['spriteRetained=', 'spriteChunks=', 'spriteChunkHits=', 'spriteChunkTests=', 'gpuCandidates=', 'chunkCullMs='])
  requireToken(demo, token, `Stage 8.4 structured chunk diagnostic missing: ${token}`);
if (!/avalonia2d-stage8(?:[4-9]|[1-9][0-9]+)\.jsonl/.test(desktopDemo) && !/avalonia2d-stage9[2-9]\.jsonl/.test(desktopDemo) && !/avalonia2d-stage10\.jsonl/.test(desktopDemo) && !/avalonia2d-stage11\.jsonl/.test(desktopDemo)) {
  console.error('Stage 8.4+ Desktop structured-log filename is stale.');
  process.exit(1);
}
for (const token of ['camera-independent master order', 'persistent ordered render chunks', 'gpu-biased clipping', '100,000, 250,000 and 1,000,000'])
  requireToken(docs.toLowerCase(), token.toLowerCase(), `Stage 8.4 architecture document missing topic: ${token}`);

const engineVersion = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.8\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if ((!engineVersion || Number(engineVersion[1]) < 4) && !/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) {
  console.error('Stage 8.4 requires engine version 0.1.0-alpha.8.4 or a later Stage 8.x successor.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.4 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

console.log('Stage 8.4 GPU-biased visibility/order/massive-sprite validation passed (Avalonia 11.2.5 pinned).');
