const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');

if (process.argv.length !== 4) {
  console.error('Usage: node render.cjs <stacks.json> <output.html>');
  process.exit(1);
}

const [input, output] = process.argv.slice(2);
const { frames, paths, empty, total, lost } = JSON.parse(fs.readFileSync(input, 'utf8'));
assert.ok(Number.isSafeInteger(empty) && empty >= 0, 'Invalid stackless sample count');
assert.equal(paths.reduce((sum, p) => sum + p.n, empty), total, 'Sample count mismatch');

const root = frames.findIndex(([mod, fn]) =>
  mod === 'PowerToys.Settings' && fn.split('(', 1)[0] === 'Microsoft.PowerToys.Settings.UI.App.OnLaunched');
const threads = new Set();
const frameIds = new Map();
const names = [];
const groups = new Map();
let selected = 0;
for (const { tid, n, ids } of paths) {
  assert.ok(Number.isSafeInteger(n) && n > 0, 'Invalid stack weight');
  assert.ok(ids.every(i => Number.isInteger(i) && i >= 0 && i < frames.length), 'Invalid frame index');
  const start = ids.indexOf(root);
  if (start < 0) continue;

  threads.add(tid);
  selected += n;
  // Keep only the launch subtree. Different callers and threads can yield the same suffix.
  const stack = ids.slice(start).map(i => {
    if (!frameIds.has(i)) {
      const [mod, fn] = frames[i];
      assert.doesNotMatch(mod + fn, /[\\/@]/, 'Unexpected path or address in a frame name');
      frameIds.set(i, names.length);
      names.push([mod, fn]);
    }
    return frameIds.get(i);
  });
  const key = stack.join(',');
  if (!groups.has(key)) groups.set(key, [0, stack]);
  groups.get(key)[0] += n;
}
if (!selected) {
  console.error('No PowerToys Settings App.OnLaunched samples. Use a startup trace with managed method names.');
  process.exit(2);
}

const rows = [...groups.values()];
assert.equal(rows.reduce((sum, [n]) => sum + n, 0), selected);
const data = JSON.stringify({ lost, threads: threads.size, names, rows }).replaceAll('<', '\\u003c');
const template = fs.readFileSync(path.join(__dirname, 'template.html'), 'utf8');
const html = template.replace('/*__DATA__*/', () => data);
fs.writeFileSync(output, html, { flag: 'wx' });
console.log({ selected, total, threads: threads.size, paths: rows.length, frames: names.length, lost });
