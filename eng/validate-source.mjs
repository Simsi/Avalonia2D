import fs from 'node:fs';
import path from 'node:path';

const root = path.resolve(import.meta.dirname, '..');
const ignored = new Set(['artifacts', 'bin', 'obj', '.git']);
const files = [];

function walk(dir) {
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    if (ignored.has(entry.name)) continue;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) walk(full);
    else files.push(full);
  }
}

function validateLexicalStructure(text, relative, errors) {
  let state = 'code';
  let escaped = false;
  let rawQuoteCount = 0;
  const stack = [];
  for (let index = 0; index < text.length; index++) {
    const char = text[index];
    const next = text[index + 1] ?? '';
    if (state === 'code') {
      if (char === '/' && next === '/') { state = 'line-comment'; index++; }
      else if (char === '/' && next === '*') { state = 'block-comment'; index++; }
      else if (char === '@' && next === '"') { state = 'verbatim-string'; index++; }
      else if (char === '"') {
        let quoteCount = 1;
        while (text[index + quoteCount] === '"') quoteCount++;
        if (quoteCount >= 3) { state = 'raw-string'; rawQuoteCount = quoteCount; index += quoteCount - 1; }
        else { state = 'string'; escaped = false; }
      }
      else if (char === "'") { state = 'char'; escaped = false; }
      else if (char === '{' || char === '(' || char === '[') stack.push({ char, index });
      else if (char === '}' || char === ')' || char === ']') {
        const expected = char === '}' ? '{' : char === ')' ? '(' : '[';
        const open = stack.pop();
        if (!open || open.char !== expected) errors.push(`${relative} has mismatched '${char}' at offset ${index}`);
      }
    } else if (state === 'line-comment') {
      if (char === '\n') state = 'code';
    } else if (state === 'block-comment') {
      if (char === '*' && next === '/') { state = 'code'; index++; }
    } else if (state === 'string' || state === 'char') {
      if (char === '\n') { errors.push(`${relative} contains a newline in a regular literal`); state = 'code'; }
      else if (escaped) escaped = false;
      else if (char === '\\') escaped = true;
      else if ((state === 'string' && char === '"') || (state === 'char' && char === "'")) state = 'code';
    } else if (state === 'verbatim-string') {
      if (char === '"' && next === '"') index++;
      else if (char === '"') state = 'code';
    } else if (state === 'raw-string' && char === '"') {
      let quoteCount = 1;
      while (text[index + quoteCount] === '"') quoteCount++;
      if (quoteCount >= rawQuoteCount) { state = 'code'; index += rawQuoteCount - 1; }
    }
  }
  if (state === 'block-comment' || state === 'string' || state === 'char' || state === 'verbatim-string' || state === 'raw-string')
    errors.push(`${relative} ends inside ${state}`);
  if (stack.length) errors.push(`${relative} has ${stack.length} unclosed delimiters`);
}

walk(root);
const errors = [];
const csharpFiles = files.filter(file => file.endsWith('.cs'));
for (const file of csharpFiles) {
  const text = fs.readFileSync(file, 'utf8');
  const relative = path.relative(root, file);
  if (/ThreeDEngine|Avalonia3D/.test(text)) errors.push(`${relative} references the 3D engine`);
  if (/\bTODO\b|NotImplementedException/.test(text)) errors.push(`${relative} contains unfinished runtime code`);
  if (/RenderTargetBitmap|DrawingContext\.Draw/.test(text)) errors.push(`${relative} introduces a CPU rendering path`);
  if (/ExecuteBackendStage|RenderClear\s*\(/.test(text)) errors.push(`${relative} bypasses the Stage 2 raster-RHI`);
  validateLexicalStructure(text, relative, errors);
}

if (errors.length) {
  console.error(errors.join('\n'));
  process.exit(1);
}
console.log(`C# source validation passed (${csharpFiles.length} files).`);
