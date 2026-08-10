import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'Avalonia2D.sln',
  'src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiDynamicBuffer2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiPipelineCache2D.cs',
  'src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs',
  'src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs',
  'src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs',
  'src/Avalonia2D.Graphics/RenderSurface2D.cs',
  'tests/Avalonia2D.Tests/RhiResourceRegistry2DTests.cs',
  'tests/Avalonia2D.Tests/RhiCommandEncoder2DTests.cs',
  'tests/Avalonia2D.Tests/RhiDescriptor2DTests.cs',
  'Docs/RHI_CONTRACT.md', 'Docs/WEBGL_PACKET.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 2 files:\n${missing.join('\n')}`);
  process.exit(1);
}

for (const script of ['validate-source.mjs', 'validate-architecture.mjs']) {
  const result = spawnSync(process.execPath, [path.join(import.meta.dirname, script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}
const webGlPath = path.join(root, 'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js');
for (const args of [['--check', webGlPath], [path.join(import.meta.dirname, 'test-webgl-module.mjs')]]) {
  const result = spawnSync(process.execPath, args, { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}

const allText = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs'), 'utf8') +
  fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs'), 'utf8') +
  fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs'), 'utf8') +
  fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiSubmission2D.cs'), 'utf8') +
  fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiPipelineCache2D.cs'), 'utf8');
for (const token of ['RhiBlendState2D', 'RhiDepthStencilState2D', 'RhiViewport2D', 'RhiScissorRect2D',
  'Texture2DArray', 'WriteTextureRegion', 'RhiDynamicBuffer2D', 'CopyBufferToBuffer', 'RhiSubmissionFence2D', 'RhiPipelineCache2D']) {
  if (!allText.includes(token) && !fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs'), 'utf8').includes(token) &&
      !fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiDynamicBuffer2D.cs'), 'utf8').includes(token)) {
    console.error(`Stage 2 RHI contract missing token: ${token}`);
    process.exit(1);
  }
}

const webGl = fs.readFileSync(webGlPath, 'utf8');
for (const token of ["getContext('webgl2'", 'submitRhiPacket', 'drawArraysInstanced', 'texSubImage3D',
  'framebufferTextureLayer', 'fenceSync', 'CPU, Canvas2D and WebGL1 fallbacks are disabled']) {
  if (!webGl.includes(token)) {
    console.error(`WebGL2 executor contract missing: ${token}`);
    process.exit(1);
  }
}
for (const forbidden of ['renderClear(', 'ExecuteBackendStage', "getContext('2d'", "getContext('webgl'"]) {
  if (webGl.includes(forbidden)) {
    console.error(`Forbidden WebGL2 fallback/bypass token: ${forbidden}`);
    process.exit(1);
  }
}

const openGl = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs'), 'utf8');
for (const token of ['DrawArraysInstanced', 'FramebufferTextureLayer', 'CopyBufferSubData', 'FenceSync', 'BeginTimeElapsedQuery', 'ApplyDelta', 'Execute(commandBuffer']) {
  if (!openGl.includes(token)) {
    console.error(`OpenGL executor contract missing: ${token}`);
    process.exit(1);
  }
}

console.log('Stage 2 raster-RHI contract validation passed.');
