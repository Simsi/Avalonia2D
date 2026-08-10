import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => { const r = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' }); if (r.status !== 0) process.exit(r.status ?? 1); };
run('validate-stage94.mjs');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const need = (text, token, message) => { if (!text.includes(token)) { console.error(message ?? `Stage 9.5 contract missing: ${token}`); process.exit(1); } };
const forbid = (text, token, message) => { if (text.includes(token)) { console.error(message ?? `Stage 9.5 forbidden token: ${token}`); process.exit(1); } };

const files = [
  'src/Avalonia2D.Render2D/Text/TextShaping2D.cs',
  'src/Avalonia2D.Render2D/Text/OpenTypeFontCompiler2D.cs',
  'src/Avalonia2D.Render2D/Text/FontAsset2D.cs',
  'src/Avalonia2D.Render2D/Text/GlyphAtlas2D.cs',
  'src/Avalonia2D.Render2D/Text/TextLayoutEngine2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorScene2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs',
  'src/Avalonia2D.Render2D/Clipping/ClipMaskRenderer2D.cs',
  'tests/Avalonia2D.Tests/Stage95ProductionTextVectorClippingTests.cs',
  'Docs/PRODUCTION_TEXT_VECTOR_CLIPPING_9_5.md'
];
for (const file of files) if (!exists(file)) { console.error(`Missing Stage 9.5 file: ${file}`); process.exit(1); }

const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[5-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.5 requires version 0.1.0-alpha.9.5 or later.'); process.exit(1); }
const packages = read('Directory.Packages.props');
need(read('global.json'), '"version": "8.0.100"');
const versions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(x => x[1]);
if (!versions.length || !versions.every(v => v === '11.2.5')) { console.error('Avalonia baseline changed.'); process.exit(1); }

const shaping = read('src/Avalonia2D.Render2D/Text/TextShaping2D.cs');
const font = read('src/Avalonia2D.Render2D/Text/FontAsset2D.cs');
const compiler = read('src/Avalonia2D.Render2D/Text/OpenTypeFontCompiler2D.cs');
const atlas = read('src/Avalonia2D.Render2D/Text/GlyphAtlas2D.cs');
const textRenderer = read('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs');
const vectorPath = read('src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs');
const vectorScene = read('src/Avalonia2D.Render2D/Shapes/VectorScene2D.cs');
const vectorRenderer = read('src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs');
const engine = read('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs');
const entity = read('src/Avalonia2D.Engine/Entity2D.cs');
const renderArch = read('src/Avalonia2D.Render2D/Rendering/RenderArchitecture2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage95ProductionTextVectorClippingTests.cs');

for (const token of ['ITextShaper2D', 'OpenTypeTextShaper2D', 'AssignClusters(', 'BuildDirectionalRuns(', 'ApplyJoiningForms(', 'FindJoiningNeighbor(', 'cp == 0x200C', 'ApplyLigatures(', 'ApplyPairPositioning(', 'TextScript2D', 'TextBidiClass2D']) need(shaping, token);
for (const token of ['GlyphDistanceFieldKind2D', 'GlyphId', 'ShapingData', 'TryGetGlyphById']) need(font, token);
for (const token of ['OpenTypeFontCompiler2D', 'ParseGsub', 'ParseGpos', 'CFF', 'var sdf = new byte[', 'RequireGlyphRange(', 'cmap/GSUB/GPOS references a glyph id outside maxp.numGlyphs', '_tables.TryAdd']) need(compiler, token);
need(atlas, 'GlyphDistanceFieldKind2D.Msdf');
for (const token of ['float median3(vec3 s)', 'fwidth(sd)', '_stencilPipelines']) need(textRenderer, token);
for (const token of ['QuadraticTo(', 'CubicTo(', 'VectorFillRule2D', 'VectorLineJoin2D', 'VectorLineCap2D', 'antialiasFringe', 'var side = cross > 0f ? -1f : 1f;', 'AppendStrokeFringes(']) need(vectorPath, token);
for (const token of ['VectorScene2D', 'OrderingPublicationVersion', 'VectorMeshSnapshot2D']) need(vectorScene, token);
for (const token of ['PrepareLayeredFrame(', 'CollectPreparedLayers(', 'RecordPreparedLayer(', 'ReadChangedSlotsSince(', 'DirtyIndexSet2D', '_stencilPipelines', 'VectorPaintKind2D.LinearGradient', 'VectorPaintKind2D.RadialGradient']) need(vectorRenderer, token);
for (const token of ['public VectorMeshRenderer2D Vectors', 'Vectors.PrepareLayeredFrame', 'Vectors.RecordPreparedLayer']) need(engine, token);
if (!engine.includes('Vectors.CollectPreparedLayers') && !engine.includes('_renderQueue.Build(Sprites, Shapes, Vectors, Text')) {
  console.error('Stage 9.5/10.2 vector renderer is not connected to the unified layer schedule.');
  process.exit(1);
}
need(entity, 'AddVector(');
need(renderArch, 'int VectorLayers');
for (const token of ['ShaperUsesGlyphIdsLigaturesAndPairPositioning', 'VectorFillSupportsCurvesHolesAndCoverageFringe',
  'VectorStrokeBuildsCoverageFringeForDashesAndRoundCaps', 'VectorStrokeJoinUsesOutsideOfTurn', 'ArabicJoiningSkipsTransparentMarksAndHonorsZwnjBarrier', 'StencilCanvasRequiresExplicitDepth24Stencil8Target', 'VectorMeshesParticipateInHighLevelEntityPublication']) need(tests, token);

const gpuOnly = shaping + compiler + atlas + textRenderer + vectorPath + vectorRenderer;
for (const token of ['SKCanvas', 'System.Drawing.Graphics', 'CanvasRenderingContext2D', 'WebGL1RenderingContext']) forbid(gpuOnly, token, `Stage 9.5 added forbidden rendering fallback: ${token}`);
need(read('Docs/PRODUCTION_TEXT_VECTOR_CLIPPING_9_5.md'), 'Stage 9.5');
console.log('Stage 9.5 production text/vector/clipping validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
