import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => { const r = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' }); if (r.status !== 0) process.exit(r.status ?? 1); };
run('validate-stage96.mjs');
const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const exists = file => fs.existsSync(path.join(root, file));
const need = (text, token, message) => { if (!text.includes(token)) { console.error(message ?? `Stage 9.7 contract missing: ${token}`); process.exit(1); } };
const forbid = (text, token, message) => { if (text.includes(token)) { console.error(message ?? `Stage 9.7 forbidden token: ${token}`); process.exit(1); } };

const files = [
  'src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsBroadPhaseTree2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs',
  'src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs',
  'src/Avalonia2D.Scene/World/Transform2D.cs',
  'src/Avalonia2D.Scene/World/World2D.cs',
  'tests/Avalonia2D.Tests/Stage97Physics2Tests.cs',
  'benchmarks/Avalonia2D.Benchmarks/Program.cs',
  'Docs/PHYSICS_2_0_9_7.md'
];
for (const file of files) if (!exists(file)) { console.error(`Missing Stage 9.7 file: ${file}`); process.exit(1); }

const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[7-9]|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.7 requires version 0.1.0-alpha.9.7 or later.'); process.exit(1); }
need(read('global.json'), '"version": "8.0.100"');
const packages = read('Directory.Packages.props');
const versions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(x => x[1]);
if (!versions.length || !versions.every(v => v === '11.2.5')) { console.error('Avalonia baseline changed.'); process.exit(1); }

const types = read('src/Avalonia2D.Physics/Dynamics/PhysicsTypes2D.cs');
const tree = read('src/Avalonia2D.Physics/Dynamics/PhysicsBroadPhaseTree2D.cs');
const collision = read('src/Avalonia2D.Physics/Dynamics/PhysicsCollision2D.cs');
const world = read('src/Avalonia2D.Physics/Dynamics/PhysicsWorld2D.cs');
const component = read('src/Avalonia2D.Physics/Dynamics/PhysicsComponent2D.cs');
const sceneWorld = read('src/Avalonia2D.Scene/World/World2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage97Physics2Tests.cs');
const benchmark = read('benchmarks/Avalonia2D.Benchmarks/Program.cs');

for (const token of ['Capsule', 'Polygon', 'Segment', 'Edge', 'Chain', 'PhysicsFixtureHandle2D', 'PhysicsFixtureDescriptor2D', 'Sensor', 'CollisionLayer', 'CollisionMask', 'PhysicsJointHandle2D', 'Distance(', 'Revolute(', 'Weld(', 'WarmStarting', 'CcdIterations', 'MaximumToiEventsPerStep']) need(types, token);
for (const token of ['PhysicsBroadPhaseTree2D', 'Insert(', 'Remove(', 'Update(', 'Query(', 'RayQuery(', 'Balance(']) need(tree, token);
if (!tree.includes('ArrayPool<int>') && !(tree.includes('_traversalStack') && tree.includes('EnsureTraversalCapacity'))) { console.error('Stage 9.7 broad-phase traversal storage contract is missing (historical ArrayPool or retained owner-thread successor).'); process.exit(1); }
for (const token of ['Collide(', 'Raycast(', 'ComputeAabb', 'Capsule', 'Polygon', 'Chain']) need(collision, token);
for (const token of ['CreateFixture(', 'DestroyFixture(', 'CreateJoint(', 'DestroyJoint(', '_broadPhase.Query', '_broadPhase.RayQuery', 'ShapeCast(', 'WarmStartContacts(', 'WarmStartJoints(', 'SolveVelocity(', 'SolvePosition(', 'SolveJointVelocity(', 'SolveJointPosition(', '_manifoldCache', 'body.Continuous', 'ToiEvents', '_world.SetTransforms']) need(world, token);
for (const token of ['CreateCodec() => new(new ComponentTypeId2D("physics.body"), 2', 'Fixtures', 'Continuous', 'FixedRotation', 'SleepThresholdScale', 'ReadVersion1']) need(component, token);
need(sceneWorld, 'SetTransforms(ReadOnlySpan<WorldTransformUpdate2D>');
for (const token of ['FixtureBodiesSupportPolygonCapsuleChainAndFilteredTreeQueries', 'ShapeCastAndRaycastResolveFixtureLevelGeometry', 'ContinuousBodyStopsAtThinWallAndReportsToi', 'PersistentContactsWarmStartAndDistanceJointParticipatesInSolver', 'PhysicsPublishesDynamicTransformsInOneBulkWorldMutation']) need(tests, token);
for (const token of ['RunPhysicsBroadPhaseAndSolver', 'const int columns = 80', 'const int rows = 50', 'const int dynamicCount = 256', 'BroadPhasePairs', 'WarmStartedContacts']) need(benchmark, token);
for (const token of ['CanvasRenderingContext2D', 'WebGL1RenderingContext', 'System.Drawing.Graphics']) forbid(types + tree + collision + world, token, `Stage 9.7 added forbidden rendering fallback dependency: ${token}`);
need(read('Docs/PHYSICS_2_0_9_7.md'), 'Stage 9.7');
console.log('Stage 9.7 Physics2D 2.0 validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
