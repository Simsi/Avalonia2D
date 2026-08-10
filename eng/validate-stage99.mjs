import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const run = spawnSync(process.execPath, [path.join(root, 'eng', 'validate-stage98.mjs')], { cwd: root, stdio: 'inherit' });
if (run.status !== 0) process.exit(run.status ?? 1);
const read = p => fs.readFileSync(path.join(root, p), 'utf8');
const requireTokens = (file, tokens) => {
  const text = read(file);
  for (const token of tokens) if (!text.includes(token)) { console.error(`${file} is missing Stage 9.9 contract token: ${token}`); process.exit(1); }
};
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!/<Avalonia2DEngineVersion>0\.1\.0-alpha\.9\.(?:9|[1-9][0-9]+)<\/Avalonia2DEngineVersion>/.test(props) && !stage10Successor) { console.error('Stage 9.9 requires engine version 0.1.0-alpha.9.9 or later Stage 9.x.'); process.exit(1); }
if (!read('global.json').includes('8.0.100')) { console.error('Stage 9.9 must keep .NET SDK 8.0.100 pinned.'); process.exit(1); }
for (const line of read('Directory.Packages.props').split(/\r?\n/).filter(x => x.includes('Avalonia'))) if (!line.includes('11.2.5')) { console.error('Stage 9.9 must keep every Avalonia package at 11.2.5.'); process.exit(1); }
requireTokens('src/Avalonia2D.Engine/Serialization/EngineSceneSerializer2D.cs', ['Avalonia2D.EngineScene', 'Avalonia2D.EnginePrefab', 'WriteTilemap', 'WriteAnimation', 'RestoreReferences', 'preserveSerializedIds: false', 'builtInFilter is not null && !builtInFilter.Contains(pair.Key)', 'baseRoot[\"assets\"] = new JsonArray()']);
requireTokens('src/Avalonia2D.Engine/Assets/EngineAssetBindings2D.cs', ['BindTexture', 'BindFont', 'BindTileSet', 'RequireBinding', 'StableAssetReference2D']);
requireTokens('src/Avalonia2D.Resources/Assets/AssetManager2D.cs', ['SetDependencies', 'SetDependenciesLocked', '_dependentsByDependency', 'AssetInvalidated', 'DependenciesMatchLocked', 'RemoveContentIndexIfOwnedLocked']);
requireTokens('src/Avalonia2D.Resources/Assets/AssetTypes2D.cs', ['IReadOnlyList<ResourceKey2D>? Dependencies']);
requireTokens('src/Avalonia2D.Engine/StableEntityId2D.cs', ['StableEntityId2D', 'Guid.NewGuid']);
requireTokens('src/Avalonia2D.Engine/Engine2D.cs', ['Stable persistence identity is lazy', 'SynchronizeStableEntityIds', 'WorldChangeKind2D.NodeDestroyed']);
requireTokens('src/Avalonia2D.Editor/Tooling/EditorSession2D.cs', ['EditorSession2D(Engine2D engine)', 'CaptureComponentNames', 'Engine.Save', 'Engine.Load']);
const components = read('src/Avalonia2D.Scene/Composition/ComponentWorld2D.cs');
if (!components.includes('public readonly record struct ComponentEntity2D') || components.includes('public readonly record struct Entity2D') || components.includes('public readonly struct Entity2D')) { console.error('Stage 9.9 requires the low-level component entity to be named ComponentEntity2D, leaving Engine.Entity2D unambiguous.'); process.exit(1); }
requireTokens('tests/Avalonia2D.Tests/Stage99AssetsSerializationApiTests.cs', ['EngineSceneRoundTripsBuiltInsAndStableEntityIdentity', 'MissingRuntimeAssetBindingFailsBeforeReplaceChildren', 'PrefabInstancesReceiveFreshStableIdsAndVariantOverridesUseTemplateIds', 'HighLevelLoadPreservesRuntimeBindingsForSubsequentAuthoringAndSave', 'AppendSceneGeneratesFreshRuntimeStableIds', 'SerializedContentIdMustMatchRuntimeAssetBinding', 'PrefabCaptureDoesNotRequireUnrelatedBuiltInAssetBindings', 'StableIdentityAllocationIsLazyAndSubtreeDestroyRetiresIds', 'DependencyInvalidationForcesReimportWithoutInvalidatingExistingHandles', 'ContentDedupeDoesNotMergeAssetsWithDifferentDependencySets']);
console.log('Stage 9.9 assets/serialization/prefabs/editor/API validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
