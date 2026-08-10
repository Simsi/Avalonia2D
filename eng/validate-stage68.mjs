import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Graphics/CompositeFrameSource2D.cs',
  'src/Avalonia2D.Render2D/Text/FontAsset2D.cs',
  'src/Avalonia2D.Render2D/Text/TextTypes2D.cs',
  'src/Avalonia2D.Render2D/Text/TextLayoutEngine2D.cs',
  'src/Avalonia2D.Render2D/Text/GlyphAtlas2D.cs',
  'src/Avalonia2D.Render2D/Text/TextScene2D.cs',
  'src/Avalonia2D.Render2D/Text/TextRenderer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeTypes2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeScene2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs',
  'src/Avalonia2D.Render2D/Clipping/ClipStack2D.cs',
  'src/Avalonia2D.Render2D/Clipping/ClipMaskRenderer2D.cs',
  'src/Avalonia2D.Render2D/Animation/Animation2D.cs',
  'src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs',
  'src/Avalonia2D.Render2D/Lighting/Lighting2D.cs',
  'src/Avalonia2D.Render2D/PostProcessing/PostProcess2D.cs',
  'src/Avalonia2D.Render2D/PostProcessing/CustomPostProcessPass2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage68DemoFontFactory2D.cs',
  'Demo/Avalonia2D.Demo/Scenes/Stage68SystemsDemo2D.cs',
  'tests/Avalonia2D.Tests/Stage68TextAnimationGpuEffectsTests.cs',
  'Docs/TEXT_VECTOR_ANIMATION_GPUFX_6_8.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 6.8 files:\n${missing.join('\n')}`);
  process.exit(1);
}

