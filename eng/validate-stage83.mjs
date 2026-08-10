import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const previous = spawnSync(process.execPath, [path.join(root, 'eng/validate-stage82.mjs')], { stdio: 'inherit' });
if (previous.status !== 0) process.exit(previous.status ?? 1);

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const requireToken = (text, token, message) => {
  if (!text.includes(token)) {
    console.error(message ?? `Stage 8.3 contract missing: ${token}`);
    process.exit(1);
  }
};
const forbidToken = (text, token, message) => {
  if (text.includes(token)) {
    console.error(message ?? `Stage 8.3 forbidden legacy token remains: ${token}`);
    process.exit(1);
  }
};

const registry = read('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs');
const surface = read('src/Avalonia2D.Graphics/RenderSurface2D.cs');
const gl = read('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs');
const webglDevice = read('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs');
const webglWriter = read('src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs');
const tests = read('tests/Avalonia2D.Tests/Stage83RhiStreamingRegistryTests.cs');
const benchmark = read('benchmarks/Avalonia2D.Benchmarks/Program.cs');
const assemblyInfo = read('src/Avalonia2D.Graphics/AssemblyInfo.cs');
const demo = read('Demo/Avalonia2D.Demo/MainView.axaml.cs');
const demoXaml = read('Demo/Avalonia2D.Demo/MainView.axaml');
const demoApp = read('Demo/Avalonia2D.Demo/App.axaml.cs');
const desktopDemo = read('Demo/Avalonia2D.Demo.Desktop/Program.cs');
const docs = read('Docs/RHI_STREAMING_REGISTRY_8_3.md');
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
const packages = read('Directory.Packages.props');

