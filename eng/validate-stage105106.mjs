import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage103104.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 10.5/10.6 contract token: ${token}`);
  return text;
};
const forbid = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (text.includes(token)) fail(`${file} contains superseded/forbidden Stage 10.5/10.6 path: ${token}`);
};

const required = [
  'src/Avalonia2D.Graphics/RenderGraphResourcePool2D.cs',
  'src/Avalonia2D.Graphics/Materials/Material2D.cs',
  'src/Avalonia2D.Engine/Rendering/RenderFeature2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/CompiledTileChunkAsset2D.cs',
  'tests/Avalonia2D.Tests/Stage105106RenderGraphWorldTests.cs',
  'Docs/RENDERGRAPH_MATERIALS_MASSIVE_WORLDS_10_5_10_6.md',
  'CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
for (const file of required) if (!exists(file)) fail(`Missing Stage 10.5/10.6 file: ${file}`);

const graph = need('src/Avalonia2D.Graphics/RenderGraph2D.cs', [
  'RenderGraphBuffer2D', 'RenderGraphBufferDescriptor2D',
  'Read(RenderGraphBuffer2D buffer)', 'Write(RenderGraphBuffer2D buffer)',
  'CreateBuffer(RenderGraphBufferDescriptor2D descriptor)',
  'BuildPhysicalBufferPlan(', 'reads transient buffer', 'GetBuffer(RenderGraphBuffer2D buffer)',
  'RenderGraphResourcePool2D? resourcePool', 'IRenderGraphFeature2D', 'AddFeature(IRenderGraphFeature2D feature)'
]);
const pool = need('src/Avalonia2D.Graphics/RenderGraphResourcePool2D.cs', [
  'MaximumRetainedBytes', 'AcquireTexture(', 'AcquireBuffer(', 'ReleaseTexture(', 'ReleaseBuffer(',
  'TextureKey(', 'BufferKey(', 'Labels are diagnostic metadata and deliberately excluded from pool compatibility.'
]);
need('src/Avalonia2D.Graphics/Materials/Material2D.cs', [
  'ShaderAsset2D', 'MaterialPipelineAsset2D', 'MaterialParameterBlock2D', 'Material2D', 'MaterialBinding2D',
  '16-byte aligned for the cross-platform std140 contract', 'CreateBinding(', 'Apply(RhiRenderPassEncoder2D pass)'
]);
const feature = need('src/Avalonia2D.Engine/Rendering/RenderFeature2D.cs', [
  'RenderFeatureInsertionPoint2D', 'BeforeSprites', 'AfterTilemaps', 'AfterText',
  'RenderFeatureInitializationContext2D', 'RenderFeatureViewContext2D', 'OnPrepare(', 'OnRecord(',
  'public bool Enabled', 'Invalidate();'
]);
need('src/Avalonia2D.Engine/Engine2DBuilder.cs', ['AddRenderFeature(Func<RenderFeature2D> factory)']);
const engineRenderer = need('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs', [
  '_renderFeatures', 'PrepareCore(featureContext)', 'RecordCore(pass, featureContext)',
  '_renderQueue.Build(Sprites, Shapes, Vectors, Text, _tilemapOrder, _tilemapLayers, _renderFeatures)',
  'RecordedDrawCallCount', 'customFeatureDraws'
]);
need('src/Avalonia2D.Engine/Rendering/UnifiedRenderQueue2D.cs', [
  'UnifiedRenderFamily2D.CustomFeature', 'RenderFeatureInsertionPoint2D.BeforeSprites',
  'RenderFeatureInsertionPoint2D.AfterText'
]);
need('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs', [
  'public int RecordedCommandCount', 'public int RecordedDrawCallCount', 'public int RecordedRenderPassCount',
  'double ElapsedSeconds = 0d'
]);
need('src/Avalonia2D.Render2D/Rendering/RenderArchitecture2D.cs', ['int CustomFeaturePackets = 0', 'int CustomFeatureDrawCalls = 0']);

const tilemap = need('src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs', [
  'ProjectionParameters', 'Queue<DirtyChunkEntry> _dirtyChunks', 'PendingDirtyChunkCount', 'while (_dirtyChunks.Count != 0)',
  'MarkChunkDirtyLocked(', 'TryRebaseRenderOriginNear(', '_rowKeys', '_columnsByRow'
]);
const tileSet = need('src/Avalonia2D.Render2D/Tilemaps/TileSet2D.cs', [
  'TileSetChange2D', 'ChangeHistoryCapacity', 'ReadChanges(', 'CaptureDefinitions(out long version)', 'AppendChangeLocked('
]);
const tileRenderer = need('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs', [
  'Dictionary<int, HashSet<ChunkKey>> _tileUsers', 'LinkedList<ChunkKey> _chunkLru',
  'SizeInBytes = 72', 'iAnimation', 'iAnimationMeta', 'context.ElapsedSeconds',
  '_tilemap.TileSet.ReadChanges(', 'DefinitionDirty', 'AddChunkDependencies(', 'RemoveChunkDependencies('
]);
const streaming = need('src/Avalonia2D.Render2D/Tilemaps/TilemapStreaming2D.cs', [
  'PriorityQueue<TileChunkCoordinate2D, long> _evictionQueue', 'LastDesiredUpdate != touchedAt',
  'ITileChunkResidencyProvider2D', 'QueryChunkDescriptorsAsync', 'LoadChunkAsync', 'MaximumResidentChunks'
]);
const compiled = need('src/Avalonia2D.Render2D/Tilemaps/CompiledTileChunkAsset2D.cs', [
  'A2DCHK3\\0', 'Fnv1a', 'ICompiledTileChunkSource2D', 'MemoryCompiledTileChunkSource2D',
  'CompiledTileChunkProvider2D : ITileChunkResidencyProvider2D', 'QueryChunkDescriptorsAsync', 'LoadChunkAsync', 'LayerIndex', 'QueryChunksAsync('
]);
const projection = need('src/Avalonia2D.Render2D/Tilemaps/TilemapProjection2D.cs', [
  'StaggeredIsometric', 'Hexagonal', 'TilemapProjectionParameters2D', 'TilemapStaggerAxis2D',
  'TilemapStaggerIndex2D', 'WorldToTile(', 'ContainsProjectedTile('
]);
need('src/Avalonia2D.Render2D/Tilemaps/TilemapLargeWorld2D.cs', ['TilemapProjection2D.WorldToTile(', 'ProjectionParameters']);
need('src/Avalonia2D.Render2D/Tilemaps/TilemapTypes2D.cs', [
  'TileAnimation2D', 'FramesPerSecond', 'TextureLayerStep'
]);
const tiled = need('src/Avalonia2D.Render2D/Tilemaps/TiledJsonTilemapImporter2D.cs', [
  '"staggered" => TilemapProjectionKind2D.StaggeredIsometric',
  '"hexagonal" => TilemapProjectionKind2D.Hexagonal',
  'TiledTilesetReference2D', 'TiledObjectLayer2D', 'TiledImageLayer2D',
  'per-tile 60/120-degree hex rotation', '!hexagonal && (raw & FlipDiagonal)'
]);

const tests = need('tests/Avalonia2D.Tests/Stage105106RenderGraphWorldTests.cs', [
  'RenderGraphAliasesNonOverlappingTransientBuffers',
  'RenderGraphRejectsTransientBufferReadBeforeWriter',
  'SharedRenderGraphPoolReusesBuffersAcrossGraphsIgnoringLabels',
  'MaterialBindingIsRetainedAndAppliesOwnPipeline',
  'RenderFeatureRecordsInsideUnifiedEnginePass',
  'TilemapPublishesOnlyDirtyChunksAndRebaseIsChunkAligned',
  'TileSetMutationRebuildsOnlyChunksUsingChangedTileId',
  'CompiledTileChunkRoundTripsAndProviderQueriesSparseManifest',
  'CompiledResidencyProviderLoadsOnlyBudgetedMissingChunks',
  'TiledImporterClearsReservedBit29OutsideHexAndRejectsHexRotationFlags',
  'ExpandedTilemapProjectionRoundTripsTileCenters'
]);
const demo = need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', [
  'Stage 10.1–10.8', 'AddRenderFeature', 'Stage105MaterialFeature2D', 'Material2D',
  'TileAnimation2D', '1_000_000_000L', '-1_000_000_000L'
]);
{ const mainView = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['CustomFeatureDrawCalls', 'tileChunks=', 'tileUploadBytes=']); if (!mainView.includes('Stage 10.8 Physics 3.0 + GPU effects') && !mainView.includes('Stage 10.10')) fail('MainView must identify Stage 10.8 or its Stage 10.10 successor.'); }

// Stage 10.2 invariant: custom draw features record into the same unified pass, not a new pass lifecycle.
const beginPassCount = (engineRenderer.match(/BeginRenderPass\(/g) ?? []).length;
if (beginPassCount !== 1) fail(`EngineRenderer2D must still own exactly one BeginRenderPass call site after Stage 10.5; found ${beginPassCount}.`);
if (feature.includes('BeginRenderPass(')) fail('RenderFeature2D must not expose/create a separate graphics pass path.');

// Stage 10.6 must not regress to known O(N) mutation paths.
if (/foreach\s*\(var\s+cache\s+in\s+_chunks\.Values\)\s*\{?\s*if\s*\(cache\.UsedTileIds\.Contains/.test(tileRenderer))
  fail('TileSet incremental changes must use the reverse tile dependency index, not scan every retained chunk.');
if (streaming.includes('foreach (var pair in _resident)') && !streaming.includes('if (!providerTruncated)'))
  fail('Streaming retained-budget eviction regressed to an unconditional resident scan.');

// GPU-only policy remains strict.
const gpuPath = [graph, pool, feature, engineRenderer, tileRenderer, compiled, projection, tiled].join('\n');
for (const forbidden of ['SoftwareRenderer2D', 'CpuRenderer2D', 'CpuRasterizer2D', 'CanvasRenderingContext2D', 'WebGL1RenderingContext'])
  if (gpuPath.includes(forbidden)) fail(`Stage 10.5/10.6 introduced forbidden rendering fallback token: ${forbidden}`);
forbid('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs', ['uniform highp sampler2D uTileTexture']);

for (const file of ['CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'Docs/TECHNICAL_AUDIT_AND_PLAN.md']) { const text = read(file); if ((!text.includes('Stage 10.6') || !text.includes('Stage 10.7')) && !text.includes('Stage 10.10')) fail(`${file} must document Stage 10.6/10.7 or the Stage 10.10 successor.`); }
need('Docs/RENDERGRAPH_MATERIALS_MASSIVE_WORLDS_10_5_10_6.md', [
  'RenderGraphBuffer2D', 'RenderGraphResourcePool2D', 'Material2D', 'RenderFeature2D',
  'A2DCHK3', 'GPU tile animation', 'Stage 10.7'
]);

const workflow = need('.github/workflows/validate.yml', ['Build browser demo']);
if (!workflow.includes('validate-stage105106.mjs') && !workflow.includes('validate-stage107108.mjs') && !workflow.includes('validate-stage109110.mjs') && !workflow.includes('validate-stage111112.mjs') && !workflow.includes('validate-stage113114.mjs') && !workflow.includes('validate-stage115116.mjs') && !workflow.includes('validate-stage117118.mjs')) fail('CI must run the Stage 10.6 validator or its Stage 10.8 successor.');
if (!workflow.includes('stage105106-') && !workflow.includes('stage107108-') && !workflow.includes('stage109110-') && !workflow.includes('stage111112-') && !workflow.includes('stage113114-') && !workflow.includes('stage117118-')) fail('CI is missing a Stage 10.6-or-successor TRX token.');
for (const file of ['build.sh', 'build.ps1']) { const text = read(file); if (!text.includes('validate-stage105106.mjs') && !text.includes('validate-stage107108.mjs') && !text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail(`${file} must run the Stage 10.6 validator or its Stage 10.8 successor.`); }
void tilemap; void tileSet; void tests; void demo; void workflow;

console.log('Stage 10.5 RenderGraph/Materials + Stage 10.6 Massive Worlds/Tilemap 3.0 validation passed.');
