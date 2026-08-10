import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Graphics/RenderGraph2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs',
  'src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs',
  'src/Avalonia2D.Backends.OpenGL/OpenGlRhiNative2D.cs',
  'src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs',
  'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js',
  'src/Avalonia2D.Render2D/Sprites/SpriteSpatialIndex2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs',
  'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs',
  'tests/Avalonia2D.Tests/Stage64RenderGraphSprite2Tests.cs',
  'Docs/RHI_RENDERGRAPH_SPRITE_HARDENING_6_4.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6.4 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage62.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const graph = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/RenderGraph2D.cs'), 'utf8');
const rhiTypes = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs'), 'utf8');
const descriptors = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs'), 'utf8');
const commands = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs'), 'utf8');
const registry = fs.readFileSync(path.join(root, 'src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs'), 'utf8');
const webglDevice = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs'), 'utf8');
const glDevice = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs'), 'utf8');
const glNative = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.OpenGL/OpenGlRhiNative2D.cs'), 'utf8');
const packet = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs'), 'utf8');
const webgl = fs.readFileSync(path.join(root, 'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js'), 'utf8');
const spatial = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteSpatialIndex2D.cs'), 'utf8');
const planner = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs'), 'utf8');
const renderer = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs'), 'utf8');
const spriteTypes = fs.readFileSync(path.join(root, 'src/Avalonia2D.Render2D/Sprites/SpriteTypes2D.cs'), 'utf8');
const demo = fs.readFileSync(path.join(root, 'Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs'), 'utf8');
const tests = fs.readFileSync(path.join(root, 'tests/Avalonia2D.Tests/Stage64RenderGraphSprite2Tests.cs'), 'utf8');
const packages = fs.readFileSync(path.join(root, 'Directory.Packages.props'), 'utf8');

