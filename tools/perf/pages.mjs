// The pages the live check measures, read from the shop's own sitemap (phase 9.7): the Polish home page, the first category (the
// sitemap lists them in menu order), the newest product and the newest article (the blog's page while there is none). So the
// check follows the shop as products and articles are added, with no list to keep.
//
//   node tools/perf/pages.mjs https://kokomija.com     → prints "paths=/pl/strona-glowna /pl/kategoria/… …" and "product=/pl/produkt/…"
//
// In a workflow, append the output to $GITHUB_OUTPUT. No packages needed (Node 22's fetch).
const origin = (process.argv[2] || 'https://kokomija.com').replace(/\/$/, '');
const response = await fetch(origin + '/sitemap.xml');
if (!response.ok) {
  console.error(`sitemap.xml answered ${response.status}`);
  process.exit(1);
}
const xml = await response.text();

const entries = [...xml.matchAll(/<url>([\s\S]*?)<\/url>/g)].map(([, body]) => ({
  path: new URL(body.match(/<loc>([^<]+)<\/loc>/)?.[1] ?? origin).pathname,
  modified: Date.parse(body.match(/<lastmod>([^<]+)<\/lastmod>/)?.[1] ?? '') || 0,
}));
const newest = prefix => entries
  .filter(e => e.path.startsWith(prefix) && e.path.length > prefix.length)
  .sort((a, b) => b.modified - a.modified)[0]?.path;

const first = prefix => entries.find(e => e.path.startsWith(prefix) && e.path.length > prefix.length)?.path;

const product = newest('/pl/produkt/');
const pages = ['/pl/strona-glowna', first('/pl/kategoria/'), product, newest('/pl/blog/') ?? '/pl/blog'].filter(Boolean);
console.log(`paths=${pages.join(' ')}`);
console.log(`product=${product ?? ''}`);