// Stage 9.2 intentionally supersedes the Stage 8.3 borrowed-journal/submission-lease details with
// backend-owned immutable change records plus ref-counted staging payloads and explicit ACK.
if (/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:[2-9]|[1-9][0-9]+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props) || stage10Successor) {
  for (const token of [
    'RhiResourceResidency2D.Streaming', 'RhiUploadArena2D', 'CaptureSubmissionDelta(',
    'AcknowledgeSubmission(', 'EnsureJournalAppendIsSafeLocked()', 'GpuStateInvalidated',
    'PendingUploadBytes', 'StagingAllocatedBytes'
  ]) requireToken(registry, token, `Stage 9.2 RHI successor contract missing: ${token}`);
  for (const token of ['CaptureSubmissionDelta(', 'AcknowledgeSubmission(']) {
    requireToken(gl, token, `Stage 9.2 OpenGL submission contract missing: ${token}`);
    requireToken(webglDevice, token, `Stage 9.2 WebGL submission contract missing: ${token}`);
  }
  for (const token of [
    'AutomaticDynamicBufferIsStreamingAndHasNoFullManagedMirror',
    'SubmissionCaptureOwnsPayloadWithoutHoldingRegistryLock',
    'BoundedJournalRefusesToDropUnacknowledgedStreamingWrites'
  ]) requireToken(tests, token, `Stage 9.2 RHI regression coverage missing: ${token}`);
  const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
  if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
    console.error(`Stage 9.2 successor must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
    process.exit(1);
  }
  console.log('Stage 8.3 historical RHI contract satisfied by the Stage 9.2 residency/staging successor (Avalonia 11.2.5 pinned).');
  process.exit(0);
}

for (const token of [
  'internal const int MaximumJournalEntries = 8192',
  'private const int BufferMergeGapBytes = 256',
  'private readonly RhiRegistryChange2D[] _journal',
  'public RhiResourceUpdateBatch2D BeginUpdateBatch()',
  'internal RhiResourceUpdateBatch2D BeginFrameTransaction()',
  'PrepareChangedNotificationLocked()',
  'AppendBufferUpdateLocked(',
  'AppendTextureUpdateLocked(',
  'TryMergeBufferUpdates(',
  'TryMergeTextureUpdates(',
  'FindFirstJournalOffsetAfter(',
  'RhiRegistryDeltaBuffer2D destination',
  'internal readonly struct RhiRegistryChangeSequence2D',
  'public RhiRegistryChangeSequence2D Changes',
  'public ref readonly RhiRegistryChange2D this[int index]',
  '_journal, JournalIndex(firstOffset), changeCount',
  'RhiResourceCreate2D(object Descriptor, byte[] Source, int SourceOffset, int Length)',
  'RhiBufferUpdate2D(int Offset, byte[] Source, int SourceOffset, int Length)',
  'int SourceRowPitch',
  'internal readonly struct RhiRegistryChange2D',
  'public RhiResourceCreate2D CreatePayload { get; }',
  'public RhiBufferUpdate2D BufferUpdate { get; }',
  'public RhiTextureUpdate2D TextureUpdate { get; }',
  'internal sealed class RhiRegistryDeltaBuffer2D',
  'CoalescedMutationCount',
  'ChangeNotificationCount'
]) requireToken(registry, token, `Stage 8.3 typed/reusable RHI registry contract missing: ${token}`);

forbidToken(registry, 'for (var offset = firstOffset; offset < _journalCount; offset++)',
  'Stage 8.3 incremental delta capture must borrow the journal ring instead of copying K change structs.');

for (const token of [
  'object? Payload',
  'Queue<RhiRegistryChange2D>',
  'ImmutableArray<RhiRegistryChange2D>',
  '.Where(change => change.Serial > afterSerial)',
  'ToImmutableArray()',
  'new byte[checked(tightPitch * height)]',
  '(byte[])Data.Clone()',
  'initialData.ToArray()',
  'private void SignalChanged()'
]) forbidToken(registry, token, `Stage 8.3 legacy allocation/boxing path remains: ${token}`);

requireToken(surface, 'using var resourceTransaction = Resources.BeginFrameTransaction();',
  'Stage 8.3 frame recording must suppress recursive resource-write render invalidations.');

for (const token of [
  'private const int GlUnpackRowLength = 0x0CF2',
  'private readonly RhiRegistryDeltaBuffer2D _deltaBuffer = new(256)',
  'registry.BeginSubmission(',
  'using var submission =',
  'change.CreatePayload',
  'change.BufferUpdate',
  'change.TextureUpdate',
  'BindStreamBuffer(',
  'BindStreamTexture(',
  'ResetStreamUploadBindings()',
  'ref readonly var change = ref changes[changeIndex]',
  '_native.PixelStorei(GlUnpackRowLength',
  'update.SourceRowPitch / descriptor.BytesPerPixel'
]) requireToken(gl, token, `Stage 8.3 OpenGL streaming path missing: ${token}`);
forbidToken(gl, 'change.Payload', 'Stage 8.3 OpenGL backend must not unbox generic RHI payloads.');

for (const token of [
  'private readonly RhiRegistryDeltaBuffer2D _deltaBuffer = new(256)',
  'registry.BeginSubmission(',
  'using var submission =',
  'delta.ChangeCount'
]) requireToken(webglDevice, token, `Stage 8.3 WebGL device reusable-delta path missing: ${token}`);
for (const token of [
  'WriteInt32(delta.ChangeCount)',
  'change.CreatePayload',
  'change.BufferUpdate',
  'change.TextureUpdate',
  'WriteStridedBytes(',
  'texture.SourceRowPitch',
  'uploadedBytes += texture.DataLength',
  'ref readonly var change = ref changes[changeIndex]',
  'WriteChange(in change, ref uploadedBytes)'
]) requireToken(webglWriter, token, `Stage 8.3 WebGL packet streaming path missing: ${token}`);
forbidToken(webglWriter, 'change.Payload', 'Stage 8.3 WebGL packet writer must not unbox generic RHI payloads.');

for (const token of [
  'ConsecutiveBufferWritesCoalesceIntoOneRetainedRange',
  'CoalescedTailRemainsReplayableAfterConsumerAdvancedToPreviousSerial',
  'BufferCoalescingDoesNotCrossAnotherResourceMutation',
  'TextureStreamingReferencesRetainedMirrorWithoutTightTemporaryArray',
  'FullSnapshotReferencesReconstructibleRetainedStateWithoutCloning',
  'IncrementalDeltaCaptureDoesNotAllocateAfterWarmup',
  'PublicResourceUpdateBatchEmitsOneChangedNotification',
  'RenderFrameResourceWritesDoNotRecursivelyInvalidateSurface',
  'IncrementalDeltaTraversesWrappedJournalWithoutCopying',
  'BoundedJournalRequestsFullSnapshotAfterRealHistoryGap'
]) requireToken(tests, token, `Stage 8.3 regression coverage missing: ${token}`);

for (const token of ['RunRhiStreamingRegistry();', 'rhi-stream-registry-', 'RhiRegistryDeltaBuffer2D(64)'])
  requireToken(benchmark, token, `Stage 8.3 benchmark coverage missing: ${token}`);
requireToken(assemblyInfo, 'InternalsVisibleTo("Avalonia2D.Benchmarks")', 'Stage 8.3 benchmark must be able to exercise the internal reusable delta buffer.');

// Successor stages retain the Stage 8.3 typed/coalesced RHI architecture while advancing
// showcase identity, log filename and engine version.
if (!/(Stage 8\.(?:[3-9]|[1-9][0-9]+)|Stage 9\.|Stage 10\.)/.test(demo + '\n' + demoXaml + '\n' + demoApp)) {
  console.error('Stage 8.3+ showcase identity is stale.');
  process.exit(1);
}
for (const token of ['rhiChanges=', 'rhiJournal=', 'rhiCoalescedMutations=', 'rhiNotifications='])
  requireToken(demo, token, `Stage 8.3 structured runtime RHI diagnostic missing: ${token}`);
if (!/avalonia2d-stage8(?:[3-9]|[1-9][0-9]+)\.jsonl/.test(desktopDemo) && !/avalonia2d-stage9[0-9]+\.jsonl/.test(desktopDemo) && !/avalonia2d-stage10\.jsonl/.test(desktopDemo) && !/avalonia2d-stage11\.jsonl/.test(desktopDemo)) {
  console.error('Stage 8.3+ Desktop structured-log filename is stale.');
  process.exit(1);
}
for (const token of ['typed bounded journal', 'retained mirror', 'render scheduling'])
  requireToken(docs.toLowerCase(), token.toLowerCase(), `Stage 8.3 architecture document missing topic: ${token}`);

const engineVersion = props.match(/<Avalonia2DEngineVersion>0\.1\.0-alpha\.8\.(\d+)(?:\.\d+)?<\/Avalonia2DEngineVersion>/);
if ((!engineVersion || Number(engineVersion[1]) < 3) && !stage10Successor) {
  console.error('Stage 8.3 requires engine version 0.1.0-alpha.8.3 or a later Stage 8.x successor.');
  process.exit(1);
}
const avaloniaVersions = [...packages.matchAll(/PackageVersion Include="Avalonia(?:\.[^"]+)?" Version="([^"]+)"/g)].map(match => match[1]);
if (!avaloniaVersions.length || !avaloniaVersions.every(version => version === '11.2.5') || /Version="12\./.test(packages)) {
  console.error(`Stage 8.3 must keep Avalonia exactly 11.2.5: ${avaloniaVersions.join(', ') || 'none'}`);
  process.exit(1);
}

console.log('Stage 8.3 RHI Streaming/Registry 3.0 validation passed (Avalonia 11.2.5 pinned).');
