import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Render2D/Atlases/AtlasTypes2D.cs',
  'src/Avalonia2D.Render2D/Atlases/TextureAtlasAllocator2D.cs',
  'src/Avalonia2D.Render2D/Atlases/TextureAtlas2D.cs',
  'src/Avalonia2D.Render2D/Atlases/TextureAtlasBuilder2D.cs',
  'src/Avalonia2D.Render2D/Atlases/AtlasManager2D.cs',
  'src/Avalonia2D.Render2D/Atlases/AtlasSpriteExtensions2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage5TextureAtlasDemo2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage5DemoScenes2D.cs',
  'tests/Avalonia2D.Tests/TextureAtlas2DTests.cs',
  'Docs/TEXTURE_ATLAS_CONTRACT.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 5 files:\n${missing.join('\n')}`);
  process.exit(1);
}

for (const script of ['validate-stage4.mjs']) {
  const result = spawnSync(process.execPath, [path.join(import.meta.dirname, script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}

const atlasRoot = path.join(root, 'src/Avalonia2D.Render2D/Atlases');
const atlasText = fs.readdirSync(atlasRoot)
  .filter(file => file.endsWith('.cs'))
  .map(file => fs.readFileSync(path.join(atlasRoot, file), 'utf8'))
  .join('\n');
const textureRegistry = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteTextureRegistry2D.cs'), 'utf8');
const renderer = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs'), 'utf8');
const demo = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage5TextureAtlasDemo2D.cs'), 'utf8');

for (const token of [
  'record struct AtlasRegionHandle2D', 'uint AtlasId', 'uint Generation',
  'sealed class TextureAtlas2D', 'sealed class TextureAtlasBuilder2D', 'sealed class AtlasManager2D',
  'TextureAtlasMutability2D.Static', 'TextureAtlasMutability2D.Dynamic',
  'TextureAtlasMipPolicy2D.Generate', 'TextureAtlasPackingPolicy2D.BestAreaFitDescending',
  'PaddingPixels', 'ExtrusionPixels', 'UvInsetPixels', 'BuildAllocationUpload',
  'UpdatePremultipliedRgba8ArrayRegion', 'DestroyEmptyPage', 'TextureAtlasPageAllocator2D',
  'WithAtlasRegion', 'AtlasManagerStatistics2D', 'TextureAtlasCapacityException2D'
]) {
  if (!atlasText.includes(token)) {
    console.error(`Stage 5 atlas contract missing token: ${token}`);
    process.exit(1);
  }
}

for (const token of ['CreateEmptyRgba8', 'CreateMipmappedRgba8', 'RecordPendingMipmaps', '_lastGeneratedContext', '_mipmapsDirty']) {
  if (!textureRegistry.includes(token)) {
    console.error(`Stage 5 texture registry contract missing token: ${token}`);
    process.exit(1);
  }
}
if (!renderer.includes('Textures.RecordPendingMipmaps(encoder, context.ContextGeneration)')) {
  console.error('SpriteRenderer2D does not record pending atlas mip generation before the render pass.');
  process.exit(1);
}
for (const token of [
  'StaticRegionCount = 256', 'DynamicRegionCount = 64', 'MultiPageRegionCount = 72',
  'TextureAtlasBuilder2D', 'CreateDynamic', 'UpdateRegion', 'MipLevels = 4',
  'StaticAtlasBatching', 'DynamicAtlasUploads', 'MultiPageAndBleed'
]) {
  if (!demo.includes(token)) {
    console.error(`Stage 5 demo contract missing token: ${token}`);
    process.exit(1);
  }
}

for (const forbidden of ['RenderTargetBitmap', 'SoftwareRenderer', 'Canvas2D', 'Object3D', 'Matrix4x4']) {
  if (atlasText.includes(forbidden)) {
    console.error(`Stage 5 atlas path contains forbidden token: ${forbidden}`);
    process.exit(1);
  }
}

console.log('Stage 5 texture-atlas contract validation passed.');
