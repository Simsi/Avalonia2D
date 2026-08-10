import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage92.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const requireToken = (text, token, message) => {
  if (!text.includes(token)) { console.error(message ?? `Stage 9.4 contract missing: ${token}`); process.exit(1); }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) { console.error(message ?? `Stage 9.4 forbidden token present: ${token}`); process.exit(1); }
};

const requiredFiles = [
  'src/Avalonia2D.Render2D/Rendering/RenderArchitecture2D.cs',
  'src/Avalonia2D.Engine/Rendering/EngineRenderView2D.cs',
  'src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs',
  'src/Avalonia2D.Render2D/Text/TextRenderer2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs',
  'tests/Avalonia2D.Tests/Stage94UnifiedRenderingTests.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs',
  'Docs/UNIFIED_RENDERING_9_3.md',
  'Docs/RETAINED_PIPELINE_9_4.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md'
];
for (const file of requiredFiles) if (!exists(file)) { console.error(`Missing Stage 9.4 file: ${file}`); process.exit(1); }

const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');
const globalJson = read('global.json');
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[4-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.4 requires engine version 0.1.0-alpha.9.4 or a later Stage 9.x successor.'); process.exit(1); }
const projectFiles = [...fs.readdirSync(path.join(root, 'src'), { withFileTypes: true }).filter(e => e.isDirectory()).flatMap(e => { const f = path.join(root, 'src', e.name, `${e.name}.csproj`); return fs.existsSync(f) ? [f] : []; }), ...['Demo/Avalonia2D.Demo/Avalonia2D.Demo.csproj','Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj','Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj','tests/Avalonia2D.Tests/Avalonia2D.Tests.csproj'].map(f => path.join(root,f))];
for (const file of projectFiles) { const text = fs.readFileSync(file, 'utf8'); if (!/net8\.0(?:-browser)?/.test(text) || /net9\.0|net10\.0/.test(text)) { console.error(`Target-framework baseline changed in ${path.relative(root,file)}.`); process.exit(1); } }
requireToken(globalJson, '"version": "8.0.100"', '.NET SDK must remain pinned to 8.0.100.');
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 9.4 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

const architecture = read('src/Avalonia2D.Render2D/Rendering/RenderArchitecture2D.cs');
const engine = read('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs');
const view = read('src/Avalonia2D.Engine/Rendering/EngineRenderView2D.cs');
const spriteRenderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const retained = read('src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs');
const shapeRenderer = read('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs');
const textRenderer = read('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs');
const tilemapRenderer = read('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs');
const shapeTypes = read('src/Avalonia2D.Render2D/Shapes/ShapeTypes2D.cs');
const textTypes = read('src/Avalonia2D.Render2D/Text/TextTypes2D.cs');
const spriteStore = read('src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs');
const shapeScene = read('src/Avalonia2D.Render2D/Shapes/ShapeScene2D.cs');
const textScene = read('src/Avalonia2D.Render2D/Text/TextScene2D.cs');
const tilemap = read('src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs');
const components = read('src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs');
const builtins = read('src/Avalonia2D.Engine/Components/BuiltInComponents2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage94UnifiedRenderingTests.cs');
const demo = read('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs') + '\n' + read('Demo/Avalonia2D.Demo/Scenes/Stage6DemoScenes2D.cs') + '\n' + read('Demo/Avalonia2D.Demo/MainView.axaml.cs') + '\n' + read('Demo/Avalonia2D.Demo/MainView.axaml');

for (const token of ['RenderCanvasTarget2D', 'RenderLayer2D', 'UnifiedRenderStatistics2D', 'DirtyIndexSet2D', '_summary', 'BitOperations.TrailingZeroCount']) requireToken(architecture, token);
forbidToken(architecture, 'RenderLayerPolicy2D', 'Do not expose an unused global layer-policy API; reorderability is explicit in actual sprite batch groups.');

for (const token of [
  '_renderQueue', 'UnifiedRenderQueue2D', 'SetRenderViews(',
  'using var sceneSnapshot = _engine.Advanced.Scene.AcquireSnapshot();', 'var worldSnapshot = sceneSnapshot.World;',
  'PrepareLayeredFrame(encoder, context, in sceneSnapshot, preparePrimaryView: false)',
  'PrepareLayeredView(', 'RecordPreparedLayer(', 'ResolveStructuralCamera(', 'TryGetCameraNode(', 'TrimRetainedMemory()'
]) requireToken(engine, token);
forbidToken(engine, 'BuildPreparedLayerSchedule()', 'Stage 10.2 supersedes the historical HashSet/sort global-layer scheduler with UnifiedRenderQueue2D.');
requireToken(view, 'RenderCanvasTarget2D');
forbidToken(engine, '_engine.Advanced.Sprites.AcquireSnapshot()', 'Unified layer scheduling must consume prepared retained state rather than rescan every sprite.');
forbidToken(engine, '_engine.Advanced.Shapes.CaptureSnapshot()', 'Unified layer scheduling must consume prepared retained state rather than rescan every shape.');
forbidToken(engine, '_engine.Advanced.Text.CaptureSnapshot()', 'Unified layer scheduling must consume prepared retained state rather than rescan every text block.');

for (const source of [shapeTypes, textTypes]) requireToken(source, 'public NodeHandle2D Node');
for (const token of ['_cameraNodes', 'TryGetCameraNode(', 'Node = node']) requireToken(components, token);
requireToken(builtins, 'public int RenderLayer');
for (const source of [spriteStore, shapeScene, textScene]) requireToken(source, 'OrderingPublicationVersion');
for (const token of ['RenderLayerVersion', 'SetRenderLayer']) requireToken(tilemap, token);

for (const source of [shapeRenderer, textRenderer]) {
  requireToken(source, 'ReadChangedSlotsSince(');
  requireToken(source, 'DirtyIndexSet2D');
  requireToken(source, 'in SceneSnapshotLease2D sceneSnapshot');
  requireToken(source, 'DirtyTrackingCpuBytes');
  requireToken(source, 'TrimRetainedMemory()');
  requireToken(source, 'CollectPreparedLayers(');
  requireToken(source, '_activeLayers');
  requireToken(source, '_nodeHeadBySlot');
  requireToken(source, 'MaximumDirtyUploadRanges = 256');
  forbidToken(source, 'Dictionary<int, List<int>>', 'Node-to-retained-instance patching must use flat arrays rather than object-per-node lists.');
}
requireToken(shapeRenderer, '_nextNodeInstance');
if (!textRenderer.includes('_nextBlockByNode') && !textRenderer.includes('NextNodeSlot')) { console.error('Stage 9.4/10.1 retained text node linkage is missing.'); process.exit(1); }
for (const token of ['in WorldSnapshotLease2D world', 'viewSlot', '_maximumViews']) requireToken(tilemapRenderer, token);

for (const token of ['DirtyIndexSet2D', 'Dirty.BuildRanges(ref _ranges']) requireToken(retained, token);
forbidToken(retained, 'Array.Sort(', 'Retained sprite dirty uploads must not sort K dirty indices.');
for (const token of ['int Layer)', 'previous.Layer == batch.Layer', 'candidate.Layer != first.Layer']) requireToken(planner, token);
for (const token of ['_retainedInstances.Prepare(', '0,', 'PrepareLayeredView(', 'CollectPreparedLayers(', 'DirtyTrackingCpuBytes']) requireToken(spriteRenderer, token);

// The shared-snapshot overload must consume its supplied lease, not reacquire/shadow it.
const sharedSpriteStart = spriteRenderer.indexOf('in SceneSnapshotLease2D sceneSnapshot');
const sharedSpriteBody = sharedSpriteStart >= 0 ? spriteRenderer.slice(sharedSpriteStart, spriteRenderer.indexOf('internal void PrepareLayeredView', sharedSpriteStart)) : '';
forbidToken(sharedSpriteBody, 'using var sceneSnapshot = _scene.AcquireSnapshot();', 'Sprite shared-snapshot overload must not reacquire SceneSnapshot.');
for (const source of [shapeRenderer, textRenderer]) {
  const start = source.indexOf('in SceneSnapshotLease2D sceneSnapshot');
  const body = start >= 0 ? source.slice(start, source.indexOf('internal void PrepareLayeredView', start)) : '';
  forbidToken(body, 'using var sceneSnapshot = _scene.AcquireSnapshot();', 'Shared-snapshot renderer overload must not reacquire SceneSnapshot.');
}

for (const token of [
  'DirtyIndexSetBuildsOrderedSparseRangesWithoutSortArray',
  'SpritePlannerNeverMergesBatchesAcrossGlobalLayers',
  'SpriteOrderingPublicationIgnoresTransformButTracksVisibilityAndLayer',
  'RenderCanvasTargetRejectsNonRenderTargetHandles'
]) requireToken(tests, token);
for (const token of ['Stage101102UnifiedEngineDemo2D', 'Stage 10.1', 'one graphics pass per view', 'spriteDirtyTrackingKiB']) requireToken(demo, token);

const allNewRenderSources = architecture + engine + view + spriteRenderer + shapeRenderer + textRenderer + tilemapRenderer;
for (const forbidden of ['System.Drawing', 'SKCanvas', 'CanvasRenderingContext2D', 'WebGL1RenderingContext']) forbidToken(allNewRenderSources, forbidden, `GPU-only Stage 9.4 path contains forbidden fallback token: ${forbidden}`);

for (const file of ['README.md', 'HANDOFF.md', 'VALIDATION.md', 'CHANGELOG.md']) {
  const text = read(file);
  if (!text.includes('9.4') && !text.includes('Stage 10.')) {
    console.error(`${file} identifies neither the historical Stage 9.4 milestone nor its Stage 10.x successor.`);
    process.exit(1);
  }
}
requireToken(read('Docs/RETAINED_PIPELINE_9_4.md'), '9.4', 'Historical retained-pipeline document no longer identifies Stage 9.4.');
requireToken(read('Docs/UNIFIED_RENDERING_9_3.md'), 'Stage 9.3');

console.log('Stage 9.3 + 9.4 unified rendering/retained pipeline validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
