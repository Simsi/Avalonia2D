import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => { const r = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' }); if (r.status !== 0) process.exit(r.status ?? 1); };
run('validate-stage95.mjs');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const need = (text, token, message) => { if (!text.includes(token)) { console.error(message ?? `Stage 9.6 contract missing: ${token}`); process.exit(1); } };
const forbid = (text, token, message) => { if (text.includes(token)) { console.error(message ?? `Stage 9.6 forbidden token: ${token}`); process.exit(1); } };

const files = [
  'src/Avalonia2D.Render2D/Tilemaps/TilemapProjection2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TilemapLargeWorld2D.cs',
  'src/Avalonia2D.Render2D/Spatial/DynamicAabbTree2D.cs',
  'src/Avalonia2D.Render2D/Picking/RenderPickingIndex2D.cs',
  'src/Avalonia2D.Render2D/Tilemaps/TiledJsonTilemapImporter2D.cs',
  'tests/Avalonia2D.Tests/Stage96MassiveWorldSpatialTests.cs',
  'Docs/MASSIVE_WORLDS_SPATIAL_9_6.md'
];
for (const file of files) if (!exists(file)) { console.error(`Missing Stage 9.6 file: ${file}`); process.exit(1); }
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[6-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.6 requires version 0.1.0-alpha.9.6 or later.'); process.exit(1); }
need(read('global.json'), '"version": "8.0.100"');
const packages = read('Directory.Packages.props');
const versions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(x => x[1]);
if (!versions.length || !versions.every(v => v === '11.2.5')) { console.error('Avalonia baseline changed.'); process.exit(1); }

const projection = read('src/Avalonia2D.Render2D/Tilemaps/TilemapProjection2D.cs');
const large = read('src/Avalonia2D.Render2D/Tilemaps/TilemapLargeWorld2D.cs');
const tilemap = read('src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs');
const streaming = read('src/Avalonia2D.Render2D/Tilemaps/TilemapStreaming2D.cs');
const importer = read('src/Avalonia2D.Render2D/Tilemaps/TiledJsonTilemapImporter2D.cs');
const tree = read('src/Avalonia2D.Render2D/Spatial/DynamicAabbTree2D.cs');
const picking = read('src/Avalonia2D.Render2D/Picking/RenderPickingIndex2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage96MassiveWorldSpatialTests.cs');
const demo = read('Demo/Avalonia2D.Demo/Scenes/Stage66SystemsDemo2D.cs') + '\n' + read('Demo/Avalonia2D.Demo/Scenes/Stage6DemoScenes2D.cs');

for (const token of ['TilemapProjectionKind2D', 'Orthogonal', 'IsometricDiamond', 'WorldToTileOffset64', 'double X', 'double Y', 'WorldBoundsToTileRange', 'ToFiniteFloat(', 'checked(tile.X - renderOrigin.X)']) need(projection, token);
for (const token of ['TilemapLargeWorldController2D', 'TryRebase', 'TilemapOriginShift2D', 'TilemapProjection2D.WorldToTile(']) need(large, token);
for (const token of ['WorldToTileOffset64', 'WorldToTileOffset64(direction', 'TryStepCoordinate(', 'TilemapProjection2D.TileToLocal(old, newOrigin', 'Raycast', 'Projection']) need(tilemap, token);
need(streaming, 'TilemapProjection2D.WorldBoundsToTileRange');
for (const token of ['"isometric"', '"base64"', 'ZLibStream', 'GZipStream', 'infinite', 'IdMask']) need(importer, token);
for (const token of ['DynamicAabbTree2D', 'SpatialProxyHandle2D', 'Insert(', 'Remove(', 'Update(', 'QueryPoint(', 'QueryArea(', 'Raycast(', 'ArrayPool']) need(tree, token);
for (const token of ['RenderPickingIndex2D', 'TryPickTop(', 'OrderInLayer', 'StableSequence', 'DynamicAabbTree2D']) need(picking, token);
for (const token of ['TileProjectionKeepsLongOriginSplitBeyondFloatAndDoubleIntegerPrecision', 'TileProjectionRejectsGpuCoordinatesOutsideFiniteFloatRange', 'TileRaycastStopsAtLongCoordinateBoundaryWithoutWrapping', 'TilemapRebaseRejectsLongDeltaOverflowWithoutChangingOrigin', 'DynamicTreeRejectsStaleGenerationAndQueriesUpdatedBounds', 'RenderPickingUsesLayerOrderAndStableSequence', 'TiledImporterReadsIsometricBase64ZlibPayload']) need(tests, token);
need(demo, 'IsometricDiamond');
for (const token of ['Dictionary<long,']) forbid(tree + picking, token);
for (const token of ['CanvasRenderingContext2D', 'WebGL1RenderingContext']) forbid(tree + picking + tilemap, token);
need(read('Docs/MASSIVE_WORLDS_SPATIAL_9_6.md'), 'Stage 9.6');
console.log('Stage 9.6 massive-world/tilemap/spatial/picking validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
