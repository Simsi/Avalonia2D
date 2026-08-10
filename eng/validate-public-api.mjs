import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { spawnSync } from 'node:child_process';
import { capturePublicTypes } from './public-api-snapshot.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const snapshotPath = path.join(root, 'eng', 'public-api-types-1.0-rc.txt');
if (!fs.existsSync(snapshotPath)) {
  console.error('All-public API inventory is missing: eng/public-api-types-1.0-rc.txt');
  process.exit(1);
}
const expected = fs.readFileSync(snapshotPath, 'utf8').split(/\r?\n/).filter(Boolean);
const actual = capturePublicTypes();
const expectedSet = new Set(expected);
const actualSet = new Set(actual);
const added = actual.filter(x => !expectedSet.has(x));
const removed = expected.filter(x => !actualSet.has(x));
if (added.length || removed.length) {
  console.error('Top-level public inventory changed. Stage 10.9+ intentional changes require regenerating the inventory and documenting API tier impact.');
  if (added.length) console.error(`Added:\n  ${added.join('\n  ')}`);
  if (removed.length) console.error(`Removed:\n  ${removed.join('\n  ')}`);
  process.exit(1);
}
const tier = spawnSync(process.execPath, [path.join(root, 'eng', 'validate-public-api-tier1.mjs')], { cwd: root, stdio: 'inherit' });
if (tier.status !== 0) process.exit(tier.status ?? 1);
console.log(`All-public API inventory passed (${actual.length} top-level public types; compatibility freeze is Tier-1 only).`);
