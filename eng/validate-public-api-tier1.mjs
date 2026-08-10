import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { capturePublicTypes } from './public-api-snapshot.mjs';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const contractPath = path.join(root, 'eng', 'public-api-tier1-1.0.txt');
if (!fs.existsSync(contractPath)) {
  console.error('Tier-1 Public API contract is missing: eng/public-api-tier1-1.0.txt');
  process.exit(1);
}
const expected = fs.readFileSync(contractPath, 'utf8').split(/\r?\n/).filter(Boolean);
const duplicates = expected.filter((value, index) => expected.indexOf(value) !== index);
if (duplicates.length) {
  console.error(`Tier-1 contract contains duplicate identities:\n  ${[...new Set(duplicates)].join('\n  ')}`);
  process.exit(1);
}
const actual = new Set(capturePublicTypes());
const removed = expected.filter(value => !actual.has(value));
if (removed.length) {
  console.error('Stable Tier-1 1.0 API identities were removed or made non-public.');
  console.error(`Missing:\n  ${removed.join('\n  ')}`);
  process.exit(1);
}
for (const identity of expected) {
  if (identity.includes('.Rhi.')) {
    console.error(`Low-level RHI identity must not enter the Tier-1 contract: ${identity}`);
    process.exit(1);
  }
  if (identity.includes('.Rendering.EngineRenderer2D') || identity.includes('.Rendering.RenderFeature')) {
    console.error(`Advanced renderer identity must not enter the Tier-1 contract: ${identity}`);
    process.exit(1);
  }
}
console.log(`Tier-1 Public API 1.0 contract passed (${expected.length} stable top-level identities).`);
