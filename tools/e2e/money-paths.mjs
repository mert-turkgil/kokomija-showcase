// The money paths in a real browser against a running shop (CI: .github/workflows/e2e.yml, a fresh database; by hand: any local
// app): a guest puts an item in the cart, signs in, the cart is merged and priced, a wrong code is refused, and "Go to checkout"
// opens Stripe's page. That Checkout Session is then read back from Stripe's API (sandbox key only): it must charge exactly what
// the cart showed, in złoty, with the lines the order will be built from, and it is expired again. Stripe's own page is not driven:
// it is protected against bots, and what happens after payment (the order, refunds, returns) is covered by the in-process tests.
//
//   E2E_BASE=http://localhost:5091 E2E_EMAIL=… E2E_PASSWORD=… STRIPE_SECRET_KEY=sk_test_… [CHROME_PATH=… | BROWSER_URL=…] node money-paths.mjs
import puppeteer from 'puppeteer-core';
import { mkdirSync } from 'node:fs';
mkdirSync(process.env.E2E_SHOTS || 'e2e-artifacts', { recursive: true });

const BASE = (process.env.E2E_BASE || 'http://localhost:5091').replace(/\/$/, '');
const { E2E_EMAIL: EMAIL, E2E_PASSWORD: PASSWORD, STRIPE_SECRET_KEY: KEY } = process.env;
const SHOTS = process.env.E2E_SHOTS || 'e2e-artifacts';
if (!EMAIL || !PASSWORD || !KEY) throw new Error('E2E_EMAIL, E2E_PASSWORD and STRIPE_SECRET_KEY are needed');
if (!/^(sk|rk)_test_/.test(KEY)) throw new Error('Only a Stripe test key may be used');

const wait = ms => new Promise(r => setTimeout(r, ms));
const results = [];
function check(name, ok, detail = '') {
    results.push({ name, ok });
    console.log(`${ok ? 'PASS' : 'FAIL'}  ${name}${detail ? '  (' + detail + ')' : ''}`);
}
// "33,39 zł" → 3339 grosze
const grosze = text => Math.round(Number(String(text).replace(/[^\d,.-]/g, '').replace(/\.(?=\d{3})/g, '').replace(',', '.')) * 100);

async function stripe(path, method = 'GET') {
    const response = await fetch('https://api.stripe.com/v1/' + path, { method, headers: { Authorization: 'Bearer ' + KEY } });
    const body = await response.json();
    if (!response.ok) throw new Error(`Stripe ${response.status}: ${body.error?.message}`);
    return body;
}

const browser = process.env.BROWSER_URL
    ? await puppeteer.connect({ browserURL: process.env.BROWSER_URL, defaultViewport: null })
    : await puppeteer.launch({ executablePath: process.env.CHROME_PATH || '/usr/bin/google-chrome', args: ['--no-sandbox', '--lang=pl-PL'] });
const context = await browser.createBrowserContext();
const page = await context.newPage();
await page.setViewport({ width: 1280, height: 900 });
await page.setExtraHTTPHeaders({ 'Accept-Language': 'pl-PL,pl;q=0.9' });
const errors = [];
// A view transition the browser cuts short when pages follow each other fast is not the page's error
page.on('pageerror', e => { if (!/ViewTransition|Transition was aborted/.test(e.message)) errors.push(String(e.message).slice(0, 160)); });
page.on('console', m => { if (m.type() === 'error' && page.url().startsWith(BASE) && !/ViewTransition|Failed to load resource/.test(m.text())) errors.push(m.text().slice(0, 160)); });
let sessionId = null;

