import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = (script, args = [], { expectFailure = false } = {}) => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script), ...args], { cwd: root, stdio: 'inherit' });
  if (!expectFailure && result.status !== 0) process.exit(result.status ?? 1);
  if (expectFailure && result.status === 0) {
    console.error(`${script} was expected to reject incomplete evidence, but returned success.`);
    process.exit(1);
  }
};
run('validate-stage107108.mjs');
run('validate-public-api.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  if (!exists(file)) fail(`Missing Stage 10.9/10.10 file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 10.9/10.10 contract token: ${token}`);
  return text;
};
const forbid = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (text.includes(token)) fail(`${file} contains superseded/forbidden Stage 10.9/10.10 path: ${token}`);
};

const versionProps = read('Directory.Build.props');
if (!versionProps.includes('0.1.0-alpha.10.10') && !versionProps.includes('0.1.0-alpha.11.2') && !versionProps.includes('0.1.0-alpha.11.4') && !versionProps.includes('0.1.0-alpha.11.6') && !versionProps.includes('0.1.0-alpha.11.8')) fail('Stage 10.9/10.10 historical gate requires 10.10 or the Stage 11.2 successor identity.');

// External Windows build-feedback regressions: keep source-level guards for compile defects
// discovered by the first real Roslyn build of the Stage 10.10 package. These checks do not
// replace dotnet build/test; they prevent the same invalid source shapes from re-entering.
const particleSource = need('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs', ['ParticleState.Stride']);
if (/public\s+const\s+int\s+Size\s*=\s*48\s*;/.test(particleSource))
  fail('ParticleState must not redeclare Size; the byte ABI constant is ParticleState.Stride.');
const vectorPathSource = read('src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs');
if (vectorPathSource.includes('FirstOrDefault()?.Points'))
  fail('VectorPath2D must not null-condition a value-type FlattenedContour.');
need('src/Avalonia2D.Render2D/Tilemaps/TilemapLargeWorld2D.cs', ['dx < (ulong)RebaseThresholdTiles', 'dy < (ulong)RebaseThresholdTiles']);
need('src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs', [
  'ColliderShape2D.Polygon(ReadVertices(element.GetProperty("vertices")).AsSpan())',
  'ColliderShape2D.Chain(ReadVertices(element.GetProperty("vertices")).AsSpan(),'
]);
const physicsWorldSource = read('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs');
for (const token of ['in cached.Point0', 'in cached.Point1'])
  if (physicsWorldSource.includes(token)) fail(`PhysicsWorld2D cannot pass record-property temporaries by readonly reference: ${token}`);
const tileRendererSource = read('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs');
if (tileRendererSource.includes('in sceneSnapshot.World'))
  fail('TilemapRenderer2D must copy the World snapshot property before passing it by readonly reference.');
need('src/Avalonia2D.Core/Diagnostics/Profiling/ProductionReadiness2D.cs', [
  'MaximumSkippedDeadlineRatio:', 'MaximumLatenessMilliseconds:', 'MaximumPresentationJitterMilliseconds:'
]);
const fontCompilerSource = read('src/Avalonia2D.Render2D/Text/OpenTypeFontCompiler2D.cs');
if (fontCompilerSource.includes('foreach (var end in endPts)'))
  fail('OpenTypeFontCompiler2D contour loop must not shadow the enclosing end local.');
need('src/Avalonia2D.Render2D/Text/TextRetainedCaches2D.cs', ['list.Remove(old.Entry)']);
need('src/Avalonia2D.Render2D/Tilemaps/TilemapProjection2D.cs', [
  'public static TilemapProjectionParameters2D Default',
  'projection is TilemapProjectionKind2D.StaggeredIsometric or TilemapProjectionKind2D.Hexagonal',
  'TilemapProjectionParameters2D.Default'
]);
need('src/Avalonia2D.Render2D/Tilemaps/Tilemap2D.cs', [
  'ProjectionParameters { get; init; } = TilemapProjectionParameters2D.Default;'
]);
const engineRendererBuildFix = read('src/Avalonia2D.Engine/Rendering/EngineRenderer2D.cs');
if (engineRendererBuildFix.includes('using Avalonia2D.Engine.Components;'))
  fail('EngineRenderer2D must not import the non-existent Avalonia2D.Engine.Components namespace.');
