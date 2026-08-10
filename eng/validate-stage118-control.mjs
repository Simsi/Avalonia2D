import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage117118.mjs');
run('validate-source.mjs');
run('test-webgl-module.mjs');
run('validate-public-api-tier1.mjs');
run('validate-public-api.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const target = path.join(root, file);
  if (!fs.existsSync(target)) fail(`Missing Stage 11.8.1 control file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 11.8.1 control token: ${token}`);
  return text;
};

need('Directory.Build.props', ['0.1.0-alpha.11.8.1']);
need('Demo/Avalonia2D.Demo/MainView.axaml.cs', ['private const string EngineVersion = \"0.1.0-alpha.11.8.1\";']);
need('global.json', ['"version": "8.0.100"', '"rollForward": "major"']);
const ci = need('.github/workflows/validate.yml', ["dotnet-version: '8.0.100'"]);
if (ci.includes("dotnet-version: '8.0.x'")) fail('CI must keep the reproducible SDK 8.0.100 baseline; local global.json may roll forward to a newer installed major SDK.');


const atlas = need('src/Avalonia2D.Render2D/Atlases/TextureAtlas2D.cs', [
  'EstimateAdditionalResidentBytesForRegion', 'representedLayers', 'var remaining = _options.MaximumPages - representedLayers',
  'Math.Min(remaining, DetermineNewPoolLayerCount())', '_runtimeMaximumArrayPoolBytes', 'SetRuntimeArrayPoolByteLimit'
]);
if (/EstimateAdditionalResidentBytesForRegion[\s\S]{0,1800}?return checked\(PageGpuBytes\(\) \* DetermineNewPoolLayerCount\(\)\)/.test(atlas))
  fail('Atlas admission regressed to estimating a full pool instead of the exact remaining physical allocation.');


need('src/Avalonia2D.Render2D/Assets/TextureAssetManager2D.cs', [
  'TrimToBudgetLocked(value)', 'if (!rejected)', 'Volatile.Write(ref _gpuBudgetBytes, value);',
  'Cannot lower GPU texture budget', 'No CPU/software fallback is permitted.',
  'UpdateAtlasPoolLimitsLocked(value)', 'AssetAtlasPoolByteLimit'
]);

const visualRegistry = need('src/Avalonia2D.Render2D/Animation/SpriteVisualAnimation2D.cs', [
  'Released state slots are a min-heap', 'DispatchLoopRange', 'ResolvePlaybackCursor',
  'MaximumEventLoopsPerDispatch = 4096', '_eventMutationVersion', 'for (var cycle = firstCycle; cycle <= lastCycle; cycle++)',
  'ResetEventCursor(state.PrimaryClipId, local)', '_eventCursor = secondary ? state.SecondaryLocalStart : state.PrimaryLocalStart',
  'RebaseEventCursorToCurrent()', 'subscription never retroactively replays events'
]);
if (visualRegistry.includes('private float _eventTime;')) fail('Visual animation events regressed to modulo-only event time tracking.');

const visualGpu = need('src/Avalonia2D.Render2D/Animation/SpriteVisualAnimationGpu2D.cs', [
  'DropDirtyTail', 'TrimCpuStateCapacityIfSparse', '_maximumStateIndex = nextHighWater',
  'if (_stateOwners[index].IsValid) MarkDirty(index)', '_supersededResources = new(4)',
  'QueueSupersededResource(old)', 'for (var index = 0; index < _supersededResources.Count; index++)'
]);
if (/MarkAllStatesDirty\(\)[\s\S]{0,240}?for \(var index = 0; index < _maximumStateIndex; index\+\+\) MarkDirty\(index\)/.test(visualGpu))
  fail('Context restore must not upload unowned visual-animation state holes.');

const visualMotion = need('src/Avalonia2D.Render2D/Sprites/SpriteVisualMotion2D.cs', [
  'profile.TranslationAmplitude.X', 'profile.TranslationAmplitude.Y',
  'profile.TranslationAngularFrequency.X', 'profile.TranslationAngularFrequency.Y'
]);
if (visualMotion.includes('new Vector4(profile.TranslationAmplitude, profile.TranslationAngularFrequency)'))
  fail('Sprite visual-motion GPU profile regressed to an invalid Vector4(Vector2, Vector2) constructor.');