try {
    // 1. A guest puts the first product of the listing in the cart (the browser's own cart)
    await page.goto(BASE + '/pl/produkty', { waitUntil: 'domcontentloaded' });
    const product = await page.$eval('.pcard a.pcard__link', a => a.getAttribute('href'));
    await page.goto(BASE + product, { waitUntil: 'domcontentloaded' });
    await wait(800);
    await page.evaluate(() => {
        const pick = name => [...document.querySelectorAll(`input[name="${name}"]`)].find(i => !i.disabled);
        pick('color')?.click();
        pick('size')?.click();
    });
    await wait(300);
    await page.$eval('[data-pp-add]', b => b.click());
    await wait(1500);
    const guestLines = await page.evaluate(() => JSON.parse(localStorage.getItem('guestCart') || '[]').length);
    check('a guest can put an item in the cart', guestLines > 0, `${guestLines} line(s)`);

    // 2. Signing in brings the guest's cart into the account
    await page.goto(BASE + '/Account/Login', { waitUntil: 'domcontentloaded' });
    await page.type('#Email', EMAIL);
    await page.type('#Password', PASSWORD);
    await page.$eval('#Password', e => e.form.requestSubmit());
    for (let i = 0; i < 80 && /login|logowanie/i.test(page.url()); i++) await wait(250);
    check('the customer can sign in', !/login|logowanie/i.test(page.url()));
    // Straight to the cart, as sign-in from the cart does: cart.js merges the guest's items and draws the cart again
    await page.goto(BASE + '/Cart', { waitUntil: 'domcontentloaded' });
    for (let i = 0; i < 40; i++) {
        await wait(250);
        const left = await page.evaluate(() => JSON.parse(localStorage.getItem('guestCart') || '[]').length).catch(() => 1);
        if (left === 0) break;
    }
    await page.waitForNetworkIdle({ idleTime: 500, timeout: 10000 }).catch(() => {});
    await wait(500);
    const lines = await page.$$eval('.cart-line', l => l.length).catch(() => 0);
    check('the cart holds the guest\'s item after sign-in', lines > 0, `${lines} line(s)`);

    // 3. A code that doesn't exist is refused with words, not an error page
    await page.type('#cart-coupon', 'E2E-NO-SUCH-CODE');
    await page.$eval('[data-cart-coupon-form]', f => f.requestSubmit());
    await wait(1500);
    const couponError = await page.$eval('[data-cart-coupon-error]', e => (e.hidden ? '' : e.textContent.trim())).catch(() => '');
    check('a wrong code is refused with a message', couponError.length > 0, couponError);

    // 4. What the cart says it will cost
    const cartTotal = grosze(await page.$eval('[data-cart-total]', e => e.textContent));
    check('the cart shows a total', cartTotal > 0, `${cartTotal} grosze`);
    await page.screenshot({ path: `${SHOTS}/cart.png`, fullPage: true });

    // 5. "Go to checkout" opens Stripe's page
    await page.$eval('[data-cart-checkout]', b => b.click());
    for (let i = 0; i < 80 && !page.url().includes('checkout.stripe.com'); i++) await wait(250);
    const onStripe = page.url().includes('checkout.stripe.com');
    check('"Go to checkout" opens Stripe\'s payment page', onStripe, new URL(page.url()).host);
    sessionId = (page.url().match(/cs_test_[A-Za-z0-9]+/) || [])[0] || null;

    // 6. Stripe will charge exactly what the cart said, in złoty, with the lines the order is built from
    if (sessionId) {
        const session = await stripe(`checkout/sessions/${sessionId}?expand[]=line_items.data.price.product`);
        check('the payment is in złoty', session.currency === 'pln', session.currency);
        check('Stripe charges what the cart showed', session.amount_total === cartTotal, `Stripe ${session.amount_total}, cart ${cartTotal}`);
        const items = session.line_items?.data || [];
        check('every line carries what the order is built from', items.length > 0 && items.every(i =>
            i.price?.product?.metadata?.kokomija_product_id && i.price?.product?.metadata?.kokomija_variant_id && i.price?.product?.metadata?.kokomija_unit_price),
            `${items.length} line(s)`);
        check('the session is not paid yet', session.payment_status === 'unpaid', session.payment_status);
    }
} catch (error) {
    check('the run finished', false, String(error.message).slice(0, 200));
    await page.screenshot({ path: `${SHOTS}/failed.png`, fullPage: true }).catch(() => {});
} finally {
    // Leave nothing behind: the session closed, the cart empty
    if (sessionId) await stripe(`checkout/sessions/${sessionId}/expire`, 'POST').catch(e => console.log('could not expire:', e.message));
    try {
        await page.goto(BASE + '/Cart', { waitUntil: 'domcontentloaded' });
        await page.evaluate(async () => {
            const items = await (await fetch('/Cart/api/items')).json();
            for (const i of items)
                await fetch('/Cart/api/remove', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ productId: i.productId, sizeId: i.sizeId, colorId: i.colorId }) });
        });
    } catch { /* the cart is left; the next run starts from its own */ }
    check('no script errors on the shop\'s pages', errors.length === 0, errors.join(' | '));
    await context.close();
    if (process.env.BROWSER_URL) await browser.disconnect(); else await browser.close();
}

const failed = results.filter(r => !r.ok).length;
console.log(`\n${results.length - failed}/${results.length} passed`);
process.exit(failed ? 1 : 0);
