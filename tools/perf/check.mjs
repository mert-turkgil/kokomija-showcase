// Judges a live Lighthouse report (tools/perf/lighthouse.mjs --out) and one product's data for Google (phase 9.7).
//
//   node tools/perf/check.mjs report.json --performance 90 --seo 95 [--product https://kokomija.com/pl/produkt/…]
//
// Fails when a page's mobile Performance or SEO is under its floor, or when the product's structured data lacks what Google
// needs for a product result (name, and an offer with price, currency and availability on every variant). A missing photo is
// reported but doesn't fail: it is the owner's to add. Writes a summary table to $GITHUB_STEP_SUMMARY when there is one.
import { readFileSync, appendFileSync } from 'node:fs';

const args = process.argv.slice(2);
const option = name => { const i = args.indexOf(name); return i >= 0 ? args[i + 1] : undefined; };
const { report } = JSON.parse(readFileSync(args[0], 'utf8'));
const floors = { perf: Number(option('--performance') ?? 90), seo: Number(option('--seo') ?? 95) };
const product = option('--product');

const failures = [], notes = [];
const lines = ['| Page | Performance | SEO | Accessibility | Largest paint | Blocking |', '|---|---|---|---|---|---|'];
for (const page of report) {
  lines.push(`| ${page.path} | ${page.perf} (${page.runs.join('/')}) | ${page.seo} | ${page.a11y} | ${page.timings['largest-contentful-paint']} | ${page.timings['total-blocking-time']} |`);
  if (page.perf < floors.perf) failures.push(`${page.path}: Performance ${page.perf}, under ${floors.perf}`);
  if (page.seo < floors.seo) failures.push(`${page.path}: SEO ${page.seo}, under ${floors.seo}`);
}

if (product) {
  const html = await (await fetch(product)).text();
  const blocks = [...html.matchAll(/<script type="application\/ld\+json">([\s\S]*?)<\/script>/g)].map(m => {
    try { return JSON.parse(m[1]); } catch { failures.push(`${product}: a structured-data block is not valid JSON`); return null; }
  }).filter(Boolean);
  const item = blocks.flatMap(b => b['@graph'] ?? [b]).find(b => b['@type'] === 'Product' || b['@type'] === 'ProductGroup');
  if (!item) {
    failures.push(`${product}: no Product or ProductGroup in its structured data`);
  } else {
    const products = item['@type'] === 'ProductGroup' ? (item.hasVariant ?? []) : [item];
    if (!item.name) failures.push(`${product}: the product has no name`);
    if (products.length === 0) failures.push(`${product}: the product group lists no variants`);
    for (const p of products) {
      const offers = [p.offers].flat().filter(Boolean);
      const complete = offers.some(o => o.price !== undefined && o.priceCurrency && o.availability);
      if (!complete) failures.push(`${product}: ${p.sku ?? p.name ?? 'a variant'} has no offer with price, currency and availability`);
    }
    if (!item.image && !products.some(p => p.image)) notes.push(`${product}: no photo in its data (Google shows a product result only with one; the shop has none to give yet)`);
    lines.push('', `Product data: ${item['@type']} with ${products.length} variant(s)${item.aggregateRating ? `, rated ${item.aggregateRating.ratingValue} by ${item.aggregateRating.reviewCount}` : ''}.`);
  }
}

if (notes.length) lines.push('', ...notes.map(n => `Note: ${n}`));
if (failures.length) lines.push('', '**Failed:**', ...failures.map(f => `- ${f}`));
const summary = lines.join('\n');
console.log(summary);
if (process.env.GITHUB_STEP_SUMMARY) appendFileSync(process.env.GITHUB_STEP_SUMMARY, summary + '\n');
process.exit(failures.length ? 1 : 0);
