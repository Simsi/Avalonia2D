import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Render2D/Sprites/SpriteSpatialIndex2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs',
  'src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs',
  'src/Avalonia2D.Scene/Cameras/Camera2D.cs',
  'tests/Avalonia2D.Tests/Stage61PerformanceHardeningTests.cs',
  'Docs/PERFORMANCE_HARDENING_6_1.md',
  'Demo/Avalonia2D.Demo/MainView.axaml',
  'Demo/Avalonia2D.Demo/MainView.axaml.cs'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6.1 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage6.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const store = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs'), 'utf8');
const planner = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs'), 'utf8');
const spatial = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteSpatialIndex2D.cs'), 'utf8');
const retained = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs'), 'utf8');
const camera = fs.readFileSync(path.join(root, 'src/Avalonia2D.Scene/Cameras/Camera2D.cs'), 'utf8');
const renderer = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs'), 'utf8');
const registry = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs'), 'utf8');
const demoXaml = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/MainView.axaml'), 'utf8');
const demoCode = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/MainView.axaml.cs'), 'utf8');
const demoScene = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs'), 'utf8');
const tests = fs.readFileSync(path.join(root, 'tests/Avalonia2D.Tests/Stage61PerformanceHardeningTests.cs'), 'utf8');
const spriteTypes = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs'), 'utf8');
const worldCommands = fs.readFileSync(path.join(root, 'src/Avalonia2D.Scene/World/WorldCommands2D.cs'), 'utf8');
const worldSnapshot = fs.readFileSync(path.join(root, 'src/Avalonia2D.Scene/World/WorldSnapshot2D.cs'), 'utf8');
const spriteStore = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs'), 'utf8');
const stage5AtlasDemo = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage5TextureAtlasDemo2D.cs'), 'utf8');

for (const token of [
  'PublishFromStore', 'DeltaRequiresFullRebuild', 'DeltaSpan', 'SlotToCompactIndex', 'FindWritableBuffer',
  'SpriteSpatialIndex2D', 'PlanVersion', 'SpatialCandidateCount', 'structureChanged', 'planVersion'
]) {
  if (!(store + planner + retained).includes(token)) {
    console.error(`Stage 6.1 retained CPU contract missing token: ${token}`);
    process.exit(1);
  }
}
// Stage 10.1 removes the obsolete Stage 6.1 view-patch branch. Accept either the historical
// ApplyIncremental/TryPatchView implementation or the retained master-plan successor that directly
// applies collected journals and propagates bounded PatchIndices.
const hasLegacyViewPatch = planner.includes('ApplyIncremental') && planner.includes('TryPatchView');
const hasStage101RetainedPatch = planner.includes('ApplyCollectedChanges') && planner.includes('PatchIndices') && planner.includes('MasterStructureVersion');
if (!hasLegacyViewPatch && !hasStage101RetainedPatch) {
  console.error('Stage 6.1 retained CPU contract is missing both the historical view patch path and the Stage 10.1 retained successor.');
  process.exit(1);
}
// Stage 8.2 intentionally supersedes the original per-instance-version mirror contract with
// direct K-sized patch propagation. Historical Stage 6.1 validation accepts either representation.
const hasLegacyRetainedVersions = (planner + retained).includes('InstanceVersion') && retained.includes('long[] InstanceVersions');
const hasDirectRetainedPatches = planner.includes('PatchIndices') && planner.includes('StructureVersion') &&
  retained.includes('ReadOnlySpan<int> patchIndices') && (retained.includes('DirtyIndices') || retained.includes('DirtyIndexSet2D'));
if (!hasLegacyRetainedVersions && !hasDirectRetainedPatches) {
  console.error('Stage 6.1 retained CPU contract is missing both legacy version mirrors and the Stage 8.2/9.4 direct-patch successor.');
  process.exit(1);
}

