import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = script => {
  const result = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (result.status !== 0) process.exit(result.status ?? 1);
};
run('validate-stage115116.mjs');
run('test-webgl-module.mjs');
run('validate-public-api.mjs');

const read = file => fs.readFileSync(path.join(root, file), 'utf8');
const fail = message => { console.error(message); process.exit(1); };
const need = (file, tokens) => {
  const target = path.join(root, file);
  if (!fs.existsSync(target)) fail(`Missing Stage 11.7/11.8 file: ${file}`);
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) fail(`${file} is missing Stage 11.7/11.8 contract token: ${token}`);
  return text;
};

need('Directory.Build.props', ['0.1.0-alpha.11.8']);
need('src/Avalonia2D.Render2D/Atlases/AtlasTypes2D.cs', [
  'MaximumArrayPoolBytes', 'PageResidency', 'ResidentArrayLayers', 'ResidentGpuBytes'
]);
const atlas = need('src/Avalonia2D.Render2D/Atlases/TextureAtlas2D.cs', [
  'EstimateAdditionalResidentBytesForRegion', 'DetermineNewPoolLayerCount', 'PageGpuBytes()',
  'residentLayers', 'PageGpuBytes()', '_textures.Destroy(pool.Texture)'
]);
if (!atlas.includes('_options.PageResidency')) fail('Stage 11.7 atlas pools must propagate configured GPU residency.');
need('src/Avalonia2D.Render2D/Assets/TextureAssetTypes2D.cs', [
  'BudgetAdmissionFailures', 'GpuRestores', 'TextureResidencyBudgetException2D'
]);
const assets = need('src/Avalonia2D.Render2D/Assets/TextureAssetManager2D.cs', [
  'EnsureBudgetForRegionLocked', 'EstimateGpuBytesLocked', 'MaximumArrayPoolBytes',
  'RhiResourceResidency2D.GpuMutable', 'OnGpuStateInvalidated', 'NeedsRestore', 'ReloadInvalidatedAsync'
]);
if (assets.includes('RhiResourceResidency2D.Retained // asset atlas')) fail('Stage 11.7 asset atlas must not retain a second full RHI CPU mirror.');
need('src/Avalonia2D.Graphics/Materials/Material2D.cs', [
  'MaterialStatistics2D', 'SignatureHash', 'ContentEquals', 'UniformBufferOffsetAlignment',
  'GpuMutable', 'BindingCacheHits', 'PackedUniformBytes', 'GpuRestoreUploads'
]);
need('src/Avalonia2D.Render2D/Animation/GpuAnimationTexture2D.cs', [
  'GpuAnimationPrecision2D', 'Normalized8', 'Float32', 'Rgba32Float', 'GpuMutable', 'OnGpuStateInvalidated'
]);

const vector = need('src/Avalonia2D.Render2D/Shapes/VectorPath2D.cs', [
  '_subpathCount', '_revision', '_flattenCache', 'FlattenCacheHits', 'FlattenCacheMisses', 'Touch()'
]);
if (/HasSecondSubpath\s*\{[\s\S]{0,300}?foreach/.test(vector)) fail('Stage 11.8 vector subpath detection must remain O(1), not rescan commands.');
const lighting = need('src/Avalonia2D.Render2D/Lighting/Lighting2D.cs', [
  'CompactedSlots', '_storeToDense', '_denseToStore', '_denseCount', 'UploadDenseSlot', 'pass.Draw(4, _denseCount)'
]);
if (lighting.includes('pass.Draw(4, metadata.SlotHighWater)')) fail('Stage 11.8 lighting must submit dense active lights, not store slot high-water.');
need('src/Avalonia2D.Graphics/RenderGraphResourcePool2D.cs', [
  'RenderGraphResourcePoolStatistics2D', 'TextureReuseHits', 'BufferReuseHits', 'EvictedResources',
  'TrimToBudgetLocked', 'GetStatistics()'
]);
need('tests/Avalonia2D.Tests/Stage117118ResourcesSubsystemTests.cs', [
  'AtlasArrayPoolIsBoundedByPhysicalByteBudgetAndReleasedWhenEmpty',
  'MaterialBindingsShareOneAlignedPackedParameterTable',
  'AnimationAutoPrecisionPromotesTransformsButKeepsColorDataCompact',
  'AnimationLayersOfDifferentDurationsStillSpanTheFullTextureRow',
  'VectorPathReusesFlattenedContoursUntilMutation',
  'LightingCompactsHolesInsteadOfSubmittingSlotHighWater',
  'RenderGraphPoolReportsReuseAndTrimsOnlyToRequestedBudget'
]);
need('Docs/GPU_RESOURCES_SUBSYSTEM_CONVERGENCE_11_7_11_8.md', [
  'Stage 11.7', 'Stage 11.8', 'physical', 'GpuMutable', 'Material', 'Vector', 'Lighting', 'RenderGraph'
]);
need('HANDOFF.md', ['0.1.0-alpha.11.8', 'Stage 11.9', 'MaximumArrayPoolBytes', 'CompactedSlots']);
need('CHANGELOG.md', ['0.1.0-alpha.11.8', 'Stage 11.7', 'Stage 11.8', 'TextureResidencyBudgetException2D']);
need('README.md', ['0.1.0-alpha.11.8', 'validate-stage117118.mjs']);
need('VALIDATION.md', ['0.1.0-alpha.11.8', 'Stage 11.7 acceptance', 'Stage 11.8 acceptance', 'validate-stage117118.mjs']);

for (const file of ['build.sh', 'build.ps1', 'eng/publish-desktop-production.sh', 'eng/publish-desktop-production.ps1', 'eng/publish-browser-production.sh', 'eng/publish-browser-production.ps1', '.github/workflows/validate.yml'])
  need(file, ['validate-stage117118.mjs', 'validate-stage115116.mjs']);

console.log('Stage 11.7 GPU Resource/Material/Texture Architecture 6.0 + Stage 11.8 subsystem convergence validation passed.');