for (const token of ['RenderGraphBuilder2D', 'RenderGraphPassBuilder2D', 'SurfaceRelative(', 'BuildExecutionOrder', 'reads transient texture', 'previous writer discarded', 'loads transient texture', 'DestroyGpuResources']) {
  if (!graph.includes(token)) {
    console.error(`Stage 6.4 render-graph contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['FramebufferInvalidation', 'DepthRange', 'RenderGraph', 'RhiColorSpace2D']) {
  if (!rhiTypes.includes(token)) {
    console.error(`Stage 6.4 RHI feature/color-space contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['Rgba8UnormSrgb', 'ColorSpace =>', 'RhiBlendState2D Opaque', 'RhiBlendState2D Additive', 'RhiBlendState2D Multiply', 'RhiBlendState2D Screen']) {
  if (!descriptors.includes(token)) {
    console.error(`Stage 6.4 compositing descriptor contract missing token: ${token}`);
    process.exit(1);
  }
}
const legacyMsaaContract = descriptors.includes('sampleCount != 1') && descriptors.includes('no software fallback');
const stage98HardwareMsaa = descriptors.includes('sampleCount > 1') && descriptors.includes('Resolve into a single-sample texture') && descriptors.includes('no software fallback');
if (!legacyMsaaContract && !stage98HardwareMsaa) {
  console.error('Portable Stage 6.4+ MSAA contract must either reject unsupported MSAA or use the Stage 9.8 explicit hardware-resolve successor, never a software fallback.');
  process.exit(1);
}
for (const token of ['if (_pipeline == pipeline) return;', 'if (_viewport == viewport) return;', 'if (_bindGroup == bindGroup) return;', 'if (_indexBuffer == slice && _indexFormat == format) return;', 'must use Discard/Discard depth semantics']) {
  if (!commands.includes(token)) {
    console.error(`Stage 6.4 command-state suppression missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['SupportsFramebufferInvalidation', 'InvalidateFramebuffer', 'SetDepthRange']) {
  if (!glNative.includes(token)) {
    console.error(`Stage 6.4 OpenGL native pass contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['InvalidateLoadAttachments', 'InvalidateStoreAttachments', 'ConfiguredVertexBuffers', 'ConfiguredIndexBuffer', '_pipelineStateDirty', 'ApplyFramebufferColorSpace', 'GlFramebufferSrgb', 'SetBlendConstant(ColorRgba2D.Transparent)']) {
  if (!glDevice.includes(token)) {
    console.error(`Stage 6.4 OpenGL state/cache/color contract missing token: ${token}`);
    process.exit(1);
  }
}
if (!packet.includes('internal const ushort Version = 3') && !packet.includes('internal const ushort Version = 4') && !packet.includes('internal const ushort Version = 5') && !packet.includes('internal const ushort Version = 6')) {
  console.error('Stage 6.4 WebGL packet contract is missing a supported v3/v4/v5 packet version.');
  process.exit(1);
}
if (packet.includes('_interop')) {
  console.error('Stage 6.4 WebGL packet writer still contains the unconditional interop copy buffer.');
  process.exit(1);
}
for (const forbidden of ['Buffer.BlockCopy', 'GC.AllocateUninitializedArray<byte>(packetLength)', 'new byte[packetLength]']) {
  if (packet.includes(forbidden)) {
    console.error(`Stage 6.4 WebGL packet writer reintroduced exact-size full-packet churn: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of ['packetLength = _position', 'packet high-water mark']) {
  if (!packet.includes(token)) {
    console.error(`Stage 6.4 WebGL packet contract missing token: ${token}`);
    process.exit(1);
  }
}
const registryHasLegacyEmptyDelta = registry.includes('afterSerial == current') && registry.includes('ImmutableArray<RhiRegistryChange2D>.Empty');
const registryHasReusableDelta = registry.includes('afterSerial == current') && registry.includes('RhiRegistryDeltaBuffer2D') && (registry.includes('return destination.Seal();') || registry.includes('Array.Empty<RhiRegistryChange2D>()'));
if (!registryHasLegacyEmptyDelta && !registryHasReusableDelta) {
  console.error('Stage 6.4 registry must have an allocation-free steady no-change delta fast path.');
  process.exit(1);
}
const legacySerialGuard = glDevice.includes('registry.Serial != _registrySerial') && webglDevice.includes('registry.Serial != _registrySerial');
const hardenedSubmissionLease = glDevice.includes('registry.BeginSubmission(') && webglDevice.includes('registry.BeginSubmission(') && registry.includes('RhiRegistrySubmissionLease2D');
const ownedSubmissionDelta = glDevice.includes('CaptureSubmissionDelta(') && webglDevice.includes('CaptureSubmissionDelta(') && registry.includes('AcknowledgeSubmission(');
if (!legacySerialGuard && !hardenedSubmissionLease && !ownedSubmissionDelta) {
  console.error('Stage 6.4+ backends must protect registry payload lifetime with a serial guard, submission lease, or the Stage 9.2 owned-delta/ACK successor.');
  process.exit(1);
}
if (!webgl.includes('PACKET_VERSION = 3') && !webgl.includes('PACKET_VERSION = 4') && !webgl.includes('PACKET_VERSION = 5') && !webgl.includes('PACKET_VERSION = 6')) {
  console.error('Stage 6.4 WebGL2 executor is missing a supported v3/v4/v5 packet version.');
  process.exit(1);
}
for (const token of ['packetLength', 'gl.invalidateFramebuffer', '0x8D00, 0x8D20', 'gl.depthRange', 'configuredVertexBuffers', 'configuredIndexBuffer', 'blendR: 0', 'host.packetReader', 'handleInto(state.handle0)', 'uniformBufferOffsetAlignment', 'invalidateExecutionBindings(host)']) {
  if (!webgl.includes(token)) {
    console.error(`Stage 6.4 WebGL2 executor contract missing token: ${token}`);
    process.exit(1);
  }
}
if (!webgl.includes('vertexBufferMap') && !webgl.includes('vertexBufferLayouts')) {
  console.error('Stage 6.4+ WebGL2 executor must retain vertex-slot lookup state (legacy map or direct indexed successor).');
  process.exit(1);
}
for (const forbidden of ['Array.Sort(', 'CacheOrderComparer', 'ReorderableStateComparer']) {
  if (planner.includes(forbidden)) {
    console.error(`Stage 6.4 planner retains comparison-sort path: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of ['RadixSortStrictOrder', 'RadixSortReorderable', '_radixCounts', 'BlendMode', 'ShaderVariant']) {
  if (!planner.includes(token)) {
    console.error(`Stage 6.4 radix/material planner contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const forbidden of ['.IndexOf(', 'QueryAll']) {
  if (spatial.includes(forbidden)) {
    console.error(`Stage 6.4 spatial index retains O(cell scan)/dense fallback: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of ['_fineCells', '_coarseCells', '_largeSlots', 'Membership[]', 'RemoveGridMemberships', 'maximumFineCellsPerSprite', 'maximumCoarseCellsPerSprite']) {
  if (!spatial.includes(token)) {
    console.error(`Stage 6.4 two-tier/intrusive spatial contract missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['SpriteBlendMode2D', 'SpriteShaderVariant2D', 'AlphaCutoff', 'BlendTransitions', 'ShaderTransitions']) {
  if (!spriteTypes.includes(token)) {
    console.error(`Stage 6.4 sprite material API missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['_pipelines', 'Rgba8UnormSrgb', 'ResolveBlendState', 'GrayscaleFragmentShaderSource', 'iAlphaCutoff']) {
  if (!renderer.includes(token)) {
    console.error(`Stage 6.4 sprite pipeline matrix missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['BlendModesAndSrgb', 'SpriteBlendMode2D.Multiply', 'SpriteBlendMode2D.Screen', 'SpriteShaderVariant2D.Grayscale', 'blend-srgb-offscreen', 'blend-presentation']) {
  if (!demo.includes(token)) {
    console.error(`Stage 6.4 compositing showcase missing token: ${token}`);
    process.exit(1);
  }
}
for (const token of ['RenderGraphRetainsTransientTargetsAndOrdersReadAfterWrite', 'RenderGraphRejectsReadOrLoadAfterDiscardedContents', 'SpriteBlendModeIsPartOfTheBatchState', 'SpriteShaderVariantIsPartOfTheBatchState', 'CommandEncoderSuppressesRedundantPassStateCommands', 'SpatialIndexUsesCoarseAndLargeTiersAndRemovesWithoutCellSearch', 'PassWithoutDepthRejectsDefinedDepthSemantics']) {
  if (!tests.includes(token)) {
    console.error(`Stage 6.4 regression test missing: ${token}`);
    process.exit(1);
  }
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5')) {
  console.error(`Stage 6.4 must remain exactly pinned to Avalonia 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}
if (/Version="12\./.test(packages)) {
  console.error('Avalonia 12 is explicitly forbidden for this engine.');
  process.exit(1);
}

const jsSyntax = spawnSync(process.execPath, ['--check', path.join(root, 'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js')], { stdio: 'inherit' });
if (jsSyntax.status !== 0) process.exit(jsSyntax.status ?? 1);
const jsContract = spawnSync(process.execPath, [path.join(root, 'eng/test-webgl-module.mjs')], { stdio: 'inherit' });
if (jsContract.status !== 0) process.exit(jsContract.status ?? 1);

console.log('Stage 6.4 RHI/render-graph/compositing and Sprite Renderer 2.0 validation passed (Avalonia 11.2.5 pinned).');