need('Demo/Avalonia2D.Demo/Scenes/Stage101102UnifiedEngineDemo2D.cs', ['using Avalonia2D.Render2D.Rendering;']);
need('src/Avalonia2D.Engine/Serialization/EngineSceneSerializer2D.cs', ['trianglePoint', 'vectorPaint', 'ReadTilemapProjectionParameters(', '"hexSideLength"']);
need('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs', ['var multisampleFormat = GetTextureFormat(descriptor.Format);']);
const gpuSurfaceBuildFix = read('src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs');
if (gpuSurfaceBuildFix.includes('GetVisualRoot()')) fail('GpuSurfaceControl2D must use Avalonia 11 TopLevel.GetTopLevel(this), not unavailable GetVisualRoot().');

// Stage 10.9: construction-time application extensibility and portable persistence.
need('src/Avalonia2D.Engine/Extensibility/EngineExtensions2D.cs', [
  'IEngineSystem2D', 'EngineServices2D', 'IEngineSceneExtensionCodec2D', 'EngineSystemUpdateStage2D',
  'EngineExtensionHost2D', 'services.Seal()', 'DisposeConstructionFailure'
]);
need('src/Avalonia2D.Engine/Engine2DBuilder.cs', [
  'AddService<TService>', 'AddSystem(', 'AddAssetProvider(', 'AddAssetImporter(', 'AddComponent<T>',
  'AddSceneMigration(', 'AddSceneExtension(', 'AddRenderFeature('
]);
need('src/Avalonia2D.Engine/Engine2D.cs', [
  'EngineExtensionHost2D', 'public EngineServices2D Services', 'RegisteredSystemCount',
  'EngineSystemUpdateStage2D.BeforeBuiltIns', 'EngineSystemUpdateStage2D.AfterPhysics',
  'EngineSystemUpdateStage2D.AfterScene', 'EngineSystemUpdateStage2D.AfterPublish'
]);
const serializer = need('src/Avalonia2D.Engine/Serialization/EngineSceneSerializer2D.cs', [
  'CurrentVersion = 3', '"extensions"', 'PrepareExtensions(', 'ApplyExtensions(',
  'EngineSceneV2ToV3Migration2D', 'IncludeInPrefabs', 'FormatVersion', 'TemplateRootId'
]);
if (serializer.indexOf('PrepareExtensions(root, prefab: false)') > serializer.indexOf('_engine.LoadLegacyScene(low, mode)'))
  fail('Scene extension parsing/validation must run before destructive scene replacement.');
need('src/Avalonia2D.Editor/Tooling/EditorExtensions2D.cs', [
  'IEditorExtension2D', 'EditorExtensionRegistry2D', 'ValidateScene(', 'CreateInspectorModel(', 'GetHierarchyAnnotation('
]);
need('src/Avalonia2D.Editor/Tooling/EditorSession2D.cs', ['EditorExtensionRegistry2D Extensions', 'extension.ValidateScene(this)']);
need('eng/public-api-tier1-1.0.txt', ['Avalonia2D.Engine|Avalonia2D.Engine.Engine2D', 'Avalonia2D.Engine|Avalonia2D.Engine.Engine2DBuilder']);
need('eng/validate-public-api-tier1.mjs', ['Tier-1 Public API 1.0 contract passed']);

