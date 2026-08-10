import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage910.mjs')], { cwd: root, stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const need = (text, token, message) => { if (!text.includes(token)) fail(message ?? `Control debug contract missing: ${token}`); };

const engineSceneSerializer = read('src/Avalonia2D.Engine/Serialization/EngineSceneSerializer2D.cs');
const engineBindings = read('src/Avalonia2D.Engine/Assets/EngineAssetBindings2D.cs');
const editorAssets = read('src/Avalonia2D.Editor/Tooling/EditorAssetBrowser2D.cs');
const assets = read('src/Avalonia2D.Resources/Assets/AssetManager2D.cs');
const broadPhase = read('src/Avalonia2D.Physics/Dynamics/PhysicsBroadPhaseTree2D.cs');
const physics = read('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs');
const physicsTypes = read('src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs');
const animation = read('src/Avalonia2D.Render2D/Animation/Animation2D.cs');
const scheduler = read('src/Avalonia2D.Avalonia/Scheduling/RenderSurfaceScheduler2D.cs');
const stableAsset = read('src/Avalonia2D.Resources/Assets/StableAssetReference2D.cs');
const stage97Tests = read('tests/Avalonia2D.Tests/Stage97Physics2Tests.cs');
const stage98Tests = read('tests/Avalonia2D.Tests/Stage98GpuEffectsRenderGraphTests.cs');
const stage99Tests = read('tests/Avalonia2D.Tests/Stage99AssetsSerializationApiTests.cs');
const stage910Tests = read('tests/Avalonia2D.Tests/Stage910ProductionRcTests.cs');
const packages = read('Directory.Packages.props');
const globalJson = read('global.json');

const captureTemplateCount = (engineSceneSerializer.match(/internal\s+HashSet<string>\s+CaptureTemplateNodeIds\s*\(\s*\)/g) ?? []).length;
if (captureTemplateCount !== 1) fail(`Control debug pass requires exactly one CaptureTemplateNodeIds declaration; found ${captureTemplateCount}.`);
for (const token of ['ValidateStableNodeIds(root);', 'ValidateSerializedReferences(assets)', 'StableEntityId2D.Parse(id)', 'Duplicate prefab node id'])
  need(engineSceneSerializer, token, `EngineScene preflight hardening missing: ${token}`);
for (const token of ['IsRuntimeBound', 'ValidateSerializedReferences']) need(engineBindings, token, `Engine asset-binding consistency hardening missing: ${token}`);
for (const token of ['runtime-bound', 'EngineAssetBindings2D']) need(editorAssets, token, `Editor stable/runtime asset identity hardening missing: ${token}`);
for (const token of ['_invalidationRevisionByKey', 'WasInvalidatedSinceLocked', 'PublishedSlot', 'IsReservedByPendingLoadLocked', 'entry.ReferenceCount != 0 || entry.Pinned || IsReservedByPendingLoadLocked(i)']) need(assets, token, `Asset hot-reload race hardening missing: ${token}`);
if (broadPhase.includes('ArrayPool<int>')) fail('Physics broad-phase traversal must not rent ArrayPool<int> in the owner-thread query hot path.');
for (const token of ['_traversalStack', 'EnsureTraversalCapacity']) need(broadPhase, token, `Physics retained traversal stack missing: ${token}`);
for (const token of ['fraction == best && fixtureIndex >= bestFixture', 'var hasHit = false;', 'return hasHit;']) need(physics, token, `Physics deterministic/end-point query hardening missing: ${token}`);
need(physicsTypes, 'centroid.LengthSquared()', 'Offset capsule inertia must include the parallel-axis contribution.');
const stateStart = animation.indexOf('public void AddState(int layer');
const stateEnd = animation.indexOf('public void AddTransition(AnimationControllerTransition2D', stateStart);
const stateMethod = stateStart >= 0 && stateEnd > stateStart ? animation.slice(stateStart, stateEnd) : '';
if (!stateMethod.includes('_mixer.LayerCount') || stateMethod.indexOf('_mixer.LayerCount') > stateMethod.indexOf('_states.Add')) fail('Animation controller must validate the layer before mutating state tables.');
need(scheduler, '_clock.Frequency <= 0', 'Render scheduler must reject a non-positive clock frequency at construction.');
need(stableAsset, 'public bool IsValid', 'Stable asset references must reject invalid default values before persistence.');
for (const token of ['RaycastTieBreaksByStableFixtureSlotAndShapeCastIncludesEndpointTouch', 'OffsetCapsuleUsesParallelAxisInertiaAboutBodyOrigin']) need(stage97Tests, token, `Physics debug regression missing: ${token}`);
need(stage98Tests, 'AnimationControllerRejectsInvalidLayerBeforeMutatingStateTables', 'Animation transactional registration regression is missing.');
for (const token of ['HotReloadDuringInFlightImportRetriesInsteadOfPublishingStaleAsset', 'DefaultStableAssetReferenceCannotEnterSceneAssetTable', 'MalformedPrefabStableIdIsRejectedBeforeVariantCanBeCreated', 'MalformedEngineStableIdFailsBeforeReplaceDestroysLiveScene']) need(stage99Tests, token, `Stage 9.9 debug regression missing: ${token}`);
need(stage910Tests, 'RenderSchedulerRejectsInvalidClockFrequencyAtConstruction', 'Stage 9.10 scheduler debug regression is missing.');
if (!globalJson.includes('8.0.100')) fail('Control debug pass must keep SDK 8.0.100 pinned.');
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5')) fail(`Control debug pass must keep Avalonia 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);

console.log('Stage 9.10 control debug validation passed (.NET 8 / SDK 8.0.100 / Avalonia 11.2.5 unchanged).');
