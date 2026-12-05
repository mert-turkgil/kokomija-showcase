// Checks the size limits in tools/perf/budgets.json against the built files (phase 9.7). No packages needed.
//
//   node tools/perf/budgets.mjs            (from the repository root, after the build has compiled the styles)
//
// A file matched by several limits takes the most specific one (a full name before a "*" pattern). Exits 1 when a file is over
// its limit or a limit matches no file (a renamed file would otherwise lose its limit without anyone noticing).
import { readFileSync, readdirSync, statSync, existsSync } from 'node:fs';
import { dirname, join, basename } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..');
const { limits } = JSON.parse(readFileSync(join(root, 'tools', 'perf', 'budgets.json'), 'utf8'));

const pattern = files => new RegExp('^' + basename(files).replace(/[.+^${}()|[\]\\]/g, '\\$&').replace(/\*/g, '[^/]*') + '$');
const matches = files => {
  const folder = join(root, dirname(files));
  if (!existsSync(folder)) return [];
  const test = pattern(files);
  return readdirSync(folder).filter(name => test.test(name)).map(name => join(dirname(files), name).replace(/\\/g, '/'));
};

// Each file gets the limit of the most specific rule that matches it (fewest "*")
const byFile = new Map();
const failures = [];
for (const limit of limits) {
  const found = matches(limit.files);
  if (found.length === 0) failures.push(`${limit.files}: no file matches this limit (renamed or not built?)`);
  for (const file of found) {
    const current = byFile.get(file);
    const stars = s => (s.match(/\*/g) || []).length;
    if (!current || stars(limit.files) < stars(current.files)) byFile.set(file, limit);
  }
}

const rows = [...byFile.entries()].sort().map(([file, limit]) => {
  const kib = statSync(join(root, file)).size / 1024;
  const over = kib > limit.kib;
  if (over) failures.push(`${file}: ${kib.toFixed(1)} KiB, over its ${limit.kib} KiB limit. ${limit.why}`);
  return `${over ? 'OVER' : 'ok  '}  ${kib.toFixed(1).padStart(6)} / ${String(limit.kib).padStart(3)} KiB  ${file}`;
});
console.log(rows.join('\n'));

if (failures.length) {
  console.error('\nSize limits (tools/perf/budgets.json):\n- ' + failures.join('\n- '));
  console.error('Make the file smaller, move a page\'s part into that page\'s own file, or raise the limit on purpose with the reason.');
  process.exit(1);
}
console.log(`\nAll ${rows.length} files within their limits.`);
