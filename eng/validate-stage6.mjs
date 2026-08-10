import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Render2D/Sprites/SpriteChangeJournal2D.cs',
  'src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderView2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs',
  'tests/Avalonia2D.Tests/Stage6RetainedRenderingTests.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage6DemoScenes2D.cs',
  'Docs/RETAINED_RENDERING_CONTRACT.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage5.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const spriteRoot = path.join(root, 'src/Avalonia2D.Render2D/Sprites');
const spriteText = fs.readdirSync(spriteRoot)
  .filter(file => file.endsWith('.cs'))
  .map(file => fs.readFileSync(path.join(spriteRoot, file), 'utf8'))
  .join('\n');
const renderer = fs.readFileSync(path.join(spriteRoot, 'SpriteRenderer2D.cs'), 'utf8');
const planner = fs.readFileSync(path.join(spriteRoot, 'SpriteRenderPlanner2D.cs'), 'utf8');
const retained = fs.readFileSync(path.join(spriteRoot, 'RetainedSpriteInstanceBuffer2D.cs'), 'utf8');
const store = fs.readFileSync(path.join(spriteRoot, 'SpriteStore2D.cs'), 'utf8');
const webgl = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs'), 'utf8');
const demo = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs'), 'utf8');

for (const token of [
  'SpriteBatchMode2D.Strict', 'SpriteBatchMode2D.Reorderable', 'BatchGroup',
  'SpriteChangeKind2D.Transform', 'SpriteChangeKind2D.Color', 'SpriteChangeKind2D.Uv', 'SpriteChangeKind2D.Visibility',
  'sealed class RetainedSpriteInstanceBuffer2D', 'DirtyRangeMergeGapInstances', 'MaximumDirtyUploadRanges',
  'BeginFrame', 'ConfigureViewCount', 'TrimExcess', 'BuildDirtyRanges', 'UploadedBytes', 'UploadRangeCount',
  'BuildView', 'ComputeWorldCullBounds', 'SpriteSpatialIndex2D', 'ReorderExplicitGroups',
  'SpriteRenderView2D', 'SetRenderViews', 'TrimRetainedMemory', 'RhiScissorRect2D', 'RenderTarget',
  'RetainedInstanceBytes', 'RenderViewCount', 'CulledSprites', 'ReorderedSprites'
]) {
  if (!spriteText.includes(token)) {
    console.error(`Stage 6 retained-render contract missing token: ${token}`);
    process.exit(1);
  }
}

if (!store.includes('SpriteChangeJournal2D') || !store.includes('ReadChangesSince')) {
  console.error('SpriteStore2D does not expose the bounded Stage 6 change journal.');
  process.exit(1);
}
if (renderer.includes('RhiDynamicBuffer2D _instanceRing') || renderer.includes('instanceBytes = MemoryMarshal.AsBytes(plan.Instances')) {
  console.error('Stage 6 renderer still contains the Stage 4 full-frame instance-ring upload path.');
  process.exit(1);
}
if (!retained.includes('_retiredBuffers') || !retained.includes('Retire(old)')) {
  console.error('Retained buffer replacement is not deferred safely across multi-view command recording.');
  process.exit(1);
}
if (!retained.includes('_resources.WriteBuffer(Buffer, destinationOffset, bytes)') && !retained.includes('_resources.WriteBufferRanges(Buffer')) {
  console.error('Retained instance buffer does not issue partial or bulk sparse range updates.');
  process.exit(1);
}
if (!planner.includes('RadixSortReorderable') || !planner.includes('ReorderByte')) {
  console.error('Explicit reorderable groups are not state-sorted inside bounded runs.');
  process.exit(1);
}
if ((webgl.match(/SubmitRhiPacket\(/g) ?? []).length !== 1) {
  console.error('WebGL RHI device must submit exactly one binary packet call per managed Submit path.');
  process.exit(1);
}
for (const token of ['SpriteCount = 100_000', 'DirtySpriteCount = 1_000', 'BatchMode = SpriteBatchMode2D.Reorderable', 'SetRenderViews', 'stage6-offscreen-target', 'RhiScissorRect2D']) {
  if (!demo.includes(token)) {
    console.error(`Stage 6 demo contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const forbidden of ['Canvas2D', 'SoftwareRenderer', 'WebGL1', 'Object3D', 'Matrix4x4']) {
  if (spriteText.includes(forbidden)) {
    console.error(`Stage 6 sprite path contains forbidden token: ${forbidden}`);
    process.exit(1);
  }
}

console.log('Stage 6 retained rendering/culling/multi-view contract validation passed.');
