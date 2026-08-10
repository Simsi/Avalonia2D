import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const src = path.join(root, 'src');

function files(dir) {
  const result = [];
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) result.push(...files(full));
    else if (entry.isFile() && entry.name.endsWith('.cs')) result.push(full);
  }
  return result;
}

function namespaceOf(text) {
  const fileScoped = text.match(/^namespace\s+([^;\r\n]+)\s*;/m);
  if (fileScoped) return fileScoped[1].trim();
  const block = text.match(/^namespace\s+([^\s{]+)\s*\{/m);
  return block ? block[1].trim() : '';
}

export function capturePublicTypes() {
  const values = [];
  for (const projectEntry of fs.readdirSync(src, { withFileTypes: true })) {
    if (!projectEntry.isDirectory()) continue;
    const project = projectEntry.name;
    for (const file of files(path.join(src, project))) {
      const text = fs.readFileSync(file, 'utf8');
      const ns = namespaceOf(text);
      const lines = text.split(/\r?\n/);
      for (const line of lines) {
        // Top-level declarations in this codebase are intentionally unindented. This avoids mistaking
        // nested implementation details for package-level API identities.
        if (!line.startsWith('public ')) continue;
        let match = line.match(/^public\s+(?:(?:sealed|readonly|abstract|static|partial)\s+)*(?:class|struct|interface|enum)\s+([A-Za-z_][A-Za-z0-9_]*)/);
        if (!match) match = line.match(/^public\s+(?:(?:sealed|readonly|abstract|static|partial)\s+)*record(?:\s+(?:class|struct))?\s+([A-Za-z_][A-Za-z0-9_]*)/);
        if (!match) match = line.match(/^public\s+delegate\s+[^\s(]+\s+([A-Za-z_][A-Za-z0-9_]*)\s*\(/);
        if (!match) continue;
        values.push(`${project}|${ns ? `${ns}.` : ''}${match[1]}`);
      }
    }
  }
  return [...new Set(values)].sort((a, b) => a.localeCompare(b));
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url))
  process.stdout.write(capturePublicTypes().join('\n') + '\n');
