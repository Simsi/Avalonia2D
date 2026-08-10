import fs from 'node:fs';
import path from 'node:path';

const source = process.argv[2];
if (!source) {
  console.error('Usage: node eng/evaluate-production-evidence.mjs <evidence-file-or-directory>');
  process.exit(2);
}
const absolute = path.resolve(source);
if (!fs.existsSync(absolute)) {
  console.error(`Evidence path does not exist: ${absolute}`);
  process.exit(2);
}
const files = [];
const collect = p => {
  const stat = fs.statSync(p);
  if (stat.isDirectory()) for (const name of fs.readdirSync(p)) collect(path.join(p, name));
  else if (stat.isFile() && p.toLowerCase().endsWith('.json')) files.push(p);
};
collect(absolute);

const runs = [];
for (const file of files) {
  let value;
  try { value = JSON.parse(fs.readFileSync(file, 'utf8')); }
  catch (error) { console.error(`Invalid JSON evidence ${file}: ${error.message}`); process.exit(1); }
  if (Array.isArray(value?.Runs)) runs.push(...value.Runs);
  else if (value && value.Workload !== undefined && value.TargetFramesPerSecond !== undefined) runs.push(value);
}
if (runs.length === 0) {
  console.error('No ProductionRunEvidence2D JSON records were found. Hardware acceptance cannot pass without measured evidence.');
  process.exit(1);
}

const rates = [60, 120, 144, 165, 240];
const workloads = [1,2,3,4,5,6,7,8];
const scenarios = [0,1,2,3,4,5,6];
const normalizeEnum = (value, names) => typeof value === 'number' ? value : names.indexOf(value);
const workloadNames = ['','Sprites10K','Sprites100K','Sprites1M','MassiveTilemap','Text','Physics','Lighting','Particles'];
const scenarioNames = ['SteadyState','Resize','ContextLossRestore','HotReload','VisibilitySuspendResume','LongSoak','InputStress'];

