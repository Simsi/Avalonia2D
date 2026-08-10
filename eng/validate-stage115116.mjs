import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage113114.mjs');
run('test-webgl-module.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const target = path.join(root, file);
  if (!fs.existsSync(target)) fail(`Missing Stage 11.5/11.6 file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 11.5/11.6 contract token: ${token}`);
  return text;
};

{ const text = need('Directory.Build.props', []); if (!text.includes('0.1.0-alpha.11.6') && !text.includes('0.1.0-alpha.11.8')) fail('Stage 11.5/11.6 gate requires 11.6 or the 11.8 successor identity.'); }

const registry = need('src/Avalonia2D.Graphics/Rhi/RhiResourceRegistry2D.cs', [
  '_recordingEntries', 'GetRecordingDescriptor', 'GetRecordingMetadata', 'PublishRecordingEntryLocked',
  'UnpublishRecordingEntryLocked', 'BuildRecordingMetadata', 'RhiRenderPipelineRecordingMetadata2D',
  'HasVertexStep', 'HasInstanceStep', 'WriteBufferRanges(', 'RhiBufferUploadRange2D'
]);
void registry;
const commands = need('src/Avalonia2D.Graphics/Rhi/RhiCommands2D.cs', [
  '_referenceMarks', '_referenceEpoch', 'GetRecordingMetadata<RhiRenderPipelineRecordingMetadata2D>',
  'GetRecordingDescriptor<RhiBufferDescriptor2D>', 'RecomputeDrawCapacities', '_vertexCapacity', '_instanceCapacity',
  'BindingLayoutMatches', 'EnsureReferenceMarkCapacity'
]);
if (commands.includes('_resources.GetDescriptor<')) fail('Stage 11.5 command recording must not call the locked descriptor API.');
if (commands.includes('_resources.IsAlive(')) fail('Stage 11.5 command recording must not call the locked IsAlive API.');
if (/for\s*\([^)]*_referenceCount/.test(commands)) fail('Stage 11.5 resource reference dedup must not restore a linear reference scan.');

need('src/Avalonia2D.Graphics/Rhi/RhiTypes2D.cs', ['RhiBufferUploadRange2D', 'SourceOffset', 'DestinationOffset', 'Length']);
need('src/Avalonia2D.Graphics/Rhi/RhiSubmission2D.cs', ['TransportCommandStreamReuseCount']);
need('src/Avalonia2D.Engine/Diagnostics/PerformanceObservatory2D.cs', ['TransportCommandStreamReuseCount']);
for (const file of [
  'src/Avalonia2D.Render2D/Sprites/RetainedSpriteInstanceBuffer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/ShapeRenderer2D.cs',
  'src/Avalonia2D.Render2D/Text/TextRenderer2D.cs',
  'src/Avalonia2D.Render2D/Shapes/VectorMeshRenderer2D.cs'
]) need(file, ['WriteBufferRanges']);

const gl = need('src/Avalonia2D.Backends.OpenGL/OpenGlRhiDevice2D.cs', [
  'ConfiguredVertexBufferValid', 'VertexLayoutPlan', 'VertexAttributePlan', 'PipelineBinding?[] Bindings',
  '_gl.EnableVertexAttribArray(attribute.ShaderLocation)', '_native.VertexAttribDivisor(attribute.ShaderLocation'
]);
const glSetVertex = gl.slice(gl.indexOf('private void SetVertexBuffer'), gl.indexOf('private void SetIndexBuffer'));
if (glSetVertex.includes('EnableVertexAttribArray') || glSetVertex.includes('VertexAttribDivisor'))
  fail('Stage 11.6 OpenGL slice rebinding must not repeat invariant enable/divisor calls.');
if (glSetVertex.includes('GetVertexFormat(')) fail('Stage 11.6 OpenGL slice rebinding must use compiled vertex-format plans.');

const writer = need('src/Avalonia2D.Backends.WebGL/WebGlRhiPacketWriter2D.cs', [
  'internal const ushort Version = 6', 'FlagReuseCommandStream = 8', 'FlagDefineCommandStream = 16',
  'CommandStreamCacheSize = 8', 'LastCommandStreamReused', 'FindCachedCommandStream',
  'CommandTransportEquals', 'ResetCommandCache', 'if (!LastCommandStreamReused)'
]);
void writer;
const webgl = need('src/Avalonia2D.Backends.WebGL/avalonia2d.webgl.js', [
  'PACKET_VERSION = 6', 'class CachedValueReader', 'beginCapture()', 'commandStreams: new Array(8)',
  'reuseCommandStream', 'defineCommandStream', 'Float64Array.from(reader.endCapture())',
  'attribute.compiledFormat', 'vertexBufferLayouts', 'bindingLayouts'
]);
const webglSetVertex = webgl.slice(webgl.indexOf('function setVertexBuffer'), webgl.indexOf('function setIndexBuffer'));
if (webglSetVertex.includes('enableVertexAttribArray') || webglSetVertex.includes('vertexAttribDivisor'))
  fail('Stage 11.6 WebGL slice rebinding must not repeat invariant enable/divisor calls.');
if (webglSetVertex.includes('vertexFormat(gl, attribute.format)'))
  fail('Stage 11.6 WebGL slice rebinding must use precompiled vertex formats.');
need('src/Avalonia2D.Backends.WebGL/WebGlRhiDevice2D.cs', ['_writer.ResetCommandCache()', 'ResetAfterContextRestore']);
need('eng/test-webgl-module.mjs', ['createSteadyRasterReusePacket', 'retained command stream', 'w.u16(12)']);
need('tests/Avalonia2D.Tests/Stage115116RhiExecutorTests.cs', [
  'BulkBufferUploadRangesJournalSparseUpdatesWithoutPerRangeRegistryCalls',
  'RecordingViewRejectsDestroyedHandleImmediately',
  'RepeatedSlicesOfSameBufferAreReferencedOncePerCommandBuffer',
  'BoundSliceCapacityIsRecomputedOnlyWhenVertexBindingChanges'
]);
need('Docs/RHI_EXECUTOR_11_5_11_6.md', ['Stage 11.5', 'Stage 11.6', 'Lock-free immutable recording view', 'retained command streams', 'zero bytes']);
need('Docs/WEBGL_PACKET.md', ['current ABI v6', 'bit 3', 'bit 4', 'CachedValueReader']);
need('HANDOFF.md', ['0.1.0-alpha.11.6', 'Stage 11.7', 'WriteBufferRanges', 'packet ABI is now **v6**']);
need('CHANGELOG.md', ['0.1.0-alpha.11.6', 'O(1)', 'WebGL packet ABI to **v6**']);
need('README.md', ['0.1.0-alpha.11.6', 'Stage 11.5 / 11.6', 'validate-stage115116.mjs']);
need('VALIDATION.md', ['0.1.0-alpha.11.6', 'Stage 11.5 acceptance', 'Stage 11.6 acceptance']);

for (const file of ['build.sh', 'build.ps1', 'eng/publish-desktop-production.sh', 'eng/publish-desktop-production.ps1', 'eng/publish-browser-production.sh', 'eng/publish-browser-production.ps1', '.github/workflows/validate.yml'])
  need(file, ['validate-stage115116.mjs']);

console.log('Stage 11.5 RHI 4.0 + Stage 11.6 OpenGL/WebGL2 Executor 4.0 validation passed.');