const previous = spawnSync(process.execPath, [path.join(import.meta.dirname, 'validate-stage66.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const textFont = read('src/Avalonia2D.Render2D/Text/FontAsset2D.cs');
const textLayout = read('src/Avalonia2D.Render2D/Text/TextLayoutEngine2D.cs');
const textShapingPath = path.join(root, 'src/Avalonia2D.Render2D/Text/TextShaping2D.cs');
const textShaping = fs.existsSync(textShapingPath) ? fs.readFileSync(textShapingPath, 'utf8') : '';
const glyphAtlas = read('src/Avalonia2D.Render2D/Text/GlyphAtlas2D.cs');
const textScene = read('src/Avalonia2D.Render2D/Text/TextScene2D.cs');
const textRenderer = read('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs');
const shapeTypes = read('src/Avalonia2D.Render2D/Shapes/ShapeTypes2D.cs');
const shapes = read('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs');
const vectorPath = read('src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs');
const vectorRenderer = read('src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs');
const clipStack = read('src/Avalonia2D.Render2D/Clipping/ClipStack2D.cs');
const clipMask = read('src/Avalonia2D.Render2D/Clipping/ClipMaskRenderer2D.cs');
const animation = read('src/Avalonia2D.Render2D/Animation/Animation2D.cs');
const rhiTypes = read('src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs');
const rhiDescriptors = read('src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs');
const rhiCommands = read('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs');
const renderGraph = read('src/Avalonia2D.Graphics/RenderGraph2D.cs');
const glNative = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiNative2D.cs');
const glDevice = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs');
const webglDevice = read('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs');
const packet = read('src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs');
const webgl = read('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js');
const particles = read('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs');
const lighting = read('src/Avalonia2D.Render2D/Lighting/Lighting2D.cs');
const post = read('src/Avalonia2D.Render2D/PostProcessing/PostProcess2D.cs');
const customPost = read('src/Avalonia2D.Render2D/PostProcessing/CustomPostProcessPass2D.cs');
const demo = read('Demo/Avalonia2D.Demo/Scenes/Stage68SystemsDemo2D.cs');
const demoView = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoModes = read('Demo/Avalonia2D.Demo/Scenes/IDemoScene2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage68TextAnimationGpuEffectsTests.cs');
const packages = read('Directory.Packages.props');
const props = read('Directory.Build.props');

for (const token of ['A2DFONT1', 'FontGlyph2D', 'FontKerningPair2D', 'GetKerning', 'signedDistanceField']) {
  if (!textFont.includes(token)) { console.error(`Stage 6.8 font asset/SDF contract missing: ${token}`); process.exit(1); }
}
const textLayoutStack = [textLayout, textShaping, textFont].join('\n');
for (const token of ['NormalizationForm.FormC', 'fallbackFonts', 'GetKerning', 'UnicodeCategory.NonSpacingMark', 'TextDirection2D.RightToLeft', 'TextWrapMode2D.Word']) {
  if (!textLayoutStack.includes(token)) { console.error(`Stage 6.8 Unicode layout/shaping contract missing: ${token}`); process.exit(1); }
}
for (const token of ['GlyphAtlas2D', 'TextureAtlas2D', 'TryResolve', 'GetOrAdd']) {
  if (!glyphAtlas.includes(token)) { console.error(`Stage 6.8 glyph atlas contract missing: ${token}`); process.exit(1); }
}
for (const token of ['PublicationVersion', 'CapturePublication', 'Volatile.Write']) {
  if (!textScene.includes(token)) { console.error(`Stage 6.8 retained text publication contract missing: ${token}`); process.exit(1); }
}
for (const token of ['fwidth(sd)', 'RhiVertexStepMode2D.Instance', 'PremultipliedAlpha', 'UploadedBytes']) {
  if (!textRenderer.includes(token)) { console.error(`Stage 6.8 GPU SDF text renderer contract missing: ${token}`); process.exit(1); }
}
if (!textRenderer.includes('RebuildPublication') && !(textRenderer.includes('PatchTextPublication') && textRenderer.includes('SynchronizeOrdering'))) {
  console.error('Stage 6.8 GPU SDF text renderer is missing both the historical full publication rebuild and the Stage 10.1 retained publication successor.');
  process.exit(1);
}
const textSources = [textFont, textLayout, textShaping, glyphAtlas, textScene, textRenderer].join('\n');
for (const forbidden of ['RenderTargetBitmap', 'WriteableBitmap', 'SkiaSharp', 'DrawingContext']) {
  if (textSources.includes(forbidden)) { console.error(`Stage 6.8 text subsystem introduced a platform/CPU raster path: ${forbidden}`); process.exit(1); }
}

for (const token of ['RoundedRectangle', 'Ellipse', 'Capsule']) {
  if (!shapeTypes.includes(token)) { console.error(`Stage 6.8 analytic shape API missing: ${token}`); process.exit(1); }
}
for (const token of ['RhiVertexStepMode2D.Instance', 'TriangleStrip', 'UploadedBytes']) {
  if (!shapes.includes(token)) { console.error(`Stage 6.8 instanced analytic shape renderer missing: ${token}`); process.exit(1); }
}
for (const token of ['VectorPathTessellator2D', 'Fill(', 'Stroke(']) {
  if (!vectorPath.includes(token)) { console.error(`Stage 6.8 vector preprocessing contract missing: ${token}`); process.exit(1); }
}
if (!vectorPath.includes('CPU rasterization') && !vectorPath.includes('CPU bitmap')) { console.error('Stage 6.8 vector preprocessing must explicitly remain geometry-only with no CPU raster fallback.'); process.exit(1); }
if (!vectorRenderer.includes('RhiPrimitiveTopology2D.TriangleList')) { console.error('Stage 6.8 vector mesh renderer must submit GPU triangle lists.'); process.exit(1); }
for (const token of ['CreateContentStencilState', 'RhiCompareFunction2D.Equal', 'PushScissor', 'PushStencil']) {
  if (!clipStack.includes(token)) { console.error(`Stage 6.8 clip stack contract missing: ${token}`); process.exit(1); }
}
for (const token of ['RecordPushPolygon', 'RecordPopPolygon', 'RhiStencilOperation2D.IncrementClamp', 'RhiStencilOperation2D.DecrementClamp', 'RhiColorWriteMask2D.None', 'Depth24Stencil8']) {
  if (!clipMask.includes(token)) { console.error(`Stage 6.8 hardware stencil mask contract missing: ${token}`); process.exit(1); }
}

for (const token of ['SpriteSheetAnimation2D', 'AnimationStateMachine2D', 'AnimationInterpolation2D.SmoothStep', 'EventReached', 'SetPivot']) {
  if (!animation.includes(token)) { console.error(`Stage 6.8 animation contract missing: ${token}`); process.exit(1); }
}

for (const token of ['TransformFeedback = 1 << 6', 'PointList = 5', 'TransformFeedback = 1UL << 14']) {
  if (!rhiTypes.includes(token)) { console.error(`Stage 6.8 transform-feedback RHI type missing: ${token}`); process.exit(1); }
}
for (const token of ['transformFeedbackVaryings', 'TransformFeedbackVaryings', 'UsesTransformFeedback']) {
  if (!rhiDescriptors.includes(token)) { console.error(`Stage 6.8 transform-feedback pipeline contract missing: ${token}`); process.exit(1); }
}
for (const token of ['SetTransformFeedbackBuffer', 'BeginTransformFeedback', 'EndTransformFeedback', 'must not overlap a bound vertex-buffer source range']) {
  if (!rhiCommands.includes(token)) { console.error(`Stage 6.8 transform-feedback recorder contract missing: ${token}`); process.exit(1); }
}
if (!renderGraph.includes('ResourcesReleasing')) { console.error('Stage 6.8 render graph must expose a pre-release hook for retained compositor bindings.'); process.exit(1); }
for (const token of ['ConfigureTransformFeedbackVaryings', 'BeginTransformFeedback', 'EndTransformFeedback']) {
  if (!glNative.includes(token)) { console.error(`Stage 6.8 OpenGL transform-feedback native contract missing: ${token}`); process.exit(1); }
}
for (const token of ['GlRasterizerDiscard', 'SetTransformFeedbackBuffer', 'BeginTransformFeedback()', 'EndTransformFeedback()', 'try { _native.EndTransformFeedback(); }']) {
  if (!glDevice.includes(token)) { console.error(`Stage 6.8 OpenGL GPU particle backend contract missing: ${token}`); process.exit(1); }
}
if (!webglDevice.includes('RhiFeature2D.TransformFeedback')) { console.error('Stage 6.8 WebGL2 capability set is missing transform feedback.'); process.exit(1); }
if (!packet.includes('internal const ushort Version = 3') && !packet.includes('internal const ushort Version = 4') && !packet.includes('internal const ushort Version = 5') && !packet.includes('internal const ushort Version = 6')) { console.error('Stage 6.8 WebGL packet is missing supported v3/v4/v5/v6 identity.'); process.exit(1); }
for (const token of ['TransformFeedbackVaryings', 'SetTransformFeedbackBuffer', 'BeginTransformFeedback']) {
  if (!packet.includes(token)) { console.error(`Stage 6.8 WebGL packet v3 transform-feedback contract missing: ${token}`); process.exit(1); }
}
if (!webgl.includes('PACKET_VERSION = 3') && !webgl.includes('PACKET_VERSION = 4') && !webgl.includes('PACKET_VERSION = 5') && !webgl.includes('PACKET_VERSION = 6')) { console.error('Stage 6.8 WebGL2 executor is missing supported v3/v4/v5/v6 identity.'); process.exit(1); }
for (const token of ['gl.transformFeedbackVaryings', 'gl.INTERLEAVED_ATTRIBS', 'gl.RASTERIZER_DISCARD', 'gl.beginTransformFeedback', 'gl.endTransformFeedback']) {
  if (!webgl.includes(token)) { console.error(`Stage 6.8 WebGL2 transform-feedback executor contract missing: ${token}`); process.exit(1); }
}
for (const token of ['RequiredFeature = RhiFeature2D.TransformFeedback', 'SetTransformFeedbackBuffer', 'BeginTransformFeedback', 'EndTransformFeedback']) {
  if (!particles.includes(token)) { console.error(`Stage 6.8 GPU particle system contract missing: ${token}`); process.exit(1); }
}
if (!/1\s*-\s*_readIndex/.test(particles)) { console.error('Stage 6.8 GPU particle ping-pong contract missing.'); process.exit(1); }
if (!/ParticleCapacity\s*\*\s*ParticleState\.(?:Size|Stride)/.test(particles)) { console.error('Stage 6.8 GPU particle state-stride contract missing.'); process.exit(1); }
const recordFrame = particles.slice(particles.indexOf('public void RecordFrame'), particles.indexOf('public void Restart'));
if (recordFrame.includes('new ParticleState[')) { console.error('Stage 6.8 particle RecordFrame reintroduced CPU particle-state simulation/allocation.'); process.exit(1); }

const legacyLighting = lighting.includes('MaximumLights = 64') && lighting.includes('PixelToWorldPoint');
const stage98Lighting = lighting.includes('MaximumLights = 65_536') && lighting.includes('LightInstance') && (lighting.includes('VisibleLights') || lighting.includes('SubmittedLightSlots')) && lighting.includes('uEmissive');
if (!legacyLighting && !stage98Lighting) {
  console.error('Stage 6.8+ lighting contract requires either the legacy bounded fullscreen implementation or the Stage 9.8 instanced light-volume successor.'); process.exit(1);
}
for (const token of ['uNormal', 'uOcclusion', 'ReadOnlyMemory<PointLight2D>']) {
  if (!lighting.includes(token)) { console.error(`Stage 6.8 lighting/publication contract missing: ${token}`); process.exit(1); }
}
if (!lighting.includes('Volatile.Write(ref _publication') && !(lighting.includes('ReadChanges(') && lighting.includes('CaptureMetadata()'))) { console.error('Stage 6.8 lighting publication contract is missing historical immutable publication or the Stage 10.8 retained journal successor.'); process.exit(1); }
for (const token of ['BloomExtract', 'GaussianBlurHorizontal', 'GaussianBlurVertical', 'BloomCombine', 'straightRgb']) {
  if (!post.includes(token)) { console.error(`Stage 6.8 bloom/color-grade contract missing: ${token}`); process.exit(1); }
}
for (const token of ['CustomPostProcessPass2D', 'Avalonia2DProcess', 'premultiplied RGBA', 'ResourcesReleasing']) {
  if (!customPost.includes(token)) { console.error(`Stage 6.8 custom GPU post-process contract missing: ${token}`); process.exit(1); }
}

for (const token of ['80_000', 'RecordPushPolygon', 'RecordPopPolygon', 'CustomPostProcessPass2D', 'AddBloomColorGrade', 'GpuParticleSystem2D']) {
  if (!demo.includes(token)) { console.error(`Stage 6.8 showcase contract missing: ${token}`); process.exit(1); }
}
for (const token of ['GpuTextVectorClipping', 'AnimationGpuParticles', 'LightingAndPostFx']) {
  if (!demoModes.includes(token) || !demoView.includes(token)) { console.error(`Stage 6.8 demo mode missing: ${token}`); process.exit(1); }
}
for (const token of ['TextLayoutAppliesKerningFallbackAndCharacterWrapping', 'VectorTessellationAndClipStackRemainGpuPreprocessingContracts', 'AnimationLoopEventsAndSpriteSheetTracksAreDeterministic', 'TransformFeedbackEncoderRecordsGpuCaptureAndRejectsReadWriteOverlap', 'LightPublicationKeepsAmbientAndLightsAtomicUntilPublish']) {
  if (!tests.includes(token)) { console.error(`Stage 6.8 regression test missing: ${token}`); process.exit(1); }
}

const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5')) {
  console.error(`Stage 6.8 must remain exactly pinned to Avalonia 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}
if (/Version="12\./.test(packages)) { console.error('Avalonia 12 is explicitly forbidden for this engine.'); process.exit(1); }
const engineVersionMatch = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.(\d+)\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if (!engineVersionMatch || Number(engineVersionMatch[1]) < 6 || (Number(engineVersionMatch[1]) === 6 && Number(engineVersionMatch[2]) < 8)) {
  console.error('Stage 6.8 validation requires engine version 0.1.0-alpha.6.8 or a later compatible milestone.');
  process.exit(1);
}

const newSubsystems = [textSources, shapes, vectorPath, vectorRenderer, clipStack, clipMask, animation, particles, lighting, post, customPost].join('\n');
for (const forbidden of ['Canvas2D', 'WebGL1', 'SoftwareRenderer']) {
  if (newSubsystems.includes(forbidden)) { console.error(`Stage 6.8 reintroduced forbidden renderer path: ${forbidden}`); process.exit(1); }
}

const jsSyntax = spawnSync(process.execPath, ['--check', path.join(root, 'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js')], { stdio: 'inherit' });
if (jsSyntax.status !== 0) process.exit(jsSyntax.status ?? 1);
const jsContract = spawnSync(process.execPath, [path.join(root, 'eng/test-webgl-module.mjs')], { stdio: 'inherit' });
if (jsContract.status !== 0) process.exit(jsContract.status ?? 1);

console.log('Stage 6.8 GPU text/vector/clipping, animation, transform-feedback particles, lighting and post-FX validation passed (Avalonia 11.2.5 pinned).');
