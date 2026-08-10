import fs from 'node:fs';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
function run(script) {
  const r = spawnSync(process.execPath, [path.join(root, 'eng', script)], { cwd: root, stdio: 'inherit' });
  if (r.status !== 0) process.exit(r.status ?? 1);
}
run('validate-stage99.mjs');
run('validate-public-api.mjs');
const read = p => fs.readFileSync(path.join(root, p), 'utf8');
const need = (file, tokens) => { const text=read(file); for(const token of tokens) if(!text.includes(token)){ console.error(`${file} is missing Stage 9.10 contract token: ${token}`); process.exit(1); } };
const props = read('Directory.Build.props');
const stage10Successor = /<Avalonia2DEngineVersion>0\.1\.0-alpha\.(?:10|11)\.(?:[1-9][0-9]*)(?:\.\d+)?<\/Avalonia2DEngineVersion>/.test(props);
if (!props.includes('<Avalonia2DEngineVersion>0.1.0-alpha.9.10</Avalonia2DEngineVersion>') && !stage10Successor) { console.error('Stage 9.10 requires the 0.1.0-alpha.9.10 identity or a Stage 10.x successor.'); process.exit(1); }
if (!read('global.json').includes('8.0.100')) { console.error('Stage 9.10 must keep .NET SDK 8.0.100 pinned.'); process.exit(1); }
for (const line of read('Directory.Packages.props').split(/\r?\n/).filter(x => x.includes('Avalonia'))) if (!line.includes('11.2.5')) { console.error('Stage 9.10 must keep every Avalonia package at 11.2.5.'); process.exit(1); }
need('src/Avalonia2D.Core/Diagnostics/Profiling/ProductionReadiness2D.cs', ['Sprites10K', 'Sprites100K', 'Sprites1M', 'MassiveTilemap', 'MaximumLogicalGpuBytes', 'MaximumSkippedDeadlineRatio', 'ProductionReadinessReport2D', 'AllowNamedFloatingPointLiterals']);
need('src/Avalonia2D.Core/Diagnostics/Profiling/FrameProfiler2D.cs', ['GpuSampleCount', 'gpuAvailable']);
need('src/Avalonia2D.Avalonia/Scheduling/RenderSurfaceScheduler2D.cs', ['SkippedDeadlines', 'previous target', 'TargetFramesPerSecond']);
need('src/Avalonia2D.Avalonia/Controls/GpuSurfaceControl2D.cs', ['FramePacingStatistics']);
need('tests/Avalonia2D.Tests/Stage910ProductionRcTests.cs', ['InlineData(60d)', 'InlineData(120d)', 'InlineData(144d)', 'InlineData(165d)', 'InlineData(240d)', 'ProductionGpuWorkloadCannotPassWithoutGpuTimerSamples', 'ProductionReadinessReportIsMachineReadableAndDoesNotHideFailures', 'ProductionReadinessReportSerializesUnavailableGpuSamples']);
const workflow = read('.github/workflows/validate.yml');
if (!workflow.includes('validate-stage910.mjs') && !workflow.includes('validate-control-debug.mjs') && !workflow.includes('validate-stage101102.mjs') && !workflow.includes('validate-stage103104.mjs') && !workflow.includes('validate-stage105106.mjs') && !workflow.includes('validate-stage107108.mjs') && !workflow.includes('validate-stage109110.mjs') && !workflow.includes('validate-stage111112.mjs') && !workflow.includes('validate-stage113114.mjs') && !workflow.includes('validate-stage115116.mjs') && !workflow.includes('validate-stage117118.mjs')) { console.error('CI must run the Stage 9.10 validator or its control-debug successor.'); process.exit(1); }
if (!workflow.includes('stage910-') && !workflow.includes('stage101102-') && !workflow.includes('stage103104-') && !workflow.includes('stage105106-') && !workflow.includes('stage107108-') && !workflow.includes('stage109110-') && !workflow.includes('stage111112-') && !workflow.includes('stage113114-') && !workflow.includes('stage117118-')) { console.error('.github/workflows/validate.yml is missing a Stage 9.10-or-successor TRX token.'); process.exit(1); }
if (!workflow.includes('Build browser demo')) { console.error('.github/workflows/validate.yml is missing Stage 9.10 browser-build coverage.'); process.exit(1); }
for (const file of ['Docs/ASSETS_SERIALIZATION_PREFABS_API_9_9.md','Docs/PRODUCTION_HARDENING_9_10.md','Docs/PUBLIC_API_1_0.md','VALIDATION.md','HANDOFF.md','CHANGELOG.md']) if (!fs.existsSync(path.join(root,file))) { console.error(`Stage 9.10 release documentation is missing: ${file}`); process.exit(1); }
const sourceFiles=[];
function walk(d){for(const e of fs.readdirSync(d,{withFileTypes:true})){const f=path.join(d,e.name);if(e.isDirectory())walk(f);else if(e.isFile()&&e.name.endsWith('.cs'))sourceFiles.push(f);}}
walk(path.join(root,'src'));
for(const file of sourceFiles){const text=fs.readFileSync(file,'utf8');if(/\b(?:SoftwareRenderer2D|CpuRenderer2D|CpuRasterizer2D)\b/.test(text)){console.error(`Forbidden software-rendering fallback type detected: ${path.relative(root,file)}`);process.exit(1);}}
console.log('Stage 9.10 production-hardening / 1.0 RC-readiness validation passed (.NET 8 SDK 8.0.100, Avalonia 11.2.5 pinned).');
