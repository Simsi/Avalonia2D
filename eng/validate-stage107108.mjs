import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage105106.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 10.7/10.8 contract token: ${token}`);
  return text;
};
const forbid = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (text.includes(token)) fail(`${file} contains superseded/forbidden Stage 10.7/10.8 path: ${token}`);
};

const required = [
  'src/Avalonia2D.Physics/Dynamics/PhysicsPairManager2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs',
  'src/Avalonia2D.Core/Hosting/SimulationHost2D.cs',
  'src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs',
  'src/Avalonia2D.Engine/Rendering/GpuParticleRenderFeature2D.cs',
  'src/Avalonia2D.Render2D/Animation/GpuAnimationTexture2D.cs',
  'src/Avalonia2D.Render2D/Lighting/Lighting2D.cs',
  'src/Avalonia2D.Graphics/Materials/Material2D.cs',
  'tests/Avalonia2D.Tests/Stage107108PhysicsGpuEffectsTests.cs',
  'Docs/PHYSICS_GPU_EFFECTS_10_7_10_8.md',
  'CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
for (const file of required) if (!exists(file)) fail(`Missing Stage 10.7/10.8 file: ${file}`);

const pairManager = need('src/Avalonia2D.Physics/Dynamics/PhysicsPairManager2D.cs', [
  'PhysicsPairManager2D', 'TopologyRevision', 'OrderedKeys', 'BeginStep()', 'LastTouchEpoch', '_stepEpoch', 'MarkTouching('
]);
if (pairManager.includes('HashSet<')) fail('PhysicsPairManager2D must not rebuild candidate pairs through HashSet.');
if (/for\s*\([^)]*_count[^)]*\)[\s\S]{0,180}PreviousTouching/.test(pairManager)) fail('PhysicsPairManager2D regressed to an O(P) touching reset scan.');

const collision = need('src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs', [
  'PhysicsCollisionPoint2D', 'FeatureId', 'PointCount', 'TwoPoint(', 'ClipSegmentToLine(', 'MakePolygonFeatureId('
]);
const physics = need('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs', [
  '_pairManager', '_movedFixtures', '_stalePotentialPairs', 'DiscoverPotentialPairs()', 'SolveBlockNormal(',
  'RestoreCachedImpulse(', 'UpdateSleepIslands(', 'CcdSweepSamples', 'CollideAtFraction(', 'PairTopologyRevision', 'FeatureId'
]);
for (const token of ['_candidatePairs', '_currentPairs', '_previousPairs']) if (physics.includes(token)) fail(`PhysicsWorld2D restored superseded per-step pair structure: ${token}`);
if (physics.includes('PruneSeparatedPotentialPairs(')) fail('PhysicsWorld2D must retire stale retained pairs from the existing narrow-phase traversal, not a second full prune pass.');
need('src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs', [
  'FeatureId', 'ContactPoints', 'IslandCount', 'SleepingDynamicBodies', 'PairTopologyRevision', 'CcdSweepSamples'
]);
need('src/Avalonia2D.Engine/Engine2D.cs', ['CcdSweepSamples = source.Physics.CcdSweepSamples']);

const simulation = need('src/Avalonia2D.Core/Hosting/SimulationHost2D.cs', [
  'BrowserSimulationThreadCapabilities2D', 'WasmThreadsEnabled', 'CrossOriginIsolated', 'SharedArrayBufferAvailable',
  'ConfigureBrowserWorker(', 'BrowserWorkerConfigured', 'PlatformNotSupportedException', 'No cooperative fallback is performed.'
]);
if (!simulation.includes('mode == SimulationExecutionMode2D.Automatic) return SimulationExecutionMode2D.Cooperative'))
  fail('Browser Automatic simulation must remain explicitly cooperative.');

const particles = need('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs', [
  'PrepareFrame(', 'RecordPrepared(', 'BeginTransformFeedback()', 'GpuVisibilityCulling', 'PhysicalPasses',
  'SimulationSubsteps', '1 - _readIndex', 'gl_Position=vec4(2.0,2.0,0.0,1.0)'
]);
const particleBeginPasses = (particles.match(/BeginRenderPass\(/g) ?? []).length;
if (particleBeginPasses !== 1) fail(`GpuParticleSystem2D must contain exactly one standalone BeginRenderPass call; found ${particleBeginPasses}.`);
const particleFeature = need('src/Avalonia2D.Engine/Rendering/GpuParticleRenderFeature2D.cs', [
  'GpuParticleRenderFeature2D', 'OnPrepare(', 'PrepareFrame(', 'OnRecord(', 'RecordPrepared(', 'AdvanceFromFrameElapsed'
]);
if (particleFeature.includes('BeginRenderPass(')) fail('GpuParticleRenderFeature2D must record into the already-open unified pass.');

const animation = need('src/Avalonia2D.Render2D/Animation/GpuAnimationTexture2D.cs', [
  'GpuAnimationTextureCompiler2D', 'Texture2DArray', 'Rgba8Unorm', 'GpuAnimationStateBuffer2D',
  'GpuAnimationInstanceState2D', 'GlslPlaybackFunction', 'sampler2DArray', 'PatchedStates',
  'RhiResourceResidency2D.GpuMutable', 'GpuStateInvalidated', 'OnGpuStateInvalidated'
]);
const material = need('src/Avalonia2D.Graphics/Materials/Material2D.cs', [
  'TransformFeedbackVaryings', 'transformFeedbackVaryings', 'RhiRenderPipelineDescriptor2D'
]);

const lighting = need('src/Avalonia2D.Render2D/Lighting/Lighting2D.cs', [
  'LightChange2D', 'ReadChanges(', 'CaptureMetadata()', '_instanceBuffers', 'SubmittedLightSlots', 'PatchedLights',
  'GpuVisibilityCulling', 'LightingSurfaceInputs2D', 'ShadowMask', 'uShadowMask',
  'RhiResourceResidency2D.GpuMutable', 'GpuStateInvalidated', '_syncedPublicationVersion = -1'
]);
if (lighting.includes('private int Cull(')) fail('Lighting 3.0 must not restore CPU camera culling.');
if (lighting.includes('VisibleLights')) fail('Lighting 3.0 statistics must report submitted retained slots, not CPU-visible lights.');
if (!lighting.includes('ValidateTexture(inputs.ShadowMask)')) fail('Lighting 3.0 must validate the mandatory GPU shadow mask.');

const tests = need('tests/Avalonia2D.Tests/Stage107108PhysicsGpuEffectsTests.cs', [
  'BoxContactPublishesTwoStableFeaturePointsAndRetainsPairTopology',
  'SleepingBodiesShareOneIslandThroughDistanceJoint',
  'RotationalContinuousBodyFindsToiWithoutTranslation',
  'GpuAnimationUsesTextureArrayAndOnlyPatchesChangedPlaybackState',
  'MaterialPipelineCanDeclareTransformFeedbackForCustomGpuEffects',
  'GpuParticlesSimulateAndRenderInsideExactlyOnePhysicalPass',
  'LightingPatchesOneRetainedSlotAndRequiresShadowMask',
  'BrowserThreadCapabilitiesRequireAllThreeSignals'
]);
const demo = need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', [
  'Stage 10.1–10.8', 'GpuParticleRenderFeature2D', 'CcdSweepSamples = 16', 'Rotational CCD', 'BuildPhysicsShowcase()'
]);
need('Demo/Avalonia2D.Demo/Scenes/Stage68SystemsDemo2D.cs', [
  'gbuffer-shadow-mask', 'GBufferKind.ShadowMask', 'LightingSurfaceInputs2D'
]);
{ const mainView = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['stage10.physics', 'stage10.particles', 'stage10.simulationCapabilities']); if (!mainView.includes('Stage 10.8 Physics 3.0 + GPU effects') && !mainView.includes('Stage 10.10')) fail('MainView must identify Stage 10.8 or its Stage 10.10 successor.'); }

const gpuOnly = [particles, particleFeature, animation, material, lighting].join('\n');
for (const token of ['SoftwareRenderer2D', 'CpuRenderer2D', 'CpuRasterizer2D', 'CanvasRenderingContext2D', 'WebGL1RenderingContext'])
  if (gpuOnly.includes(token)) fail(`Stage 10.8 introduced forbidden rendering fallback token: ${token}`);

for (const file of ['CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'KNOWN_ISSUES.md', 'Docs/TECHNICAL_AUDIT_AND_PLAN.md']) { const text = read(file); if ((!text.includes('Stage 10.8') || !text.includes('Stage 10.9')) && !text.includes('Stage 10.10')) fail(`${file} must document Stage 10.8/10.9 or the Stage 10.10 successor.`); }
need('Docs/PHYSICS_GPU_EFFECTS_10_7_10_8.md', [
  'two-point', 'FeatureId', 'PhysicsPairManager2D', 'rotational', 'GpuParticleRenderFeature2D',
  'Texture2DArray', 'LightingSurfaceInputs2D', 'ShadowMask', 'Stage 10.9'
]);

const workflow = need('.github/workflows/validate.yml', ['Build browser demo']);
if (!workflow.includes('validate-stage107108.mjs') && !workflow.includes('validate-stage109110.mjs') && !workflow.includes('validate-stage111112.mjs') && !workflow.includes('validate-stage113114.mjs') && !workflow.includes('validate-stage115116.mjs') && !workflow.includes('validate-stage117118.mjs')) fail('CI must run Stage 10.8 or its Stage 10.10 successor validator.');
if (!workflow.includes('stage107108-') && !workflow.includes('stage109110-') && !workflow.includes('stage111112-') && !workflow.includes('stage113114-') && !workflow.includes('stage117118-')) fail('CI must retain a Stage 10.8-or-successor TRX token.');
for (const file of ['build.sh', 'build.ps1']) { const text = read(file); if (!text.includes('validate-stage107108.mjs') && !text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail(`${file} must run Stage 10.8 or its Stage 10.10 successor validator.`); }
void collision; void tests; void demo; void workflow;

console.log('Stage 10.7 Physics 3.0 + Stage 10.8 GPU Effects/Particles/Animation/Lighting 3.0 validation passed.');
