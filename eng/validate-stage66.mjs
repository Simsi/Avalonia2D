import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Resources/Assets/AssetTypes2D.cs',
  'src/Avalonia2D.Resources/Assets/AssetProviders2D.cs',
  'src/Avalonia2D.Resources/Assets/AssetManager2D.cs',
  'src/Avalonia2D.Render2D/Assets/TextureAssetTypes2D.cs',
  'src/Avalonia2D.Render2D/Assets/TextureAssetImporter2D.cs',
  'src/Avalonia2D.Render2D/Assets/TextureAssetManager2D.cs',
  'src/Avalonia2D.Render2D/Assets/TextureAssetSpriteExtensions2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapTypes2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TileSet2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapSpatialQueries2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapStreaming2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TiledJsonTilemapImporter2D.cs',
  'src/Avalonia2D.Render2D/Picking/SpritePicking2D.cs',
  'tests/Avalonia2D.Tests/Stage66AssetsTilemapsInputTests.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage66SystemsDemo2D.cs',
  'Docs/ASSETS_TILEMAP_INPUT_6_6.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6.6 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage64.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const assetTypes = read('src/Avalonia2D.Resources/Assets/AssetTypes2D.cs');
const providers = read('src/Avalonia2D.Resources/Assets/AssetProviders2D.cs');
const assets = read('src/Avalonia2D.Resources/Assets/AssetManager2D.cs');
const textureImporter = read('src/Avalonia2D.Render2D/Assets/TextureAssetImporter2D.cs');
const textureAssets = read('src/Avalonia2D.Render2D/Assets/TextureAssetManager2D.cs');
const atlas = read('src/Avalonia2D.Render2D/Atlases/TextureAtlas2D.cs');
const tilemap = read('src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs');
const tileRenderer = read('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs');
const tileQueries = read('src/Avalonia2D.Render2D/Tilemaps/TilemapSpatialQueries2D.cs');
const streaming = read('src/Avalonia2D.Render2D/Tilemaps/TilemapStreaming2D.cs');
const tiledImporter = read('src/Avalonia2D.Render2D/Tilemaps/TiledJsonTilemapImporter2D.cs');
const inputTypes = read('src/Avalonia2D.Scene/Input/InputTypes2D.cs');
const inputState = read('src/Avalonia2D.Scene/Input/InputState2D.cs');
const control = read('src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs');
const picking = read('src/Avalonia2D.Render2D/Picking/SpritePicking2D.cs');
const planner = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs');
const spriteRenderer = read('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs');
const demoSystems = read('Demo/Avalonia2D.Demo/Scenes/Stage66SystemsDemo2D.cs');
const demoView = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const tests = read('tests/Avalonia2D.Tests/Stage66AssetsTilemapsInputTests.cs');
const packages = read('Directory.Packages.props');
const props = read('Directory.Build.props');

for (const token of ['AssetHandle2D<T>', 'AssetContentId2D', 'SHA256.HashData', 'AssetManagerStatistics2D']) {
  if (!assetTypes.includes(token)) { console.error(`Stage 6.6 typed/content asset contract missing: ${token}`); process.exit(1); }
}
for (const token of ['MemoryAssetProvider2D', 'HttpAssetProvider2D', 'EmbeddedAssetProvider2D', 'FileAssetProvider2D', 'FileSystemWatcher', 'OperatingSystem.IsBrowser()', 'ReadAllBytesAsync', 'HttpCompletionOption.ResponseHeadersRead']) {
  if (!providers.includes(token)) { console.error(`Stage 6.6 asset provider contract missing: ${token}`); process.exit(1); }
}
for (const token of ['LoadAsync<T>', '_contentIndex', '_inflight', '_lifetimeCancellation', 'LoadIntoCacheAsync<T>', 'CpuBudgetBytes', 'TrimToBudget', 'AssetInvalidated', 'IAssetImporter2D']) {
  if (!assets.includes(token)) { console.error(`Stage 6.6 asset manager contract missing: ${token}`); process.exit(1); }
}
for (const token of ['DecodePng', 'DecodeQoi', 'DecodeRaw', 'ZLibStream', 'ComputePngCrc', 'PNG chunk CRC mismatch', 'QoiEndMarker']) {
  if (!textureImporter.includes(token)) { console.error(`Stage 6.6 portable texture decoder contract missing: ${token}`); process.exit(1); }
}
for (const token of ['ProcessGpuUploads', 'ConcurrentQueue<PendingUpload>', 'GpuBudgetBytes', '_gpuContent', '_gpuDedupeHits', 'ReloadInvalidatedAsync', 'TrimToGpuBudget']) {
  if (!textureAssets.includes(token)) { console.error(`Stage 6.6 texture residency contract missing: ${token}`); process.exit(1); }
}
const removeRegion = atlas.slice(atlas.indexOf('public void RemoveRegion'), atlas.indexOf('public void Seal'));
if (removeRegion.includes('new byte[') || removeRegion.includes('UpdateRgba8Region')) {
  console.error('Stage 6.6 atlas eviction must not allocate/upload a dead-region clear buffer.');
  process.exit(1);
}