const MiB = 1024 * 1024;
const baselineProfiles = new Map([
  [1, { cpu:[2.0,3.0,5.0], gpu:[2.5,4.0,6.0], alloc:0, draws:48, commands:384, cpuBytes:192*MiB, gpuBytes:192*MiB }],
  [2, { cpu:[3.5,5.5,8.0], gpu:[4.5,7.0,10.0], alloc:0, draws:96, commands:768, cpuBytes:384*MiB, gpuBytes:384*MiB }],
  [3, { cpu:[6.5,9.0,13.0], gpu:[7.5,11.0,15.5], alloc:4096, draws:192, commands:1536, cpuBytes:768*MiB, gpuBytes:768*MiB }],
  [4, { cpu:[3.5,5.5,8.0], gpu:[4.0,6.5,9.0], alloc:1024, draws:128, commands:1024, cpuBytes:512*MiB, gpuBytes:512*MiB }],
  [5, { cpu:[4.0,6.0,9.0], gpu:[4.0,6.5,9.0], alloc:2048, draws:128, commands:1024, cpuBytes:384*MiB, gpuBytes:384*MiB }],
  [6, { cpu:[5.0,7.5,11.0], gpu:[Infinity,Infinity,Infinity], alloc:2048, draws:64, commands:1024, cpuBytes:512*MiB, gpuBytes:256*MiB }],
  [7, { cpu:[3.5,5.5,8.0], gpu:[5.0,8.0,12.0], alloc:1024, draws:128, commands:1024, cpuBytes:384*MiB, gpuBytes:512*MiB }],
  [8, { cpu:[3.0,5.0,7.5], gpu:[4.5,7.0,10.5], alloc:1024, draws:96, commands:768, cpuBytes:256*MiB, gpuBytes:512*MiB }]
]);
const finiteNumber = value => typeof value === 'number' && Number.isFinite(value);
const asFiniteNumber = value => {
  const number = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(number) ? number : NaN;
};
const validateSteadyBudget = (run, workload, rate, label) => {
  const profile = baselineProfiles.get(workload);
  const frames = run?.Observation?.Frames ?? {};
  const pacing = run?.Observation?.FramePacing ?? {};
  const scale = 60 / rate;
  const cpuLimits = profile.cpu.map(x => x * scale);
  const gpuLimits = profile.gpu.map(x => Number.isFinite(x) ? x * scale : Infinity);
  const cpu = [asFiniteNumber(frames.CpuP50Milliseconds), asFiniteNumber(frames.CpuP95Milliseconds), asFiniteNumber(frames.CpuP99Milliseconds)];
  for (let i=0;i<3;i++) if (!Number.isFinite(cpu[i]) || cpu[i] > cpuLimits[i]) failures.push(`cpu-budget:${label}:p${[50,95,99][i]}=${cpu[i]}/${cpuLimits[i]}`);
  const gpu = [asFiniteNumber(frames.GpuP50Milliseconds), asFiniteNumber(frames.GpuP95Milliseconds), asFiniteNumber(frames.GpuP99Milliseconds)];
  for (let i=0;i<3;i++) if (Number.isFinite(gpuLimits[i]) && (!Number.isFinite(gpu[i]) || gpu[i] > gpuLimits[i])) failures.push(`gpu-budget:${label}:p${[50,95,99][i]}=${gpu[i]}/${gpuLimits[i]}`);
  if (Number(frames.ManagedAllocatedBytesAverage) > profile.alloc || !Number.isFinite(Number(frames.ManagedAllocatedBytesAverage))) failures.push(`allocation-budget:${label}`);
  if (Number(frames.DrawCallsAverage) > profile.draws || !Number.isFinite(Number(frames.DrawCallsAverage))) failures.push(`draw-budget:${label}`);
  if (Number(frames.CommandsAverage) > profile.commands || !Number.isFinite(Number(frames.CommandsAverage))) failures.push(`command-budget:${label}`);
  if (Number(run?.Observation?.CpuResidentBytes) < 0 || Number(run?.Observation?.CpuResidentBytes) > profile.cpuBytes) failures.push(`cpu-residency-budget:${label}`);
  if (Number(run?.Observation?.LogicalGpuBytes) < 0 || Number(run?.Observation?.LogicalGpuBytes) > profile.gpuBytes) failures.push(`gpu-residency-budget:${label}`);
  const requested = Number(pacing.RequestedFrames);
  const skipped = Number(pacing.SkippedDeadlines);
  const ratio = requested > 0 ? skipped / requested : Infinity;
  if (!Number.isFinite(ratio) || ratio > 0.005) failures.push(`skipped-deadline-budget:${label}`);
  const maxLateness = Math.min(8, (1000/rate)*0.5);
  const lateness = asFiniteNumber(pacing.MaximumLatenessMilliseconds);
  if (!Number.isFinite(lateness) || lateness < 0 || lateness > maxLateness) failures.push(`lateness-budget:${label}:${lateness}/${maxLateness}`);
  const maxJitter = Math.min(8, (1000/rate)*0.5);
  const avgJitter = asFiniteNumber(pacing.AveragePresentationJitterMilliseconds);
  const jitter = asFiniteNumber(pacing.MaximumPresentationJitterMilliseconds);
  if (!Number.isFinite(avgJitter) || avgJitter < 0 || !Number.isFinite(jitter) || jitter < 0 || jitter > maxJitter) failures.push(`presentation-jitter-budget:${label}:${jitter}/${maxJitter}`);
};

const groups = new Map();
let hasDesktopOpenGl = false;
let hasBrowserWebGl = false;
const failures = [];