const material = need('src/Avalonia2D.Graphics/Materials/Material2D.cs', [
  'private volatile bool _disposed;', 'if (_disposed || shared.Leases <= 0) return;', 'ObjectDisposedException.ThrowIf(_disposed, this);',
  'Hold the lifetime lock through lease construction', 'can never create GPU resources after teardown'
]);
const acquireStart = material.indexOf('private SharedBindingResources AcquireBinding');
const acquireBody = acquireStart >= 0 ? material.slice(acquireStart, acquireStart + 900) : '';
if (!acquireBody.includes('lock (_bindingGate)') || !acquireBody.includes('ObjectDisposedException.ThrowIf(_disposed, this);'))
  fail('Material binding acquisition must recheck disposal while holding _bindingGate.');
const createStart = material.indexOf('public MaterialBinding2D CreateBinding');
const createBody = createStart >= 0 ? material.slice(createStart, createStart + 800) : '';
if (!createBody.includes('lock (_bindingGate)') || !createBody.includes('return new MaterialBinding2D'))
  fail('Material CreateBinding must hold the lifetime lock through binding construction.');
const disposeStart = material.indexOf('public void Dispose()');
const disposeBody = disposeStart >= 0 ? material.slice(disposeStart, disposeStart + 900) : '';
if (!disposeBody.includes('lock (_bindingGate)') || disposeBody.indexOf('_disposed = true;') < disposeBody.indexOf('lock (_bindingGate)'))
  fail('Material Dispose must publish disposal while owning the same lifetime lock as CreateBinding.');
const materialApplyStart = material.indexOf('public void Apply(RhiRenderPassEncoder2D pass)');
const materialApplyBody = materialApplyStart >= 0 ? material.slice(materialApplyStart, materialApplyStart + 420) : '';
if (materialApplyBody.includes('ArgumentNullException.ThrowIfNull(pass)'))
  fail('RhiRenderPassEncoder2D is a ref struct and must not be boxed by ArgumentNullException.ThrowIfNull.');


const spriteRenderer = need('src/Avalonia2D.Render2D/Sprites/SpriteRenderer2D.cs', [
  'const uint A2D_TRANSFORM = A2D_POSITION | A2D_SIZE | A2D_ROTATION | A2D_PIVOT;',
  'uint sourceMask;', 'a2dMapAnimatedCornerPrepared', 'visualTransformAnimated = (visualPose.sourceMask & A2D_TRANSFORM) != 0u;',
  'if (pixelSnapped)', 'visualPoseCosSin = vec2(cos(visualPose.rotation), sin(visualPose.rotation));'
]);
if (spriteRenderer.includes('transformedOrigin = a2dMapAnimatedCorner(vec2(0.0)'))
  fail('Visual-animation shader regressed to unconditional duplicate transform/origin mapping.');

need('src/Avalonia2D.Engine/Diagnostics/PerformanceObservatory2D.cs', [
  'sample.Step.TotalMilliseconds - sample.Step.PublicationMilliseconds - sample.Step.VisualAnimationEventMilliseconds',
  'NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals'
]);