for (const token of ['TileCoordinate2D', 'SetChunk(', 'SetTiles(', 'PublishChanges()', 'RebaseRenderOrigin', 'Buffers = [new TileCell2D[length], new TileCell2D[length], new TileCell2D[length]]', '_rowKeys', '_columnsByRow', 'AcquirePublishedBuffer', 'ArrayPool<TilemapChunkSnapshot2D>']) {
  if (!tilemap.includes(token)) { console.error(`Stage 6.6 retained/massive tilemap contract missing: ${token}`); process.exit(1); }
}
if (tilemap.includes('Sprite2D')) { console.error('Tilemap2D must not model one Sprite2D per tile.'); process.exit(1); }
for (const token of ['ChunkGpuCache', 'MaximumResidentChunks', 'MaximumRetainedChunkBytes', 'RebuildChunk', 'RhiBufferUsage2D.Dynamic', 'ProcessGpuUploads', 'SetVertexBuffer(1', 'Draw(4, batch.Count)']) {
  if (!tileRenderer.includes(token)) { console.error(`Stage 6.6 GPU tile renderer contract missing: ${token}`); process.exit(1); }
}
for (const token of ['SpatialQueryResult2D', 'maximumTileVisits', 'BudgetExceeded', 'Raycast']) {
  if (!(tileQueries + tilemap).includes(token)) { console.error(`Stage 6.6 bounded spatial query contract missing: ${token}`); process.exit(1); }
}
for (const token of ['ITileChunkProvider2D', 'TileChunkRange2D', 'TilemapChunkStreamer2D', 'MaximumProviderResults', 'MaximumLoadsPerUpdate', 'MaximumResidentChunks', 'ProviderQueryTruncated', 'MemoryTileChunkProvider2D', '_desiredScratch', 'SetChunkForStreaming', 'ClearChunkForStreaming']) {
  if (!streaming.includes(token)) { console.error(`Stage 6.6 sparse streaming contract missing: ${token}`); process.exit(1); }
}
if (streaming.includes('for (var y = range.MinimumY') || streaming.includes('for (var x = range.MinimumX')) {
  console.error('Tile streaming reintroduced dense coordinate-range enumeration.');
  process.exit(1);
}
for (const token of ['FlipHorizontal', 'FlipVertical', 'FlipDiagonal', 'chunks', 'SetTiles', 'JsonDocument.Parse']) {
  if (!tiledImporter.includes(token)) { console.error(`Stage 6.6 Tiled importer contract missing: ${token}`); process.exit(1); }
}
for (const token of ['PointerDeviceKind2D', 'Touch', 'Pen', 'Capacity = 8']) {
  if (!inputTypes.includes(token)) { console.error(`Stage 6.6 multi-pointer type contract missing: ${token}`); process.exit(1); }
}
for (const token of ['PointerSlot[] _pointers', 'RemoveAfterPublish', 'deviceKind != PointerDeviceKind2D.Mouse', 'previous.Buttons != PointerButtons2D.None']) {
  if (!inputState.includes(token)) { console.error(`Stage 6.6 allocation-bounded pointer state contract missing: ${token}`); process.exit(1); }
}
for (const token of ['e.Pointer.Capture(this)', 'e.Pointer.Capture(null)', 'PointerType.Touch', 'PointerType.Pen']) {
  if (!control.includes(token)) { console.error(`Stage 6.6 Avalonia pointer capture contract missing: ${token}`); process.exit(1); }
}
for (const token of ['SpriteAlphaMask2D', 'SpritePointerRouter2D', 'TryPickWorldPoint', 'PointerInteractionKind2D.Drag', '_states.Remove(pointer.PointerId)']) {
  if (!picking.includes(token)) { console.error(`Stage 6.6 sprite picking/router contract missing: ${token}`); process.exit(1); }
}
for (const token of ['OutputIndexBySlot', 'TryPickWorldPoint']) {
  if (!planner.includes(token)) { console.error(`Stage 6.6 draw-order picking planner contract missing: ${token}`); process.exit(1); }
}
if (!spriteRenderer.includes('_plannerGate') || !spriteRenderer.includes('TextureAssets?.ProcessGpuUploads()')) {
  console.error('Stage 6.6 sprite renderer must synchronize retained picking and process GPU asset uploads on the renderer path.');
  process.exit(1);
}
for (const token of ['AssetManager2D', 'TextureAssetManager2D', '65,536 populated logical tiles', '1_000_000_000L', 'TriggerHotReload', 'TilemapRenderer2D']) {
  if (!demoSystems.includes(token)) { console.error(`Stage 6.6 systems showcase missing: ${token}`); process.exit(1); }
}
for (const token of ['MassiveTilemapAndPicking', 'AssetStreamingAndHotReload', 'SpritePointerRouter2D', 'TryPick', 'HotReloadButton']) {
  if (!demoView.includes(token)) { console.error(`Stage 6.6 demo UI/interaction contract missing: ${token}`); process.exit(1); }
}
for (const token of ['TextureAssetsDeduplicateGpuContentAndRequireExplicitGpuCommit', 'PortablePngDecoderValidatesCrcAndProducesExactRgba8', 'TileMutationsBecomeQueryableOnlyAfterPublication', 'TileSpatialQueriesUsePublishedCollisionMetadataAndBoundedVisits', 'TiledJsonImporterHandlesInfiniteChunksAndFlipFlags', 'InputStatePublishesMultiplePointerKindsWithoutReplacingPrimaryMouse', 'ReleasedTouchPointerIsPublishedOnceThenRetired', 'SparseChunkStreamerPublishesAndEvictsProviderOwnedChunks', 'SpritePickingReturnsActualTopDrawOrder']) {
  if (!tests.includes(token)) { console.error(`Stage 6.6 regression test missing: ${token}`); process.exit(1); }
}

const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5')) {
  console.error(`Stage 6.6 must remain exactly pinned to Avalonia 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}
if (/Version="12\./.test(packages)) { console.error('Avalonia 12 is explicitly forbidden for this engine.'); process.exit(1); }
const versionMatch = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.(\d+)\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if (!versionMatch || Number(versionMatch[1]) < 6 || (Number(versionMatch[1]) === 6 && Number(versionMatch[2]) < 6)) {
  console.error('Stage 6.6 requires engine version 0.1.0-alpha.6.6 or a later milestone.');
  process.exit(1);
}

const forbiddenSources = [assets, textureImporter, textureAssets, tilemap, tileRenderer, streaming, picking].join('\n');
for (const forbidden of ['Canvas2D', 'WebGL1', 'SoftwareRenderer', 'CPU raster fallback', 'software raster fallback']) {
  if (forbiddenSources.includes(forbidden)) { console.error(`Stage 6.6 reintroduced forbidden fallback terminology/path: ${forbidden}`); process.exit(1); }
}

console.log('Stage 6.6 production assets, massive tilemaps, streaming, input and picking validation passed (Avalonia 11.2.5 pinned).');
