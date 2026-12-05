// Lighthouse on the shop's main pages, the way PageSpeed Insights measures them (mobile, simulated slow 4G, 4× slower CPU).
//
//   node tools/perf/lighthouse.mjs https://kokomija.com [--runs 3] [--desktop] [--out report.json] [/path ...]
//
// Each page runs --runs times and the median run is reported: scores, the main timings and the audits that cost most.
// Needs the `lighthouse` package (tools/perf/package.json; locally LIGHTHOUSE_HOME may point at another install) and
// Chrome or Edge (CHROME_PATH). Used by phase 9 to measure every stage before and after, and by .github/workflows/perf.yml.
import { createRequire } from 'node:module';
import { writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';

const args = process.argv.slice(2);
const base = (args.find(a => /^https?:\/\//.test(a)) || 'https://kokomija.com').replace(/\/$/, '');
const option = name => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : undefined; };
const runs = Number(option('--runs') || 3);
const desktop = args.includes('--desktop');
const out = option('--out');
const named = args.filter((a, i) => a.startsWith('/') && !['--runs', '--out'].includes(args[i - 1]));
const paths = named.length ? named : ['/', '/pl/strona-glowna', '/pl/kategoria/damskie', '/pl/produkt/majtki-damskie-bawelniane-wysokie-3-pak', '/pl/blog'];

const home = process.env.LIGHTHOUSE_HOME;
const req = createRequire(home ? join(home, 'package.json') : import.meta.url);
const load = name => import(pathToFileURL(req.resolve(name)).href);
const { default: lighthouse } = await load('lighthouse');
const chromeLauncher = await load('chrome-launcher');

const metrics = ['first-contentful-paint', 'largest-contentful-paint', 'total-blocking-time', 'cumulative-layout-shift', 'speed-index'];
const median = list => [...list].sort((a, b) => a.perf - b.perf)[Math.floor(list.length / 2)];

const chrome = await chromeLauncher.launch({ chromePath: process.env.CHROME_PATH, chromeFlags: ['--headless=new', '--no-first-run'] });
const report = [];
try {
  for (const path of paths) {
    const done = [];
    for (let i = 0; i < runs; i++) {
      const config = { extends: 'lighthouse:default', settings: desktop ? { formFactor: 'desktop', screenEmulation: { mobile: false, width: 1350, height: 940, deviceScaleFactor: 1, disabled: false }, throttling: { rttMs: 40, throughputKbps: 10240, cpuSlowdownMultiplier: 1 } } : {} };
      const result = await lighthouse(base + path, { port: chrome.port, output: 'json', logLevel: 'error', onlyCategories: ['performance', 'accessibility', 'best-practices', 'seo'] }, config);
      const lhr = result.lhr;
      const audits = lhr.audits;
      done.push({
        perf: Math.round((lhr.categories.performance.score ?? 0) * 100),
        a11y: Math.round((lhr.categories.accessibility.score ?? 0) * 100),
        practices: Math.round((lhr.categories['best-practices'].score ?? 0) * 100),
        seo: Math.round((lhr.categories.seo.score ?? 0) * 100),
        timings: Object.fromEntries(metrics.map(m => [m, audits[m]?.displayValue])),
        lcpElement: audits['largest-contentful-paint-element']?.details?.items?.[0]?.items?.[0]?.node?.snippet,
        costly: Object.values(audits)
          .filter(a => a.score !== null && a.score < 0.9 && a.scoreDisplayMode !== 'informative' && a.scoreDisplayMode !== 'notApplicable')
          .map(a => ({ id: a.id, title: a.title, value: a.displayValue, savingsMs: a.metricSavings?.LCP ?? a.metricSavings?.FCP ?? a.metricSavings?.TBT ?? 0 }))
          .sort((a, b) => b.savingsMs - a.savingsMs)
          .slice(0, 12),
        bytes: audits['total-byte-weight']?.numericValue
      });
    }
    const m = median(done);
    report.push({ path, runs: done.map(d => d.perf), ...m });
    console.log(`\n${path}  perf ${m.perf} (runs ${done.map(d => d.perf).join('/')})  a11y ${m.a11y}  practices ${m.practices}  seo ${m.seo}  ${Math.round((m.bytes ?? 0) / 1024)} KB`);
    console.log('  ' + Object.entries(m.timings).map(([k, v]) => `${k.replace(/-/g, ' ')}: ${v}`).join(' | '));
    if (m.lcpElement) console.log('  LCP element: ' + m.lcpElement.slice(0, 140));
    for (const a of m.costly) console.log(`  - ${a.title}${a.value ? ' (' + a.value + ')' : ''}`);
  }
} finally {
  await chrome.kill();
}
if (out) writeFileSync(out, JSON.stringify({ base, desktop, at: new Date().toISOString(), report }, null, 1));