need('tests/Avalonia2D.Tests/Stage117118ResourcesSubsystemTests.cs', [
  'AtlasAdmissionEstimatesOnlyRemainingPhysicalLayersNearMaximumPages',
  'VisualAnimationGpuStateCollapsesReleasedTailAndShrinksTexture',
  'VisualAnimationStateSlotsReuseLowestHolesAfterPopulationReset',
  'VisualAnimationGpuResourcesDisposeEverySupersededTextureAcrossRepeatedResizes',
  'MaterialLeaseMayOutliveMaterialDisposalWithoutCorruptingCounters',
  'TextureBudgetReductionCannotSilentlyUndercutLivePhysicalResidency'
]);
need('tests/Avalonia2D.Tests/Stage111112PerformanceGpuAnimationTests.cs', [
  'VisualAnimationEventsReportEveryLoopCrossedBetweenDispatches',
  'VisualAnimationFirstSubscriptionDoesNotReplayUnobservedHistory',
  'VisualAnimationMultiLoopEventsRemainChronologicalAcrossEventKinds',
  'VisualAnimationEventCallbackCanRebasePlaybackWithoutStaleCursorOverwrite',
  'VisualAnimationEventCallbackDestroyStopsTheCurrentDispatch',
  'VisualAnimationEventCatchUpIsBoundedAfterLongSuspend',
  'PerformanceObservatoryDoesNotDoubleCountPublicationAsSimulation',
  'PerformanceObservatoryJsonLinesAllowUnavailableGpuTimestamps'
]);

// Stage 11.8 convergence must be executable contract coverage, not handoff prose only.
need('src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs', ['DirtyIndexSet2D', 'WriteBufferRanges']);
need('tests/Avalonia2D.Tests/Stage101102RetainedUnifiedTests.cs', [
  'ShapeValuePublicationEmitsOneRetainedChangeWithoutOrderingRevision',
  'TextValueMutationRebuildsOnlyChangedRetainedBlock'
]);
need('src/Avalonia2D.Render2D/Text/TextRenderer2D.cs', ['WriteBufferRanges', 'RebuildState']);
need('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs', ['MaximumResidentChunks', 'MaximumRetainedChunkBytes']);
need('src/Avalonia2D.Render2D/Tilemaps/TilemapTypes2D.cs', ['int RebuiltChunks']);
need('tests/Avalonia2D.Tests/Stage105106RenderGraphWorldTests.cs', ['TileSetMutationRebuildsOnlyChunksUsingChangedTileId', 'Assert.Equal(1, renderer.LastStatistics.RebuiltChunks)']);
need('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs', ['BeginTransformFeedback', 'GpuVisibilityCulling', 'TransformFeedback']);
need('tests/Avalonia2D.Tests/Stage107108PhysicsGpuEffectsTests.cs', ['GpuParticlesSimulateAndRenderInsideExactlyOnePhysicalPass', 'RhiCommandKind2D.BeginTransformFeedback']);

need('Docs/CONTROL_DEBUG_PASS_11_8_1.md', [
  '0.1.0-alpha.11.8.1', 'Roadmap completeness review', 'Multi-loop visual-animation events',
  'Stage 11.8 convergence guard', 'dotnet test'
]);
need('HANDOFF.md', ['0.1.0-alpha.11.8.1', 'Stage 11.8.1 control/debug pass', 'validate-stage118-control.mjs']);
need('CHANGELOG.md', ['0.1.0-alpha.11.8.1', 'Control/debug pass for Stages 11.1–11.8', 'multi-loop visual events']);
need('README.md', ['0.1.0-alpha.11.8.1', 'validate-stage118-control.mjs', 'Stage 11.8.1: control/debug pass']);
need('VALIDATION.md', ['0.1.0-alpha.11.8.1', 'Stage 11.8.1 control/debug acceptance', 'validate-stage118-control.mjs']);
need('KNOWN_ISSUES.md', ['Stage 11.8.1 control/debug checkpoint', 'collapses released tail high-water']);
need('Docs/TECHNICAL_AUDIT_AND_PLAN.md', ['0.1.0-alpha.11.8.1', 'Stage 11.9']);

for (const file of ['build.sh', 'build.ps1', 'eng/publish-desktop-production.sh', 'eng/publish-desktop-production.ps1', 'eng/publish-browser-production.sh', 'eng/publish-browser-production.ps1', '.github/workflows/validate.yml'])
  need(file, ['validate-stage118-control.mjs', 'validate-stage117118.mjs', 'validate-stage115116.mjs']);

console.log('Stage 11.8.1 control/debug validation passed; Stage 11.1-11.8 source contracts remain connected and convergence coverage is explicit.');