for (const token of ['Query(', 'Update(', 'Remove(', 'visitStamps']) {
  if (!spatial.includes(token)) {
    console.error(`Stage 6.1 spatial index contract missing token: ${token}`);
    process.exit(1);
  }
}
// The dictionary/reference-cell implementation was a Stage 6.1 detail, not a permanent API.
// Stage 8.2 replaces it with a flat open-addressed table while preserving persistent-grid semantics.
if (!spatial.includes('Dictionary<long, Cell>') && !spatial.includes('private sealed class CellTable')) {
  console.error('Stage 6.1 spatial index must retain either the historical dictionary grid or its Stage 8.2 flat-table successor.');
  process.exit(1);
}

for (const token of ['Pan(', 'ZoomBy(', 'ZoomAtLogicalPoint(', 'ResetView(']) {
  if (!camera.includes(token)) {
    console.error(`Stage 6.1 camera navigation API missing token: ${token}`);
    process.exit(1);
  }
}

for (const token of ['PatchedInstances', 'SpatialCandidates', 'SnapshotApplyMilliseconds', 'ViewPlanningMilliseconds', 'UploadPlanningMilliseconds']) {
  if (!spriteTypes.includes(token)) {
    console.error(`Stage 6.1 renderer statistics contract missing token: ${token}`);
    process.exit(1);
  }
}

const sceneSources = [camera, worldCommands, worldSnapshot];
for (const source of sceneSources) {
  if (/(?<![\w.:])Math\.(Max|Min|Clamp|Abs|Round|Floor|Ceiling|Sqrt|Pow|Log|Exp|Sin|Cos|Tan)\s*\(/m.test(source)) {
    console.error('Unqualified Math.* call remains inside Avalonia2D.Scene and can bind to Avalonia2D.Scene.Math.');
    process.exit(1);
  }
}
if (!stage5AtlasDemo.includes('return (sector % 6) switch')) {
  console.error('Stage 5 atlas HSV switch expression is missing the required modulo parentheses.');
  process.exit(1);
}
if (!spriteStore.includes('snapshot = default;\n        if (!handle.IsValid || !TryGetSlot(handle.Index, out snapshot)) return false;')) {
  console.error('SpriteSnapshotBuffer2D.TryGet does not definitely assign its out snapshot before short-circuiting.');
  process.exit(1);
}

if (registry.includes('new RhiBufferUpdate2D(destinationOffset, data.ToArray()')) {
  console.error('RHI WriteBuffer still clones every partial update payload.');
  process.exit(1);
}
const hasLegacyRetainedRange = registry.includes('new RhiBufferUpdate2D(destinationOffset, entry.Data, destinationOffset, data.Length)');
const hasStage92StagingUpload = registry.includes('_uploadArena.Copy(data)') && registry.includes('RhiResourceResidency2D.Streaming');
if (!hasLegacyRetainedRange && !hasStage92StagingUpload) {
  console.error('RHI WriteBuffer is missing both the legacy retained backing range and the Stage 9.2 bounded staging successor.');
  process.exit(1);
}

for (const token of ['WorkloadPicker', 'DirtyPicker', 'AnimationToggle', 'Reset camera', 'WASD', 'Mouse wheel']) {
  if (!(demoXaml + demoCode).includes(token)) {
    console.error(`Stage 6.1 flexible demo contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['UpdateInteractiveCamera', 'ZoomAtLogicalPoint', 'ActiveSpriteCount', 'DirtySpriteLimit']) {
  if (!demoScene.includes(token)) {
    console.error(`Stage 6.1 interactive demo implementation missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['SpritePublicationPatchesDirtySlotsWithoutMutatingLeasedSnapshot', 'RetainedPlannerPatchesOneVisibleSpriteAndReusesStaticPlan', 'CursorAnchoredZoomPreservesWorldPointUnderPointer']) {
  if (!tests.includes(token)) {
    console.error(`Stage 6.1 test contract missing: ${token}`);
    process.exit(1);
  }
}

for (const forbidden of ['Canvas2D', 'SoftwareRenderer', 'WebGL1', 'Object3D']) {
  if ((planner + renderer + spatial).includes(forbidden)) {
    console.error(`Stage 6.1 render path contains forbidden fallback/3D token: ${forbidden}`);
    process.exit(1);
  }
}

console.log('Stage 6.1 performance-hardening and interactive-demo contract validation passed.');
