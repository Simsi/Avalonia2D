import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage111112.mjs')], { cwd: root, stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  if (!fs.existsSync(path.join(root, file))) fail(`Missing Stage 11.3/11.4 file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 11.3/11.4 contract token: ${token}`);
  return text;
};
{ const text = need('Directory.Build.props', []); if (!text.includes('0.1.0-alpha.11.4') && !text.includes('0.1.0-alpha.11.6') && !text.includes('0.1.0-alpha.11.8')) fail('Stage 11.3/11.4 gate requires 11.4 or the 11.6 successor identity.'); }
const planner = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs', [
  'SpriteLayerBatchSpan2D', 'RebuildLayerBatchSpans(view)', 'LayerSpanCount',
  'view.MasterViewVersion == _master.ViewVersion', 'cachedPatches', 'ViewVersion',
  'ChunkItemBoundsTree', 'ChunkItemBoundsOccupied', 'RebuildChunkBoundsTree', 'RefitChunkBoundsLeaf',
  'LastBoundsRefitLeaves', 'LastBoundsRefitNodes', 'O(log C)'
]);
if (planner.includes('var expanded = Union(chunk.Bounds, cached.Bounds)')) fail('Stage 11.4 must not retain grow-only chunk bounds.');
const renderer = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs', [
  'RecordPreparedLayerAt', 'RecordPreparedLayerRun', 'CanMergePreparedDraws', 'TryFindPreparedLayerSpan', 'PrepareLayeredDrawSignatures', 'PreparedSpriteDraw2D',
  'preserveSpritePassState', '_layeredPassStateValid'
]);
void renderer;
need('src/Avalonia2D.Engine/Rendering/UnifiedRenderQueue2D.cs', ['UnifiedRenderFamily2D.Sprite, sprite', 'prepared layer ordinal']);
need('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs', ['RecordPreparedLayerRun(pass, packet.SourceIndex, runCount, previousPacketWasSprite)', 'nextPacket.Family != UnifiedRenderFamily2D.Sprite', 'previousPacketWasSprite = false']);
need('src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs', [
  'PreparedLayerSpanCount', 'SingletonBatchCount', 'LargestBatchSize', 'AverageSpritesPerBatch', 'BatchFragmentationRatio',
  'ChunkBoundsRefitLeaves', 'ChunkBoundsRefitNodes'
]);
need('src/Avalonia2D.Engine/Diagnostics/PerformanceObservatory2D.cs', [
  'PreparedSpriteLayerSpans', 'SingletonSpriteBatches', 'SpriteBatchFragmentationRatio', 'ChunkBoundsRefitNodes',
  'Avalonia2D.PerformanceObservatory/2'
]);
need('tests/Avalonia2D.Tests/Stage113114RendererCullingTests.cs', [
  'PreparedLayerSpansMapDirectlyToContiguousBatchRanges',
  'ChunkBoundsRefitShrinksAfterDistantSpriteMovesBackWithoutStructuralRebuild',
  'SparseTransformMutationRefitsOnlyLogarithmicChunkNodes',
  'InteriorTransformPatchReusesCachedViewVisibilityAndStillDeliversGpuPatch',
  'TextureLayerOnlyChangePatchesInstanceWithoutInvalidatingCachedVisibility',
  'RepeatedMotionDoesNotAccumulateHistoricalChunkVisibility'
]);
{ const text = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['Bounds refit leaves/nodes', 'Batch density/fragmentation']); if (!text.includes('0.1.0-alpha.11.4') && !text.includes('0.1.0-alpha.11.6') && !text.includes('0.1.0-alpha.11.8')) fail('Stage 11.3/11.4 demo must identify 11.4 or the 11.6 successor.'); }
need('Docs/SPRITE_UNIFIED_VISIBILITY_11_3_11_4.md', ['Stage 11.3', 'Stage 11.4', 'O(log C)', 'RecordPreparedLayerAt', 'ViewVersion', 'no per-sprite CPU visibility scan']);
need('HANDOFF.md', ['ChunkBoundsRefitNodes']);
need('CHANGELOG.md', ['direct', 'aggregate trees']);
console.log('Stage 11.3 Sprite/Unified Renderer 4.0 + Stage 11.4 Visibility/Culling 4.0 validation passed.');