// Stage 10.10: hardware evidence, full-frame instrumentation and presentation-aware pacing.
need('src/Avalonia2D.Core/Diagnostics/Profiling/ProductionReadiness2D.cs', [
  'Sprites10K', 'Sprites100K', 'Sprites1M', 'MassiveTilemap', 'Text', 'Physics', 'Lighting', 'Particles',
  '[60, 120, 144, 165, 240]', 'ProductionAcceptanceScenario2D', 'ContextLossRestore', 'LongSoak', 'InputStress',
  'TransportBytesTotal', 'PipelineBindsAverage', 'BindGroupBindsAverage', 'LifecycleEventCount',
  'GpuSampleCount == CapturedFrames', 'required-target:Desktop/OpenGL', 'required-target:Browser/WebGL2'
]);
need('src/Avalonia2D.Graphics/Diagnostics/ProductionFrameRecorder2D.cs', [
  'ProductionFrameRecorder2D', 'frame.BackendMilliseconds + simulationMilliseconds',
  'rhi.TransportBytes', 'rhi.PipelineBindCount', 'rhi.BindGroupBindCount', 'ContextGenerationChanges'
]);
need('src/Avalonia2D.Graphics/Rhi/RhiSubmission2D.cs', ['TransportBytes', 'TransportBuildMilliseconds', 'TransportExecuteMilliseconds', 'PipelineBindCount', 'BindGroupBindCount']);
need('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs', ['RecordedPipelineBindCount', 'RecordedBindGroupBindCount', 'PipelineBindCount', 'BindGroupBindCount']);
need('src/Avalonia2D.Core/Hosting/SimulationHost2D.cs', ['LastStepManagedAllocatedBytes', 'ManagedAllocatedBytesTotal', 'TotalStepMilliseconds']);
need('src/Avalonia2D.Graphics/RenderFrameStatistics2D.cs', ['ManagedAllocatedBytes']);
const surface = need('src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs', [
  'TopLevel.GetTopLevel(this)', 'RequestAnimationFrame(callback)', 'RenderFramePacingMode2D', 'FramePacingStatistics',
  'RequestContextRecoveryTest()', 'PresenterGeneration', 'RuntimeFaulted', 'No CPU rendering fallback was activated.'
]);
if (surface.includes('DispatcherTimer')) fail('GpuSurfaceControl2D must use compositor animation-frame callbacks rather than DispatcherTimer pacing.');
need('src/Avalonia2D.Avalonia/Scheduling/RenderSurfaceScheduler2D.cs', [
  'PresentationFeedback', 'NotifyPresented()', 'SkippedDeadlines', 'AveragePresentationJitterMilliseconds', 'MaximumPresentationJitterMilliseconds'
]);
need('src/Avalonia2D.Avalonia/Controls/ProductionAcceptanceSession2D.cs', [
  'ProductionAcceptanceSession2D', 'ManagedAllocatedBytesTotal', 'TotalStepMilliseconds', 'LifecycleEventCount',
  'RuntimeFault', 'WriteEvidence(', 'WriteDiagnosticBundle(', 'ContextGenerationChanges'
]);
need('src/Avalonia2D.Avalonia/Hosting/IRenderSurfaceContextRecoveryTest2D.cs', ['IRenderSurfaceContextRecoveryTest2D', 'RequestContextLossAndRestore']);
const webPresenter = need('src/Avalonia2D.Backends.WebGL/WebGlSurfacePresenter2D.cs', [
  '_pendingCpuMilliseconds', '_pendingSubmissionStatistics', 'MergeSubmissionStatistics(', 'ResetPendingSubmissionTelemetry()',
  'RequestContextLossAndRestore()'
]);
if (!webPresenter.includes('if (!outcome.Presented)')) fail('WebGL presenter must retain rejected/backpressured submit costs until a presented interval.');
need('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs', [
  'packetLength', 'commandBuffer.PipelineBindCount', 'commandBuffer.BindGroupBindCount',
  'return new WebGlSubmissionOutcome2D(false, rejectedStatistics)'
]);
need('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js', ['getBrowserThreadCapabilityMask', 'requestContextLossAndRestore', 'WEBGL_lose_context']);
need('src/Avalonia2D.Backends.WebGL/WebGlEngine2DExtensions.cs', ['ProbeSimulationThreadCapabilitiesAsync', 'wasmThreadsEnabled', 'GetBrowserThreadCapabilityMask', 'ConfigureBrowserWorker']);
need('src/Avalonia2D.Core/Diagnostics/FileEngineLogSink2D.cs', ['_worker', 'DroppedEntries', 'WorkerFailure', '_signal.Set()']);

need('Demo/Avalonia2D.Demo.Browser/Avalonia2D.Demo.Browser.csproj', ['Avalonia2DBrowserProduction', 'RunAOTCompilation', 'WasmEnableSIMD', 'PublishTrimmed', 'WasmEnableThreads']);
need('Demo/Avalonia2D.Demo.Desktop/Avalonia2D.Demo.Desktop.csproj', ['Avalonia2DDesktopProduction', 'TieredPGO', 'PublishReadyToRun', 'Optimize']);
need('Demo/Avalonia2D.Demo/MainView.axaml', ['AcceptanceWorkloadPicker', 'AcceptanceRatePicker', 'AcceptanceScenarioPicker', 'OnStartAcceptanceCapture', 'OnCopyAcceptanceEvidence']);
need('Demo/Avalonia2D.Demo/MainView.axaml.cs', [
  'ProductionAcceptanceSession2D', '36_000', 'RequestContextRecoveryTest()',
  'stage10.productionEvidence', 'Stage 10.1–10.10'
]);

