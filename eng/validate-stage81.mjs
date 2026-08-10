import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-debugpass.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.1 contract missing: ${token}`);
    process.exit(1);
  }
};

const store = read('src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs');
const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const renderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const scene = read('src/Avalonia2D.Scene/Scene2D.cs');
const world = read('src/Avalonia2D.Scene/World/World2D.cs');
const rhiStats = read('src/Avalonia2D.Graphics/Rhi/RhiSubmission2D.cs');
const frameStats = read('src/Avalonia2D.Graphics/RenderFrameStatistics2D.cs');
const simulation = read('src/Avalonia2D.Core/Hosting/SimulationHost2D.cs');
const profiler = read('src/Avalonia2D.Core/Diagnostics/Profiling/FrameProfiler2D.cs');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const demoApp = read('Demo/Avalonia2D.Demo/App.axaml.cs');
const desktopDemo = read('Demo/Avalonia2D.Demo.Desktop/Program.cs');
const tests = read('tests/Avalonia2D.Tests/Stage81CpuHotPathTests.cs');
const benchmark = read('benchmarks/Avalonia2D.Benchmarks/Program.cs');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

for (const token of [
  'SpriteSnapshotChange2D[] _renderChanges',
  'ReadChangesSince(',
  'AppendRenderChanges(publicationVersion, publicationDelta, fullDelta)',
  '_renderChangeHistoryFloorPublicationVersion'
]) requireToken(store, token, `Stage 8.1 sprite render-publication journal missing: ${token}`);

for (const token of [
  'ReadSpriteChanges(in snapshot)',
  'CollectSpriteChanges(_spriteChangedRecords.AsSpan(0, read.Count))',
  'ApplyCollectedChanges(in snapshot)',
  'LastSpriteSkippedPublications',
  'LastSpriteHistoryGap',
  'LastSpriteFullRebuild'
]) requireToken(planner, token, `Stage 8.1 skipped-publication planner path missing: ${token}`);

const applyStart = planner.indexOf('public void ApplySnapshot(in SpriteSnapshotLease2D snapshot)');
const applyEnd = planner.indexOf('public SpriteRenderPlan2D BuildView', applyStart);
const applyBody = applyStart >= 0 && applyEnd > applyStart ? planner.slice(applyStart, applyEnd) : '';
if (!applyBody) {
  console.error('Stage 8.1 could not locate SpriteRenderPlanner2D.ApplySnapshot.');
  process.exit(1);
}
if (applyBody.includes('snapshot.PublicationVersion == _appliedSpritePublicationVersion + 1')) {
  console.error('Stage 8.1 regression: sprite incremental rendering must not require observing publication N+1.');
  process.exit(1);
}
if (applyBody.includes('snapshot.DeltaRequiresFullRebuild')) {
  console.error('Stage 8.1 regression: adjacent-publication DeltaRequiresFullRebuild must not govern render catch-up.');
  process.exit(1);
}

requireToken(renderer, '_scene.World.Published += OnInvalidated;', 'Stage 8.1 targeted world-publication invalidation is missing.');
if (!renderer.includes('_scene.CameraPublished += OnInvalidated;') &&
    !renderer.includes('_scene.CameraPublished += OnSceneCameraPublished;')) {
  console.error('Stage 8.1 targeted camera-publication invalidation is missing.');
  process.exit(1);
}
if (!renderer.includes('UpdateViewCameraSubscriptions') &&
    !renderer.includes('RefreshViewCameraSubscriptions')) {
  console.error('Stage 8.1 custom-view camera subscription management is missing.');
  process.exit(1);
}
if (renderer.includes('_scene.FixedUpdated += OnInvalidated') || renderer.includes('_scene.FixedUpdated += OnSceneFixedUpdated')) {
  console.error('Stage 8.1 regression: SpriteRenderer2D must not request rendering for every fixed update.');
  process.exit(1);
}

for (const token of [
  'public event EventHandler? CameraPublished;',
  '_publishedCamera = camera;',
  '_publishedInput = input;',
  '_publishedStepNumber = step;',
  'if (cameraPublished) CameraPublished?.Invoke'
]) requireToken(scene, token, `Stage 8.1 independent scene publication missing: ${token}`);
for (const token of ['public event EventHandler? Published;', 'publicationAdvanced', 'Published?.Invoke'])
  requireToken(world, token, `Stage 8.1 World2D publication invalidation missing: ${token}`);

for (const token of ['RegistryDeltaMilliseconds', 'BackendPrepareMilliseconds', 'BackendExecuteMilliseconds'])
  requireToken(rhiStats, token, `Stage 8.1 RHI CPU phase statistic missing: ${token}`);
for (const token of ['RecordMilliseconds', 'SubmitMilliseconds'])
  requireToken(frameStats, token, `Stage 8.1 frame CPU phase statistic missing: ${token}`);
requireToken(simulation, 'LastStepMilliseconds', 'Stage 8.1 simulation-step timing missing.');
for (const token of ['FrameCpuBreakdown2D', 'SnapshotApplyMilliseconds', 'UploadPlanningMilliseconds'])
  requireToken(profiler, token, `Stage 8.1 profiler breakdown missing: ${token}`);

for (const token of [
  'SimulationRatePicker',
  'RenderRatePicker',
  'Performance.Frame',
  'SkippedSpritePublications',
  'SpriteChangeRecords',
  'SpriteFullRebuild',
  'Frame CPU total',
  'OnCopyLogs'
]) requireToken(demo + '\n' + demoXaml, token, `Stage 8.1 showcase/diagnostics contract missing: ${token}`);
if (!demoApp.includes('Stage 8.') && !/Stage 9\.(?:[2-9]|[1-9][0-9]+)/.test(demoApp) && !demoApp.includes('Stage 10.')) {
  console.error('Stage 8.1+ Desktop showcase title is stale.');
  process.exit(1);
}
if (!/avalonia2d-stage8[1-9][0-9]*\.jsonl/.test(desktopDemo) && !/avalonia2d-stage9[2-9]\.jsonl/.test(desktopDemo) && !/avalonia2d-stage10\.jsonl/.test(desktopDemo) && !/avalonia2d-stage11\.jsonl/.test(desktopDemo)) {
  console.error('Stage 8.1+ Desktop structured-log path is stale.');
  process.exit(1);
}

for (const token of [
  'SpritePlannerAggregatesSkippedPublicationsWithoutFullCacheRebuild',
  '[InlineData(1)]',
  '[InlineData(2)]',
  '[InlineData(5)]',
  '[InlineData(12)]',
  '[InlineData(120)]',
  'ScenePublishesCameraWithoutSyntheticWorldInvalidation'
]) requireToken(tests, token, `Stage 8.1 regression coverage missing: ${token}`);

for (const token of [
  'RunRetainedSpriteRateMismatch',
  '(ProducerHz: 120, RenderHz: 60, PublicationsPerRender: 2)',
  '(ProducerHz: 120, RenderHz: 30, PublicationsPerRender: 4)',
  '(ProducerHz: 240, RenderHz: 60, PublicationsPerRender: 4)',
  '(ProducerHz: 240, RenderHz: 30, PublicationsPerRender: 8)'
]) requireToken(benchmark, token, `Stage 8.1 producer/render-rate benchmark missing: ${token}`);

const engineVersion = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.8\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if ((!engineVersion || Number(engineVersion[1]) < 1) && !/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) {
  console.error('Stage 8.1 historical gate requires engine version 0.1.0-alpha.8.1 or a later Stage 8.x successor.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.1 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

console.log('Stage 8.1 CPU hot-path recovery / async publication / profiling validation passed (Avalonia 11.2.5 pinned).');
