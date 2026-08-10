import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage85-debug.mjs');
run('test-webgl-module.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) { console.error(message ?? `Stage 9.2 contract missing: ${token}`); process.exit(1); }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) { console.error(message ?? `Stage 9.2 forbidden token present: ${token}`); process.exit(1); }
};

const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');
const globalJson = read('global.json');
const diagnostics = read('src/Avalonia2D.Core/Diagnostics/EngineDiagnostics2D.cs');
const surface = read('src/Avalonia2D.Graphics/RenderSurface2D.cs');
const types = read('src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs');
const descriptors = read('src/Avalonia2D.Graphics/Rhi/RhiDescriptors2D.cs');
const registry = read('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs');
const gl = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs');
const webglDevice = read('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs');
const packet = read('src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs');
const webgl = read('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const demoScene = read('Demo/Avalonia2D.Demo/Scenes/Stage6RetainedDemo2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage83RhiStreamingRegistryTests.cs');
const particles = read('src/Avalonia2D.Render2D/Particles/GpuParticleSystem2D.cs');
const retainedSprites = read('src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs');
const tilemaps = read('src/Avalonia2D.Render2D/Tilemaps/TilemapRenderer2D.cs');

if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.2 historical gate requires Stage 9.2 or a later Stage 9.x successor.'); process.exit(1); }
requireToken(globalJson, '"version": "8.0.100"', '.NET SDK baseline must remain 8.0.100.');
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 9.2 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

for (const token of ['EngineDiagnosticsMode2D', 'Production', 'Development', 'Profiling', 'TrackManagedFrameAllocations', 'GpuTimingEnabled']) requireToken(diagnostics, token);
for (const token of ['EngineDiagnostics2D.TrackManagedFrameAllocations', 'Resources.NotifyContextGeneration(contextGeneration)']) requireToken(surface, token);
for (const token of ['Automatic', 'Retained', 'Streaming', 'GpuOnly', 'GpuMutable']) requireToken(types, token);
for (const token of ['RhiResourceResidency2D residency = RhiResourceResidency2D.Automatic', 'public RhiResourceResidency2D Residency']) requireToken(descriptors, token);
for (const token of [
  'RhiUploadArena2D', 'CaptureSubmissionDelta(', 'AcknowledgeSubmission(', '_dependents', '_pendingBootstrapReleases',
  'EnsureJournalAppendIsSafeLocked()', 'HasUnreconstructibleStreamingStateLocked()', 'GpuStateInvalidated',
  'RetainedCpuBytes', 'BootstrapCpuBytes', 'PendingUploadBytes', 'StagingAllocatedBytes', 'LogicalGpuBytes'
]) requireToken(registry, token);
forbidToken(registry, 'RhiRegistrySubmissionLease2D');
forbidToken(registry, 'System.Threading.Monitor.Enter(_gate)');

for (const token of ['CaptureSubmissionDelta(', 'AcknowledgeSubmission(', 'InsertRetirementFenceIfNeeded()', 'EngineDiagnostics2D.GpuTimingEnabled', '_forceFullSnapshot = true', 'forceFullSnapshot || _forceFullSnapshot']) requireToken(gl, token);
if ((gl.match(/FenceSync\(/g) ?? []).length > 1) { console.error('OpenGL contains more than one fence creation call; per-frame fence path may have returned.'); process.exit(1); }
for (const token of ['CaptureSubmissionDelta(', 'AcknowledgeSubmission(', 'requireRetirementFence', 'EngineDiagnostics2D.GpuTimingEnabled']) requireToken(webglDevice, token);
if (!packet.includes('internal const ushort Version = 4') && !packet.includes('internal const ushort Version = 5') && !packet.includes('internal const ushort Version = 6')) { console.error('Stage 9.2+ WebGL packet must be ABI v4 or a compatible successor.'); process.exit(1); }
for (const token of ['enableGpuTiming', 'requireRetirementFence']) requireToken(packet, token);
if (!webgl.includes('PACKET_VERSION = 4') && !webgl.includes('PACKET_VERSION = 5') && !webgl.includes('PACKET_VERSION = 6')) { console.error('Stage 9.2+ WebGL executor must be ABI v4 or a compatible successor.'); process.exit(1); }
for (const token of ['const enableGpuTiming = (flags & 2) !== 0', 'const requireRetirementFence = (flags & 4) !== 0', 'if (requireRetirementFence)']) requireToken(webgl, token);

for (const source of [retainedSprites, tilemaps, particles]) requireToken(source, 'GpuStateInvalidated');
for (const token of ['ResetParticleState', 'deterministically reseeded']) requireToken(particles, token);

for (const token of ['1_000_000', 'Copy diagnostic bundle JSON', 'RHI logical GPU / retained CPU']) requireToken(demo + '\n' + demoXaml + '\n' + demoScene, token);
if (!/Stage 9\.(?:[2-9]|[1-9][0-9]+)/.test(demo + '\n' + demoXaml) && !/Stage 10\./.test(demo + '\n' + demoXaml)) { console.error('Stage 9.2+ showcase identity is stale.'); process.exit(1); }
for (const token of [
  'AutomaticDynamicBufferIsStreamingAndHasNoFullManagedMirror',
  'SubmissionCaptureOwnsPayloadWithoutHoldingRegistryLock',
  'AcknowledgementReleasesJournalButCapturedPayloadRemainsReadableUntilScratchReset',
  'GpuMutableBufferNeverPretendsToHaveAuthoritativeCpuMirror',
  'ForcedContextRebuildAcceptsRepublishedStreamingStateAfterBootstrapWasAcknowledged',
  'BoundedJournalRefusesToDropUnacknowledgedStreamingWrites'
]) requireToken(tests, token);

for (const file of ['CHANGELOG.md', 'HANDOFF.md', 'VALIDATION.md', 'Docs/STAGE_9_1_9_2.md', 'Docs/TECHNICAL_AUDIT_AND_PLAN.md']) {
  if (!fs.existsSync(path.join(root, file))) { console.error(`Missing Stage 9.2 documentation: ${file}`); process.exit(1); }
}

console.log('Stage 9.1 + 9.2 diagnostics/RHI residency/upload/synchronization validation passed (.NET 8, Avalonia 11.2.5 pinned).');
