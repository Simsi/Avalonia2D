import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';

const root = path.resolve(import.meta.dirname, '..');
const required = [
  'src/Avalonia2D.Scene/Avalonia2D.Scene.csproj',
  'src/Avalonia2D.Scene/Scene2D.cs',
  'src/Avalonia2D.Scene/World/World2D.cs',
  'src/Avalonia2D.Scene/World/Node2D.cs',
  'src/Avalonia2D.Scene/World/NodeHandle2D.cs',
  'src/Avalonia2D.Scene/World/Transform2D.cs',
  'src/Avalonia2D.Scene/World/WorldCommands2D.cs',
  'src/Avalonia2D.Scene/World/WorldChangeJournal2D.cs',
  'src/Avalonia2D.Scene/World/WorldSnapshot2D.cs',
  'src/Avalonia2D.Scene/Cameras/Camera2D.cs',
  'src/Avalonia2D.Scene/Cameras/CameraSnapshot2D.cs',
  'src/Avalonia2D.Scene/Cameras/CameraView2D.cs',
  'src/Avalonia2D.Scene/Input/InputSnapshot2D.cs',
  'src/Avalonia2D.Scene/Input/InputState2D.cs',
  'Demo/Avalonia2D.Demo/MainView.axaml.cs',
  'tests/Avalonia2D.Tests/World2DTests.cs',
  'tests/Avalonia2D.Tests/Camera2DTests.cs',
  'tests/Avalonia2D.Tests/Scene2DTests.cs',
  'tests/Avalonia2D.Tests/InputState2DTests.cs',
  'Docs/SCENE_WORLD_CONTRACT.md',
  'CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'KNOWN_ISSUES.md'
];
const missing = required.filter(file => !fs.existsSync(path.join(root, file)));
if (missing.length) {
  console.error(`Missing Stage 3 files:\n${missing.join('\n')}`);
  process.exit(1);
}

for (const script of ['validate-stage2.mjs']) {
  const result = spawnSync(process.execPath, [path.join(import.meta.dirname, script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
}

const sceneRoot = path.join(root, 'src/Avalonia2D.Scene');
const sceneFiles = [];
function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walk(full);
    else if (entry.name.endsWith('.cs')) sceneFiles.push(full);
  }
}
walk(sceneRoot);
const sceneText = sceneFiles.map(file => fs.readFileSync(file, 'utf8')).join('\n');
for (const forbidden of ['Matrix4x4', 'Object3D', 'Scene3D', 'RenderTargetBitmap', 'Action<World2D>']) {
  if (sceneText.includes(forbidden)) {
    console.error(`Stage 3 scene model contains forbidden token: ${forbidden}`);
    process.exit(1);
  }
}
for (const token of [
  'record struct NodeHandle2D', 'uint WorldId', 'uint Generation',
  'struct NodeSlot', 'WorldCommandKind2D', 'ConcurrentQueue<WorldCommand2D>',
  'WorldChangeJournal2D', 'WorldSnapshotBuffer2D[]', 'new(), new(), new()',
  'WorldSnapshotLease2D', 'LeaseTicket2D', '_nextUnusedSlot', 'ReleaseOwnership', 'ClaimOwnership',
  'CameraScalingMode2D.Stretch', 'CameraScalingMode2D.Fill', 'CameraScalingMode2D.PixelPerfect', 'PixelSnapping',
  'WorldToPixelPoint', 'PixelToWorldPoint', 'previous.LogicalDelta + eventDelta', 'ulong KeysDownMask'
]) {
  if (!sceneText.includes(token)) {
    console.error(`Stage 3 scene contract missing token: ${token}`);
    process.exit(1);
  }
}
if (sceneText.includes('ImmutableArray<InputKey2D>')) {
  console.error('Input snapshots must use the fixed key bitmask rather than per-step immutable arrays.');
  process.exit(1);
}

const solution = fs.readFileSync(path.join(root, 'Avalonia2D.sln'), 'utf8');
if (!solution.includes('src\\Avalonia2D.Scene\\Avalonia2D.Scene.csproj')) {
  console.error('Avalonia2D.Scene project is not included in the solution.');
  process.exit(1);
}

console.log(`Stage 3 scene/world contract validation passed (${sceneFiles.length} scene C# files).`);
