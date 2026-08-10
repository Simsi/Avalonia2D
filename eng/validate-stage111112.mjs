import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage109110.mjs')], { cwd: root, stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  if (!exists(file)) fail(`Missing Stage 11.1/11.2 file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 11.1/11.2 contract token: ${token}`);
  return text;
};

{ const text = need('Directory.Build.props', []); if (!text.includes('0.1.0-alpha.11.2') && !text.includes('0.1.0-alpha.11.4') && !text.includes('0.1.0-alpha.11.6') && !text.includes('0.1.0-alpha.11.8')) fail('Stage 11.1/11.2 gate requires the 11.2 identity or a declared 11.4/11.6 successor.'); }

// Stage 11.1 — causal performance observatory + OFF/ON ablation.
need('src/Avalonia2D.Engine/Engine2D.cs', [
  'EngineStepPerformance2D', 'CommandAndLifetimeMilliseconds', 'UserUpdateMilliseconds',
  'VisualAnimationEventMilliseconds', 'PhysicsMilliseconds', 'SceneMilliseconds', 'PublicationMilliseconds'
]);
need('src/Avalonia2D.Engine/Diagnostics/PerformanceObservatory2D.cs', [
  'PerformanceScenario2D', 'AnimationOff', 'AnimationOn', 'PerformanceFrameSample2D',
  'RegistryDeltaMilliseconds', 'BackendPrepareMilliseconds', 'BackendExecuteMilliseconds',
  'TransportBuildMilliseconds', 'TransportExecuteMilliseconds', 'VisualAnimationStateUploadedBytes',
  'SpriteSnapshotApplyMilliseconds', 'SpriteSpatialQueryMilliseconds', 'SpriteUploadPlanningMilliseconds',
  'AnimationPerformanceComparison2D', 'CompareAnimation()', 'ExportDiagnosticJson', 'ExportJsonLines',
  'JsonNumberHandling.AllowNamedFloatingPointLiterals'
]);
const demoMain = need('Demo/Avalonia2D.Demo/MainView.axaml.cs', [
  'PerformanceObservatory2D', 'PerformanceScenario2D.AnimationOff', 'PerformanceScenario2D.AnimationOn',
  'Performance.AnimationAblation', 'stage11.animationComparison', 'stage11.performanceObservatory',
  'EngineVersion'
]);
if (!demoMain.includes('0.1.0-alpha.11.2') && !demoMain.includes('0.1.0-alpha.11.4') && !demoMain.includes('0.1.0-alpha.11.6') && !demoMain.includes('0.1.0-alpha.11.8')) fail('Stage 11.1/11.2 showcase must identify 11.2 or a declared successor.');
{ const text = need('Demo/Avalonia2D.Demo/MainView.axaml', ['GPU keyframe animation', '10,000 / 100,000 / 1,000,000']); if (!text.includes('Stage 11.1 / 11.2') && !text.includes('Stage 11.1–11.4') && !text.includes('Stage 11.1–11.6')) fail('Stage 11 showcase identity must preserve 11.1/11.2 or identify the 11.4 successor.'); }
if (!demoMain.includes('100_000')) fail('Stage 11.1 showcase must expose a 100,000 animated-sprite stress point.');

// Stage 11.2 — visual keyframes are GPU-first. No implicit CPU fallback is allowed.
need('src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs', ['Rgba32Float = 5']);
need('src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs', [
  'RhiTextureFormat2D.Rgba32Float => 16', 'float render-target support is not assumed', 'no CPU fallback is permitted'
]);
need('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs', ['GlRgba32f', 'RhiTextureFormat2D.Rgba32Float', 'GlFloat']);
need('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js', ['case 5:', 'gl.RGBA32F', 'gl.FLOAT', 'texturePixelView']);

const visualAnimation = need('src/Avalonia2D.Render2D/Animation/SpriteVisualAnimation2D.cs', [
  'AnimationPropertyMask2D', 'SpriteVisualAnimationRegistry2D', 'VisualAnimationPlayer2D',
  'Attach(SpriteHandle2D sprite, AnimationClip2D clip', 'CrossFade(', 'DispatchEvents()',
  'ComputeConservativeLocalBounds', 'steady-state visual animation requires no per-entity CPU work'
]);
if (visualAnimation.includes('public void Update(')) fail('VisualAnimationPlayer2D must not reintroduce a per-frame CPU Update loop.');

