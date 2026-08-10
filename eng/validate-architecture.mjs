import fs from 'node:fs';
import path from 'node:path';

const root = path.resolve(import.meta.dirname, '..');
const projects = [];

function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    if (['artifacts', 'bin', 'obj'].includes(entry.name)) continue;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walk(full);
    else if (entry.name.endsWith('.csproj')) projects.push(full);
  }
}

walk(root);
const byPath = new Map(projects.map(project => [path.resolve(project), project]));
const graph = new Map();
const errors = [];

for (const project of projects) {
  const text = fs.readFileSync(project, 'utf8');
  const refs = [...text.matchAll(/<ProjectReference\s+Include="([^"]+)"/g)]
    .map(match => path.resolve(path.dirname(project), match[1]));
  graph.set(path.resolve(project), refs);
  for (const reference of refs) {
    if (!byPath.has(reference)) {
      errors.push(`${path.relative(root, project)} has missing reference ${path.relative(root, reference)}`);
    }
  }
}

const visiting = new Set();
const visited = new Set();
function visit(project, stack = []) {
  if (visiting.has(project)) {
    errors.push(`cycle: ${[...stack, project].map(item => path.basename(item)).join(' -> ')}`);
    return;
  }
  if (visited.has(project)) return;
  visiting.add(project);
  for (const reference of graph.get(project) ?? []) visit(reference, [...stack, project]);
  visiting.delete(project);
  visited.add(project);
}
for (const project of graph.keys()) visit(project);

for (const project of projects) {
  const relative = path.relative(root, project).replaceAll('\\', '/');
  const references = (graph.get(path.resolve(project)) ?? []).map(reference => path.basename(reference));
  const text = fs.readFileSync(project, 'utf8');
  if (relative.includes('Avalonia2D.Core') && references.length) {
    errors.push('Avalonia2D.Core must not reference other engine projects');
  }
  if (relative.includes('Avalonia2D.Graphics') && references.some(reference => !reference.includes('Core'))) {
    errors.push('Avalonia2D.Graphics may only depend on Core');
  }
  if (relative.includes('Avalonia2D.Scene') && references.some(reference => !reference.includes('Core'))) {
    errors.push('Avalonia2D.Scene may only depend on Core');
  }
  if (relative.includes('Avalonia2D.Render2D') && references.some(reference => !reference.includes('Core') && !reference.includes('Graphics') && !reference.includes('Scene') && !reference.includes('Resources'))) {
    errors.push('Avalonia2D.Render2D may only depend on Core, Graphics, Scene and Resources');
  }
  if (relative.includes('Backends.OpenGL') && text.includes('net8.0-browser')) {
    errors.push('OpenGL backend must not target browser');
  }
  if (relative.includes('Backends.WebGL') && !text.includes('net8.0-browser')) {
    errors.push('WebGL backend must target browser only');
  }
}

if (errors.length) {
  console.error(errors.join('\n'));
  process.exit(1);
}
console.log(`Architecture validation passed (${projects.length} projects).`);
