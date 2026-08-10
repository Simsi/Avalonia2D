import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Render2D/Avalonia2D.Render2D.csproj',
  'src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteStore2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteTextureRegistry2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs',
  'tests/Avalonia2D.Tests/SpriteStore2DTests.cs',
  'Docs/SPRITE_RENDERER_CONTRACT.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 4 files:\n${missing.join('\n')}`);
  process.exit(1);
}

for (const script of ['validate-stage3.mjs']) {
  const result = spawnSync(process.execPath, [path.join(import.meta.dirname, script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}

const renderRoot = path.join(root, 'src/Avalonia2D.Render2D');
const files = [];
function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walk(full);
    else if (entry.name.endsWith('.cs')) files.push(full);
  }
}
walk(renderRoot);
const text = files.map(file => fs.readFileSync(file, 'utf8')).join('\n');
for (const forbidden of ['Object3D', 'Scene3D', 'Matrix4x4', 'RenderTargetBitmap', 'Canvas2D', 'SoftwareRenderer']) {
  if (text.includes(forbidden)) {
    console.error(`Stage 4 renderer contains forbidden token: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of [
  'sealed class SpriteStore2D', 'record struct SpriteHandle2D', 'uint StoreId', 'uint Generation',
  'SpriteSnapshotBuffer2D[]', 'new(), new(), new()', 'sealed class SpriteRenderer2D',
  'SpriteGpuInstance2D', 'SizeInBytes = 56', 'sprite-unit-quad', 'RhiVertexStepMode2D.Instance',
  'RhiBlendState2D.PremultipliedAlpha', 'StableSequence', 'Layer', 'OrderInLayer',
  'SpriteSampling2D.Nearest', 'SpriteSampling2D.Linear', 'uSpriteTexture',
  'iUvRect', 'iColor', 'iFlags', 'SpriteFlags2D.FlipX', 'SpriteFlags2D.FlipY', 'SpriteFlags2D.PixelSnap',
  'RadixSortStrictOrder', 'StableSequence', 'TextureTransitions', 'FilterTransitions'
]) {
  if (!text.includes(token)) {
    console.error(`Stage 4 sprite contract missing token: ${token}`);
    process.exit(1);
  }
}

const recordFrame = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs'), 'utf8')
  .split('public void RecordFrame')[1]?.split('public void Dispose')[0] ?? '';
for (const forbidden of ['new SpriteGpuInstance2D[', '.ToArray()', 'OrderBy(', 'ThenBy(', 'Select(']) {
  if (recordFrame.includes(forbidden)) {
    console.error(`Stage 4 warmed RecordFrame contains allocation-prone token: ${forbidden}`);
    process.exit(1);
  }
}

const stage4Demo = path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage4SpriteDemo2D.cs');
const stage5Demo = path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage5TextureAtlasDemo2D.cs');
if (fs.existsSync(stage4Demo)) {
  const demo = fs.readFileSync(stage4Demo, 'utf8');
  for (const token of ['SpriteCount = 20_000', 'SpriteBatchStress', 'StableLayerOrder', 'FilteringAndTransforms', 'SpriteFlags2D.PixelSnap']) {
    if (!demo.includes(token)) {
      console.error(`Stage 4 demo contract missing: ${token}`);
      process.exit(1);
    }
  }
} else if (!fs.existsSync(stage5Demo)) {
  console.error('Neither the Stage 4 demo nor its Stage 5 successor exists.');
  process.exit(1);
}


const solution = fs.readFileSync(path.join(root, 'Avalonia2D.sln'), 'utf8');
if (!solution.includes('src\\Avalonia2D.Render2D\\Avalonia2D.Render2D.csproj')) {
  console.error('Avalonia2D.Render2D project is not included in the solution.');
  process.exit(1);
}

console.log(`Stage 4 sprite renderer contract validation passed (${files.length} Render2D C# files).`);