need('eng/evaluate-production-evidence.mjs', ['60, 120, 144, 165, 240', 'Desktop/OpenGL', 'Browser/WebGL2', '36000', 'InputStress']);
{ const text = need('eng/publish-browser-production.sh', ['Avalonia2DBrowserProduction=true']); if (!text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail('eng/publish-browser-production.sh must run Stage 10.10 or its Stage 11.2 successor validator.'); }
{ const text = need('eng/publish-browser-production.ps1', ['Avalonia2DBrowserProduction=true']); if (!text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail('eng/publish-browser-production.ps1 must run Stage 10.10 or its Stage 11.2 successor validator.'); }
{ const text = need('eng/publish-desktop-production.sh', ['Avalonia2DDesktopProduction=true']); if (!text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail('eng/publish-desktop-production.sh must run Stage 10.10 or its Stage 11.2 successor validator.'); }
{ const text = need('eng/publish-desktop-production.ps1', ['Avalonia2DDesktopProduction=true']); if (!text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail('eng/publish-desktop-production.ps1 must run Stage 10.10 or its Stage 11.2 successor validator.'); }

const tests = need('tests/Avalonia2D.Tests/Stage109110ApiProductionTests.cs', [
  'BuilderRegistersEngineScopedServicesSystemsAndSerializableComponents',
  'BuilderRegistersAssetProviderAndImporterWithoutGlobalState',
  'SceneExtensionIsVersionedPreflightedAndRoundTrips',
  'PrefabPersistsOnlyExtensionsThatExplicitlyOptIn',
  'EditorExtensionsParticipateInSceneValidationAndInspectorCreation',
  'ProductionAcceptanceMatrixRejectsMissingEvidenceAndPassesOnlyCompleteDesktopAndBrowserTargets',
  'ContextLossEvidenceRequiresObservedContextGenerationChange',
  'PresentationFeedbackReportsObservedJitterWithoutResettingDeadlineCadence'
]);
need('tests/Avalonia2D.Tests/Stage105106RenderGraphWorldTests.cs', ['DefaultTilemapProjectionParametersAreSafeForCommonProjectionPaths']);
need('tests/Avalonia2D.Tests/Stage99AssetsSerializationApiTests.cs', ['TilemapRoundTripPreservesStaggeredProjectionParameters']);
void tests;


// Animation-performance/runtime hotfix 3: the showcase must use retained GPU visual motion instead of
// per-fixed-step sprite transform publications, while CPU-authoritative sprite animation coalesces
// all sampled properties into one mutation-writer commit.
need('src/Avalonia2D.Render2D/Sprites/SpriteVisualMotion2D.cs', [
  'SpriteVisualMotionProfile2D', 'SpriteVisualMotionRegistry2D', 'sprite-visual-motion-profiles',
  'ExpandBounds(', 'CreateProfile(', 'Attach(', 'Detach('
]);
const animationSpritePlanner = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderPlanner2D.cs', [
  'TextureLayerAndMotion', 'VisualMotionPacked', 'ExpandMotionBounds(', 'ChunkDirtyFlags.Hierarchy'
]);
if (!animationSpritePlanner.includes('SizeInBytes = 56') && !animationSpritePlanner.includes('SizeInBytes = 60'))
  fail('Sprite instance ABI must preserve the Stage 10.10 56-byte layout or the Stage 11.2 60-byte visual-animation successor.');
const animationSpriteRenderer = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs', [
  'public SpriteVisualMotionRegistry2D VisualMotions', 'iTextureLayerMotion', 'motionPacked', 'SpriteMotionProfiles',
  'currentBindGroup = RhiResourceHandle2D.Invalid;', 'VisualMotions.Buffer'
]);
const bindGroupInvalidations = (animationSpriteRenderer.match(/currentBindGroup = RhiResourceHandle2D\.Invalid;/g) ?? []).length;
const hasStage113RetainedLayerState = animationSpriteRenderer.includes('_layeredRecordedBindGroup') &&
  animationSpriteRenderer.includes('_layeredPassStateValid ? _layeredRecordedBindGroup : RhiResourceHandle2D.Invalid');
if (bindGroupInvalidations < 3 || (!hasStage113RetainedLayerState && bindGroupInvalidations < 4))
  fail('Sprite renderer must invalidate its local bind-group cache in both normal and layered pipeline-switch paths.');
const animationCore = need('src/Avalonia2D.Render2D/Animation/Animation2D.cs', [
  'IAnimationFrameTarget2D', 'BeginAnimationFrame()', 'EndAnimationFrame()', 'CancelAnimationFrame()',
  '_store.BeginMutationBatch()'
]);
void animationCore; void animationSpritePlanner;
const animationDemo = need('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs', [
  'UpdateGpuDirtyAnimationBindings()', 'Demo.Animation'
]);
if (!animationDemo.includes('Renderer.VisualMotions.Attach(') && !animationDemo.includes('_sprites.VisualAnimations.Attach(') && !animationDemo.includes('_sprites.VisualAnimations.AttachBatch('))
  fail('Animation showcase must use either the Stage 10 GPU visual-motion path or the Stage 11 GPU keyframe successor.');
