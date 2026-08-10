import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-control-debug.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 10.1/10.2 contract token: ${token}`);
  return text;
};
const forbid = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (text.includes(token)) fail(`${file} still contains superseded Stage 10.1/10.2 path: ${token}`);
};

const required = [
  'src/Avalonia2D.Render2D/Rendering/RetainedSceneChangeJournal2D.cs',
  'src/Avalonia2D.Engine/Rendering/UnifiedRenderQueue2D.cs',
  'tests/Avalonia2D.Tests/Stage101102RetainedUnifiedTests.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs',
  'Docs/RETAINED_CORE_UNIFIED_RENDERER_10_1_10_2.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md'
];
for (const file of required) if (!exists(file)) fail(`Missing Stage 10.1/10.2 file: ${file}`);

const journal = need('src/Avalonia2D.Render2D/Rendering/RetainedSceneChangeJournal2D.cs', [
  'RetainedSceneChangeKind2D', 'RetainedSceneChangeJournal2D', 'HasGap', 'Truncated', '_overwrittenPublicationVersion'
]);
for (const scene of [
  'src/Avalonia2D.Render2D/Text/TextScene2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeScene2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorScene2D.cs'
]) need(scene, ['OrderingPublicationVersion', 'ReadChangesSince(', '_pendingSlots', '_publishedOrderingVersion', 'RebuildPublishedOrder()']);

const textRenderer = need('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs', [
  'PatchTextPublication(', 'SynchronizeOrdering(', 'ReadChangesSince(', '_rebuiltLayouts', 'RecordPreparedLayer(RhiRenderPassEncoder2D'
]);
need('src/Avalonia2D.Render2D/Text/TextTypes2D.cs', ['RebuiltLayouts']);
const shapeRenderer = need('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs', [
  'PatchShapePublication(', 'SynchronizeOrdering(', 'ReadChangesSince(', 'RecordPreparedLayer(RhiRenderPassEncoder2D'
]);
const vectorRenderer = need('src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs', [
  'PatchVectorPublication(', 'SynchronizeOrdering(', 'ReadChangesSince(', 'RecordPreparedLayer(RhiRenderPassEncoder2D'
]);
if (textRenderer.includes('RebuildPublication(')) fail('TextRenderer2D must not retain the old whole-publication rebuild hot path.');

forbid('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs', ['TryPatchView(', 'RebuildView(', 'ApplyIncremental(', 'CanPatchView(']);
need('src/Avalonia2D.Render2D/Sprites/SpriteTextureRegistry2D.cs', [
  '_mipmapQueue', '_mipmapQueued', 'MarkMipmapsDirty(', 'DequeueMipmapSlot(', '_observedMipmapContext'
]);
need('src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs', ['CopyTilemapBindings(ref EngineTilemapBinding2D[] destination)']);

const queue = need('src/Avalonia2D.Engine/Rendering/UnifiedRenderQueue2D.cs', [
  'UnifiedRenderFamily2D', 'UnifiedRenderPacket2D', 'void Build(', 'Sprite', 'Tilemap', 'Shape', 'Vector', 'Text'
]);
if (queue.includes('HashSet<') || queue.includes('Array.Sort(')) fail('UnifiedRenderQueue2D must merge already-sorted retained streams without HashSet/Array.Sort.');
const engine = need('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs', [
  '_renderQueue.Build(Sprites, Shapes, Vectors, Text',
  'using var pass = encoder.BeginRenderPass',
  'RecordPreparedLayer(pass, packet.Layer)',
  'PrepareLayeredView(context, viewIndex, camera, in worldSnapshot',
  'FindReusableTilemap(', 'RebuildTilemapLayerOrder()', 'renderPacketCount'
]);
for (const token of ['BuildPreparedLayerSchedule()', '_renderLayers', '_layerScratch']) if (engine.includes(token)) fail(`EngineRenderer2D still contains the superseded global-layer scheduler: ${token}`);
const beginPassCount = (engine.match(/encoder\.BeginRenderPass\(/g) ?? []).length;
if (beginPassCount !== 1) fail(`EngineRenderer2D must own exactly one unified BeginRenderPass call site; found ${beginPassCount}.`);

need('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs', ['PrepareLayeredView(', 'RecordPreparedLayer(RhiRenderPassEncoder2D']);
need('src/Avalonia2D.Render2D/Rendering/RenderArchitecture2D.cs', ['int RenderPacketCount', 'AddRange(int start, int count)', 'BitOperations.PopCount(added)']);

const graph = need('src/Avalonia2D.Graphics/RenderGraph2D.cs', [
  'AllowPassFusion()', 'BuildFusionRunLengths(', 'CanFuse(', 'CreateFusedPassDescriptor(', 'PhysicalRenderPasses', 'FusedRenderPasses', 'borrowActiveRenderPass: true'
]);
need('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs', ['BorrowActiveRenderPass()', 'ResetLogicalPassBindings()', 'ownsPass: false']);
if (!graph.includes('next.ColorLoad != RhiLoadOperation2D.Load') || !graph.includes('previous.ColorStore != RhiStoreOperation2D.Store'))
  fail('RenderGraph pass fusion must preserve color load/store compatibility.');

const tests = need('tests/Avalonia2D.Tests/Stage101102RetainedUnifiedTests.cs', [
  'ShapeValuePublicationEmitsOneRetainedChangeWithoutOrderingRevision',
  'VectorValuePublicationEmitsOneRetainedChangeWithoutOrderingRevision',
  'TextValueMutationRebuildsOnlyChangedRetainedBlock',
  'UnifiedEngineRendererUsesOneGraphicsPassForEveryBuiltInPrimitiveFamily',
  'RenderGraphFusesOptedInCompatibleLogicalPasses',
  'RenderGraphKeepsCompatiblePassesSeparateWithoutExplicitFusionOptIn',
  'RetainedJournalDetectsPartialPublicationOverwrite'
]);
const demo = need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', ['Stage 10.1', 'TextComponent2D', 'ShapeComponent2D', 'VectorComponent2D', 'TileSet2D', 'WithAtlasRegion', 'AddTilemap']);
const demoHost = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['Performance.Stage10Unified', 'Rendering.UnifiedPass', 'stage10.unified', 'stage10.sprite', 'stage10.tilemap', 'stage10.text', 'stage10.shape', 'stage10.vector']);
void journal; void shapeRenderer; void vectorRenderer; void tests; void demo; void demoHost;

const gpuOnly = [engine, queue, textRenderer, shapeRenderer, vectorRenderer, graph].join('\n');
for (const forbidden of ['SoftwareRenderer2D', 'CpuRenderer2D', 'CpuRasterizer2D', 'CanvasRenderingContext2D', 'WebGL1RenderingContext'])
  if (gpuOnly.includes(forbidden)) fail(`Stage 10.1/10.2 introduced forbidden rendering fallback token: ${forbidden}`);

console.log('Stage 10.1 Retained Core 2.0 + Stage 10.2 True Unified Renderer validation passed.');