need('src/Avalonia2D.Render2D/Animation/SpriteVisualAnimationGpu2D.cs', [
  'RhiTextureFormat2D.Rgba32Float', 'TargetSamplesPerSecond = 120', 'MaximumPortableClips = 256',
  'MaximumPortableStateLayers = 32', 'UpdateState(in SpriteSnapshot2D sprite)', 'FlushDirtyStates()',
  'WriteTextureRegion(StateTexture', 'split the content across renderers/stores instead of falling back to CPU animation'
]);
const planner = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs', [
  'SizeInBytes = 60', 'VisualAnimationState', 'ComputeConservativeLocalBounds', 'ClearState(', 'UpdateState(sprite)' 
]);
void planner;
const renderer = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs', [
  'iVisualAnimationState', 'uAnimationClips', 'uAnimationStates', 'sampler2DArray',
  'a2dSamplePose', 'a2dBlendPose', 'a2dMapAnimatedCorner', 'UploadedStateBytes'
]);
if (!renderer.includes('_sprites.VisualAnimations.CurrentTimeSeconds')) fail('Sprite shader time must use the visual-animation monotonic clock.');

const componentRegistry = need('src/Avalonia2D.Engine/Components/EngineComponentRegistry2D.cs', [
  'VisualAnimationPlayer2D', '_engine.Advanced.Sprites.VisualAnimations.CreatePlayer', 'VisualAnimations.DispatchEvents()'
]);
if (componentRegistry.includes('new AnimationPlayer2D(new SpriteAnimationTarget2D'))
  fail('Entity2D.AddAnimation must not silently fall back to the CPU SpriteAnimationTarget2D path.');
need('src/Avalonia2D.Engine/Components/BuiltInComponents2D.cs', ['VisualAnimationPlayer2D Player', 'CrossFade(']);

const stage6 = need('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs', [
  'stage11-gpu-keyframes', '_sprites.VisualAnimations.AttachBatch(', '_sprites.VisualAnimations.DetachBatch(',
  'GPU keyframe visual animation', 'no SpriteStore mutations'
]);
if (stage6.includes('mutations.SetTransform(_handles[index]')) fail('Stage 11 animation ablation must not use CPU transform mutations.');
need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', ['AddAnimation(', 'AnimationProperty2D.Rotation', 'AnimationProperty2D.Opacity']);

need('tests/Avalonia2D.Tests/Stage111112PerformanceGpuAnimationTests.cs', [
  'VisualAnimationPlaybackDoesNotMutateSpriteStorePerFrame',
  'VisualAnimationStateUploadsOnlyWhenPlaybackStateChanges',
  'HighLevelAddAnimationIsGpuVisualAndStepDoesNotSampleSpriteProperties',
  'CrossFadeMutatesOneRetainedPlaybackRecordWithoutCpuSamplingLoop',
  'Rgba32FloatDataTextureHasPortableSixteenByteTexelsAndNoRenderTargetFallback',
  'EmptyPerformanceObservatoryExportsDiagnosticBundleWithoutGpuSamples',
  'LargeColdMutationBurstStaysIncrementalBeyondLegacyPublicationScratchLimit'
]);
need('Docs/PERFORMANCE_OBSERVATORY_GPU_ANIMATION_11_1_11_2.md', [
  'Stage 11.1', 'Stage 11.2', 'PerformanceObservatory2D', 'VisualAnimationPlayer2D',
  'no CPU fallback', 'Windows/OpenGL', 'Browser/WebGL2'
]);
need('HANDOFF.md', ['Stage 11.1', 'Stage 11.2', 'Stage 11.3']);
need('CHANGELOG.md', ['Performance Observatory', 'GPU-first visual animation']);

console.log('Stage 11.1 Performance Observatory + Stage 11.2 GPU-first Animation 4.0 validation passed.');