if (animationDemo.includes('mutations.SetTransform(_handles[index]'))
  fail('Showcase dirty-sprite animation must not return to per-frame CPU transform mutation.');
const animationXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
if (!animationXaml.includes('GPU animate dirty sprites') && !animationXaml.includes('GPU keyframe animation')) fail('Animation showcase toggle is missing.');
need('tests/Avalonia2D.Tests/Stage1010AnimationPerformanceBuildfixTests.cs', [
  'SpriteVisualMotionAttachmentIsOneRetainedMutationAndNeedsNoPerFrameStoreUpdate',
  'VisualMotionEnvelopeParticipatesInCpuCulling',
  'BuiltInSpriteAnimationTargetCoalescesAllClipPropertiesIntoOneJournalRecord',
  'PipelineSwitchWithSameTextureRebindsBindGroupBeforeDraw'
]);
need('Docs/ANIMATION_PERFORMANCE_HOTFIX_10_10_3.md', [
  'GPU visual-motion path', 'Retained chunk-bound policy', 'CPU-authoritative animation'
]);

for (const file of ['CHANGELOG.md', 'HANDOFF.md', 'README.md', 'VALIDATION.md', 'KNOWN_ISSUES.md', 'Docs/TECHNICAL_AUDIT_AND_PLAN.md'])
  need(file, ['Stage 10.9', 'Stage 10.10']);
need('Docs/PUBLIC_API_1_0.md', ['Tier 1', 'Tier 2', 'Tier 3', 'CurrentVersion']);
need('Docs/PUBLIC_API_ASSETS_EDITOR_10_9.md', ['Construction-time', 'extensions', 'Prefab', 'Editor']);
need('Docs/PRODUCTION_HARDENING_10_10.md', ['60', '120', '144', '165', '240', 'RequestAnimationFrame', 'Windows', 'WebGL2', 'evidence']);
need('evidence/README.md', ['Production hardware evidence', 'evaluate-production-evidence.mjs']);

// Source releases must not ship fabricated hardware evidence or software-renderer fallbacks.
const evidenceDir = path.join(root, 'evidence');
for (const entry of fs.readdirSync(evidenceDir, { withFileTypes: true }))
  if (entry.isFile() && entry.name.toLowerCase().endsWith('.json')) fail(`Synthetic/pre-filled hardware evidence is forbidden in source archives: evidence/${entry.name}`);
for (const file of [
  'src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs',
  'src/Avalonia2D.Backends.OpenGL/OpenGlSurfacePresenter2D.cs',
  'src/Avalonia2D.Backends.WebGL/WebGlSurfacePresenter2D.cs'
]) forbid(file, ['SoftwareRenderer2D', 'CpuRenderer2D', 'CanvasRenderingContext2D', 'WebGL1RenderingContext']);

// JavaScript syntax and release entry points are part of the static successor gate.
{
  const result = spawnSync(process.execPath, ['--check', path.join(root, 'src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js')], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}
for (const file of ['build.sh', 'build.ps1']) { const text = read(file); if (!text.includes('validate-stage109110.mjs') && !text.includes('validate-stage111112.mjs') && !text.includes('validate-stage113114.mjs') && !text.includes('validate-stage115116.mjs') && !text.includes('validate-stage117118.mjs')) fail(`${file} must run Stage 10.10 or its Stage 11.2 successor validator.`); }
const workflow = read('.github/workflows/validate.yml');
if (!workflow.includes('validate-stage109110.mjs') && !workflow.includes('validate-stage111112.mjs') && !workflow.includes('validate-stage113114.mjs') && !workflow.includes('validate-stage115116.mjs') && !workflow.includes('validate-stage117118.mjs')) fail('CI must run Stage 10.10 or its Stage 11.2 successor validator.');
if (!workflow.includes('stage109110-') && !workflow.includes('stage111112-') && !workflow.includes('stage113114-') && !workflow.includes('stage117118-')) fail('CI must preserve a Stage 10.10+ managed test artifact identity.');
if (!workflow.includes('Build browser demo')) fail('CI must build the browser demo.');

console.log('Stage 10.9 Public API 1.0 + Stage 10.10 production-hardening/hardware-evidence contract validation passed.');