for (const run of runs) {
  const workload = normalizeEnum(run.Workload, workloadNames);
  const scenario = normalizeEnum(run.Scenario, scenarioNames);
  const rate = Number(run.TargetFramesPerSecond);
  const platform = String(run.Platform ?? '');
  const backend = String(run.Backend ?? '');
  const device = String(run.Device ?? '');
  if (!workloads.includes(workload) || !scenarios.includes(scenario) || !rates.includes(rate)) {
    failures.push(`invalid-enum-or-rate:${platform}|${backend}|${device}`);
    continue;
  }
  const label = `${platform}|${backend}|${device}:${workloadNames[workload]}@${rate}Hz/${scenarioNames[scenario]}`;
  if (run.Passed !== true) failures.push(`failed-run:${label}`);
  if (!Number.isInteger(run.CapturedFrames) || run.CapturedFrames < 60) failures.push(`insufficient-frames:${label}`);
  if (Number(run?.Observation?.Frames?.SampleCount) !== Number(run.CapturedFrames)) failures.push(`sample-count-mismatch:${label}`);
  if (scenario === 0) validateSteadyBudget(run, workload, rate, label);
  if (scenario === 0 && workload !== 6 && Number(run?.Observation?.Frames?.GpuSampleCount) !== Number(run.CapturedFrames))
    failures.push(`incomplete-gpu-timing:${platform}|${backend}|${device}:${workloadNames[workload]}@${rate}Hz`);
  const lifecycleEvents = Number(run.LifecycleEventCount ?? 0);
  if (scenario === 1 && lifecycleEvents <= 0)
    failures.push(`unproven-resize:${platform}|${backend}|${device}`);
  if (scenario === 2 && (lifecycleEvents <= 0 || !run.RequiredRecoveryObserved || Number(run?.Pipeline?.ContextGenerationChanges) <= 0))
    failures.push(`unproven-context-recovery:${platform}|${backend}|${device}`);
  if (scenario === 3 && lifecycleEvents <= 0)
    failures.push(`unproven-hot-reload:${platform}|${backend}|${device}`);
  if (scenario === 4 && lifecycleEvents < 2)
    failures.push(`unproven-visibility-cycle:${platform}|${backend}|${device}`);
  if (scenario === 5 && Number(run.CapturedFrames) < 36000)
    failures.push(`insufficient-long-soak:${platform}|${backend}|${device}`);
  if (scenario === 6 && lifecycleEvents < 100)
    failures.push(`insufficient-input-stress:${platform}|${backend}|${device}:${lifecycleEvents}`);
  const isBrowser = /browser/i.test(platform);
  const isWebGl = /webgl/i.test(backend);
  const isOpenGl = /opengl/i.test(backend);
  if (isBrowser && isWebGl) {
    hasBrowserWebGl = true;
    if (scenario === 0 && (Number(run?.Pipeline?.TransportBytesTotal) <= 0 || Number(run?.Pipeline?.MaximumTransportBytesPerFrame) <= 0 ||
        !Number.isFinite(Number(run?.Pipeline?.TransportBuildMillisecondsAverage)) || Number(run?.Pipeline?.TransportBuildMillisecondsAverage) < 0 ||
        !Number.isFinite(Number(run?.Pipeline?.TransportExecuteMillisecondsAverage)) || Number(run?.Pipeline?.TransportExecuteMillisecondsAverage) < 0))
      failures.push(`missing-webgl-transport-evidence:${label}`);
  }
  if (!isBrowser && isOpenGl) hasDesktopOpenGl = true;
  const key = `${platform}|${backend}|${device}`;
  if (!groups.has(key)) groups.set(key, []);
  groups.get(key).push({ run, workload, scenario, rate });
}

if (!hasDesktopOpenGl) failures.push('required-target:Desktop/OpenGL');
if (!hasBrowserWebGl) failures.push('required-target:Browser/WebGL2');
for (const [key, targetRuns] of groups) {
  for (const workload of workloads) for (const rate of rates) {
    if (!targetRuns.some(x => x.workload === workload && x.scenario === 0 && x.rate === rate))
      failures.push(`missing:${key}:${workloadNames[workload]}@${rate}Hz/SteadyState`);
  }
  for (const scenario of scenarios.slice(1)) {
    if (!targetRuns.some(x => x.scenario === scenario && x.rate === 60))
      failures.push(`missing:${key}:AnyWorkload@60Hz/${scenarioNames[scenario]}`);
  }
}

if (failures.length) {
  console.error(`Production hardware acceptance FAILED (${failures.length} issue(s), ${runs.length} run(s), ${groups.size} target(s)).`);
  for (const failure of failures.slice(0, 200)) console.error(`  ${failure}`);
  if (failures.length > 200) console.error(`  ... ${failures.length - 200} more`);
  process.exit(1);
}
console.log(`Production hardware acceptance PASSED (${runs.length} measured run(s), ${groups.size} complete target(s)).`);
