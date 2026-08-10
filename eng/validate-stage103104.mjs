import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage101102.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 10.3/10.4 contract token: ${token}`);
  return text;
};
const forbid = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (text.includes(token)) fail(`${file} contains superseded/forbidden Stage 10.3/10.4 path: ${token}`);
};

const required = [
  'src/Avalonia2D.Render2D/Assets/CompiledTextureAsset2D.cs',
  'src/Avalonia2D.Render2D/Atlases/AtlasTileExtensions2D.cs',
  'src/Avalonia2D.Render2D/Text/TextRetainedCaches2D.cs',
  'src/Avalonia2D.Render2D/Text/FontCompilation2D.cs',
  'tests/Avalonia2D.Tests/Stage103104TextureTextTests.cs',
  'Docs/TEXTURE_ARRAY_TEXT_3_0_10_3_10_4.md',
  'CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
for (const file of required) if (!exists(file)) fail(`Missing Stage 10.3/10.4 file: ${file}`);

need('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs', ['DeviceCapabilities', 'UpdateDeviceCapabilities(RhiDeviceCapabilities2D capabilities)']);
need('src/Avalonia2D.Backends.OpenGL/OpenGlSurfacePresenter2D.cs', ['Resources.UpdateDeviceCapabilities(_device.Capabilities)']);
need('src/Avalonia2D.Backends.WebGL/WebGlSurfacePresenter2D.cs', ['Resources.UpdateDeviceCapabilities(_device.Capabilities)']);

const textures = need('src/Avalonia2D.Render2D/Sprites/SpriteTextureRegistry2D.cs', [
  'MaximumTextureArrayLayers', 'CreateEmptyRgba8Array(', 'UpdateRgba8ArrayMipRegion(',
  'UpdatePremultipliedRgba8ArrayMipRegion(', 'RhiTextureDimension2D.Texture2DArray',
  'ArrayPool<byte>.Shared.Rent', 'CopyAndPremultiplyInto('
]);
const spriteTypes = need('src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs', ['int TextureLayer', 'TextureLayer > ushort.MaxValue']);
const spritePlanner = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs', []);
if (!spritePlanner.includes('SizeInBytes = 56') && !spritePlanner.includes('SizeInBytes = 60')) fail('Sprite instance ABI must preserve the Stage 10.3 56-byte layout or the Stage 11.2 60-byte visual-animation successor.');
if (!spritePlanner.includes('TextureLayer = checked((uint)textureLayer)') && !spritePlanner.includes('TextureLayerAndMotion = checked((uint)textureLayer)') && !spritePlanner.includes('TextureLayerAndMotion = (uint)textureLayer | (visualMotionPacked << 16)')) fail('Sprite instance ABI must retain the validated texture-array layer (possibly packed with successor visual-motion state).');
const spriteRenderer = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs', ['iTextureLayer', 'sampler2DArray uSpriteTexture', 'vec3(vUv, float(vTextureLayer))']);

const atlas = need('src/Avalonia2D.Render2D/Atlases/TextureAtlas2D.cs', [
  'class ArrayPoolState', 'AcquireArrayLayer()', '_textures.MaximumTextureArrayLayers',
  '_options.ArrayLayersPerPool == 0', 'ArrayPool<byte>.Shared.Rent'
]);
if (!atlas.includes('GPU array remains retained') && !atlas.includes('_options.PageResidency')) fail('Atlas GPU-array residency must preserve the Stage 10.3 retained contract or the Stage 11.7 owner-restored residency successor.');
need('src/Avalonia2D.Render2D/Atlases/AtlasTypes2D.cs', ['ArrayLayersPerPool', 'ArrayPoolIndex', 'TextureLayer', 'ArrayPoolCount']);
need('src/Avalonia2D.Render2D/Atlases/AtlasSpriteExtensions2D.cs', ['TextureLayer = region.TextureLayer']);
need('src/Avalonia2D.Render2D/Atlases/AtlasTileExtensions2D.cs', ['TextureLayer = region.TextureLayer']);

const tileTypes = need('src/Avalonia2D.Render2D/Tilemaps/TilemapTypes2D.cs', ['public int TextureLayer']);
const tileRenderer = need('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs', ['iTextureLayer', 'sampler2DArray uTileTexture', 'vec3(vUv, float(vTextureLayer))']);

const compiled = need('src/Avalonia2D.Render2D/Assets/CompiledTextureAsset2D.cs', [
  'CompiledTextureAsset2D', 'A2DTEX3\\0', 'CompiledTextureAtlasAsset2D', 'CompiledTextureAtlasGpu2D',
  'CompiledTextureAtlasAssetImporter2D', 'A2DATL3\\0', 'TexturePoolIndex', 'TextureLayer'
]);
need('src/Avalonia2D.Render2D/Assets/TextureAssetManager2D.cs', ['new CompiledTextureAssetImporter2D()', 'new CompiledTextureAtlasAssetImporter2D()']);
need('src/Avalonia2D.Render2D/Text/GlyphAtlas2D.cs', ['ArrayPool<byte>.Shared.Rent']);

need('src/Avalonia2D.Render2D/Text/TextTypes2D.cs', [
  'TextEffect2D', 'RequiredShapingCapabilities', 'AtlasArrayPools', 'LayoutCacheHits', 'ShapingCacheHits'
]);
const textScene = need('src/Avalonia2D.Render2D/Text/TextScene2D.cs', [
  'ContentRevision', 'StyleRevision', 'TransformRevision', 'OrderingRevision',
  'ContentEquivalent(', 'StyleEquivalent('
]);
const textCaches = need('src/Avalonia2D.Render2D/Text/TextRetainedCaches2D.cs', [
  'TextShapingCache2D', 'TextLayoutCache2D', 'LayoutShapedLocal', 'ShapeEquals(', 'LayoutEquals('
]);
const textRenderer = need('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs', [
  'ContentRevision!=snapshot.ContentRevision', 'PatchStateStyle(', 'TranslateLocalInstances(',
  'LayoutCache.GetOrCreate(', 'SizeInBytes = 72', 'iTextureLayer', 'sampler2DArray uGlyphAtlas',
  'vOutlineColor', 'vShadowColor', 'BuildEffectParameters('
]);
const shaping = need('src/Avalonia2D.Render2D/Text/TextShaping2D.cs', [
  'TextShapingCapability2D', 'ITextShaperCapabilities2D', 'ExternalTextShaper2D',
  'GetRequiredCapabilities(', 'IndicComplexShaping', 'UnicodeBidi', 'RequireForDescriptor(',
  'Register a production ITextShaper2D backend'
]);
need('src/Avalonia2D.Render2D/Text/TextLayoutEngine2D.cs', ['LayoutShapedLocal(', 'RequireForDescriptor(shaper, descriptor)']);

const fontCompilation = need('src/Avalonia2D.Render2D/Text/FontCompilation2D.cs', [
  'IFontCompiler2D', 'ExternalFontCompiler2D', 'PortableTrueTypeFontCompiler2D',
  'FontOutlineKind2D.Cff', 'FontOutlineKind2D.Cff2', 'FontCompilerRouter2D', 'A2DFONT3'
]);
need('src/Avalonia2D.Render2D/Text/FontAsset2D.cs', ['MagicV3 = "A2DFONT3"', 'FontUnicodeMapping2D', 'EnumerateUnicodeMappings()']);
need('src/Avalonia2D.Render2D/Text/OpenTypeFontCompiler2D.cs', ['FontCompilerRouter2D.Compile', 'ProductionCompiler', "TrueType 'glyf/loca'"]);

need('src/Avalonia2D.Engine/Serialization/EngineSceneSerializer2D.cs', ['textureLayer', 'requiredShaping', 'outlineColor', 'shadowOffset']);

const tests = need('tests/Avalonia2D.Tests/Stage103104TextureTextTests.cs', [
  'SpriteTextureRegistryUsesOneTexture2DArrayContractForStandaloneAndArrayAssets',
  'AtlasAutomaticallySplitsPoolsAtPublishedHardwareArrayLayerLimit',
  'AtlasLogicalPagesShareStableTextureArrayPoolAndExposeLayerBindings',
  'CompiledTextureA2dtex3RoundTripsEveryLayerAndMip',
  'CompiledAtlasA2datl3RoundTripsTexturePoolsAndLayerBindings',
  'TextScenePublishesIndependentContentStyleTransformAndOrderingRevisions',
  'TextLayoutCacheIgnoresStyleTransformAndOrderingButInvalidatesContent',
  'ComplexTextAutomaticallyRequiresProductionShaperCapabilities',
  'A2dFont3PreservesUnicodeMappingsAndShapingMetadata',
  'CffAndCff2DoNotRouteIntoPortableTrueTypeCompiler'
]);
const demo = need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', [
  'Stage 10.1–10.8', 'stage10-array-atlas', 'ArrayLayersPerPool = 8', 'WithAtlasRegion',
  'ARRAY TEXT ', 'TextEffect2D', 'Only the low-frequency digit edit changes ContentRevision'
]);
{ const mainView = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['LayoutCacheHits', 'ShapingCacheHits', 'AtlasArrayPools']); if (!mainView.includes('Stage 10.8') && !mainView.includes('Stage 10.10')) fail('MainView must identify Stage 10.8 or its Stage 10.10 successor.'); }

for (const [file, text] of [
  ['SpriteRenderer2D.cs', spriteRenderer], ['TilemapRenderer2D.cs', tileRenderer], ['TextRenderer2D.cs', textRenderer]
]) {
  for (const token of ['uniform highp sampler2D uSpriteTexture', 'uniform highp sampler2D uTileTexture', 'uniform highp sampler2D uGlyphAtlas'])
    if (text.includes(token)) fail(`${file} still contains legacy 2D sampler path: ${token}`);
}
if (atlas.includes('_textures.Destroy(page.Texture)')) fail('TextureAtlas2D must not destroy a retained array pool when one logical page becomes empty.');

const gpuPath = [textures, spriteTypes, spritePlanner, spriteRenderer, atlas, tileTypes, tileRenderer, compiled, textRenderer, shaping, fontCompilation].join('\n');
for (const forbidden of ['SoftwareRenderer2D', 'CpuRenderer2D', 'CpuRasterizer2D', 'CanvasRenderingContext2D', 'WebGL1RenderingContext'])
  if (gpuPath.includes(forbidden)) fail(`Stage 10.3/10.4 introduced forbidden rendering fallback token: ${forbidden}`);

for (const file of ['CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'Docs/TECHNICAL_AUDIT_AND_PLAN.md']) {
  const text = read(file);
  if (!text.includes('Stage 10.5') && !text.includes('Stage 10.10'))
    fail(`${file} must document Stage 10.5 or the Stage 10.10 successor checkpoint.`);
  if (!text.includes('Stage 10.4') && !text.includes('Stage 10.6') && !text.includes('Stage 10.8') && !text.includes('Stage 10.10'))
    fail(`${file} must document Stage 10.4 or a later successor checkpoint.`);
}
need('Docs/TEXTURE_ARRAY_TEXT_3_0_10_3_10_4.md', ['Texture2DArray', 'A2DTEX3', 'A2DATL3', 'A2DFONT3', 'Stage 10.5']);
void textScene; void textCaches; void tests; void demo;

console.log('Stage 10.3 Texture/Atlas/Streaming 5.0 + Stage 10.4 Text 3.0 validation passed.');
