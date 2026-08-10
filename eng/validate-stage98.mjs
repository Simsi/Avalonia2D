import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => { const r = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' }); if (r.status !== 0) process.exit(r.status ?? 1); };
run('validate-stage97.mjs');
run('test-webgl-module.mjs');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const need = (text, token, message) => { if (!text.includes(token)) { console.error(message ?? `Stage 9.8 contract missing: ${token}`); process.exit(1); } };
const forbid = (text, token, message) => { if (text.includes(token)) { console.error(message ?? `Stage 9.8 forbidden token: ${token}`); process.exit(1); } };

const files = [
  'src/Avalonia2D.Render2D/Lighting/Lighting2D.cs',
  'src/Avalonia2D.Render2D/Animation/Animation2D.cs',
  'src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs',
  'src/Avalonia2D.Graphics/RenderGraph2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs',
  'src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs',
  'src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs',
  'src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs',
  'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js',
  'tests/Avalonia2D.Tests/Stage98GpuEffectsRenderGraphTests.cs',
  'Docs/GPU_EFFECTS_RENDERGRAPH_2_0_9_8.md'
];
for (const file of files) if (!exists(file)) { console.error(`Missing Stage 9.8 file: ${file}`); process.exit(1); }

const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[8-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.8 requires version 0.1.0-alpha.9.8 or later.'); process.exit(1); }
need(read('global.json'), '"version": "8.0.100"');
const packages = read('Directory.Packages.props');
const versions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(x => x[1]);
if (!versions.length || !versions.every(v => v === '11.2.5')) { console.error('Avalonia baseline changed.'); process.exit(1); }

const lighting = read('src/Avalonia2D.Render2D/Lighting/Lighting2D.cs');
const animation = read('src/Avalonia2D.Render2D/Animation/Animation2D.cs');
const particles = read('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs');
const graph = read('src/Avalonia2D.Graphics/RenderGraph2D.cs');
const descriptors = read('src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs');
const commands = read('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs');
const types = read('src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs');
const gl = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs');
const webglWriter = read('src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs');
const webgl = read('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js');
const post = read('src/Avalonia2D.Render2D/PostProcessing/PostProcess2D.cs');
const demo = read('Demo/Avalonia2D.Demo/Scenes/Stage68SystemsDemo2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage98GpuEffectsRenderGraphTests.cs');

for (const token of ['LightingStatistics2D', 'LightInstance', 'RhiVertexStepMode2D.Instance']) need(lighting, token);
const stage98Surface = ['emissive', 'normal', 'occlusion'].every(token => lighting.includes(token));
const stage108Surface = ['Emissive', 'Normal', 'Occlusion', 'ShadowMask'].every(token => lighting.includes(token));
if (!stage98Surface && !stage108Surface) { console.error('Stage 9.8 lighting surface contract or Stage 10.8 explicit five-surface successor is missing.'); process.exit(1); }
const stage98LightSubmission = lighting.includes('VisibleLights') && lighting.includes('pass.Draw(4, count)');
const stage108LightSubmission = lighting.includes('SubmittedLightSlots') && (lighting.includes('pass.Draw(4, metadata.SlotHighWater)') || lighting.includes('pass.Draw(4, _denseCount)')) && lighting.includes('uShadowMask');
if (!stage98LightSubmission && !stage108LightSubmission) { console.error('Stage 9.8 lighting submission contract or Stage 10.8 retained GPU-culling successor is missing.'); process.exit(1); }
forbid(lighting, 'for (int i = 0; i < 64', 'Stage 9.8 must not restore the old per-pixel fixed 64-light loop path.');
for (const token of ['AnimationMixer2D', 'AnimationBlendMode2D', 'Additive', 'CrossFade', 'AnimationController2D', 'DefineTrigger', 'SetBoolean', 'AnimationControllerTransition2D', 'EventReached']) need(animation, token);
for (const token of ['RhiResourceResidency2D.GpuMutable', 'MaximumSimulationSubsteps', 'PendingSeconds', 'RadialAcceleration', 'TangentialAcceleration', 'BeginTransformFeedback']) need(particles, token);
for (const token of ['RenderGraphResourceLifetime2D', 'Persistent', 'IRenderGraphPass2D', 'CreateCanvas(', 'AddResolvePass(', 'AliasedTextures', 'PhysicalTextures', 'ResolvePasses', 'ResolveTextureForPass']) need(graph, token);
for (const token of ['SampleCount', 'RenderTarget', 'GpuOnly']) need(descriptors, token);
need(commands, 'ResolveTexture');
for (const token of ['MultisampleRenderTargets', 'FramebufferResolve', 'MaximumSampleCount']) need(types, token);
for (const token of ['ResolveTexture(', '_native.BlitFramebuffer', '_resolveFramebuffers', 'EnsureResolveFramebuffers']) need(gl, token);
if (!webglWriter.includes('internal const ushort Version = 5') && !webglWriter.includes('internal const ushort Version = 6')) { console.error('Stage 9.8 WebGL packet must be ABI v5 or a compatible successor.'); process.exit(1); }
need(webglWriter, 'ResolveTexture');
if (!webgl.includes('PACKET_VERSION = 5') && !webgl.includes('PACKET_VERSION = 6')) { console.error('Stage 9.8 WebGL executor must be ABI v5 or a compatible successor.'); process.exit(1); }
for (const token of ['ResolveTexture: 19', 'renderbufferStorageMultisample', 'blitFramebuffer', 'resolveReadFramebuffer', 'resolveDrawFramebuffer']) need(webgl, token);
for (const token of ['AddBloomColorGrade', 'Bloom', 'ColorGrade']) need(post, token);
for (const token of ['sampleCount:4', 'AddResolvePass', 'emissive']) need(demo, token);
for (const token of ['TransientRenderGraphTexturesAliasOnlyAcrossDisjointLifetimes', 'PersistentRenderGraphTexturesNeverAlias', 'MsaaResolveRecordsDedicatedHardwareResolveCommand', 'LightingRetainsWorldLightsAndSubmitsOneGpuCulledInstancedVolumeDraw', 'GpuParticlesUseGpuMutableStateAndPreserveBackloggedSimulationTime', 'AnimationMixerCombinesOverrideAdditiveMasksAndEvents', 'AnimationControllerUsesTypedTriggerAndCrossFadeTransition']) need(tests, token);
const gpuOnly = lighting + particles + graph + gl + webgl;
for (const token of ['CanvasRenderingContext2D', 'WebGL1RenderingContext', 'System.Drawing.Graphics']) forbid(gpuOnly, token, `Stage 9.8 added forbidden rendering fallback: ${token}`);
need(read('Docs/GPU_EFFECTS_RENDERGRAPH_2_0_9_8.md'), 'Stage 9.8');
console.log('Stage 9.8 GPU lighting/effects/animation/RenderGraph 2.0 validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned, WebGL packet ABI v5+ successor).');
