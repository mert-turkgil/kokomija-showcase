// ============================================
// KOKOMIJA - Copy a coupon code (any [data-copy-code] button: coupon tickets, the home coupon strip, the assistant)
// One delegated handler for the whole site. The button's [data-copy-label] shows data-copied-text for two seconds.
// ============================================

kk.run('coupons', function () {
    'use strict';

    const timers = new WeakMap();

    document.addEventListener('click', async event => {
        const button = event.target.closest('[data-copy-code]');
        if (!button) return;

        const label = button.querySelector('[data-copy-label]');
        if (label && !button.dataset.idleText) button.dataset.idleText = label.textContent;

        try {
            await navigator.clipboard.writeText(button.dataset.copyCode);
        } catch {
            // Clipboard blocked (plain http, old browser): select the code so it can be copied by hand
            const code = button.closest('.coupon-ticket, .home-coupon__code')?.querySelector('.coupon-ticket__code, code');
            if (code) window.getSelection()?.selectAllChildren(code);
            return;
        }

        button.classList.add('is-copied');
        if (label) label.textContent = button.dataset.copiedText || button.dataset.idleText;
        clearTimeout(timers.get(button));
        timers.set(button, setTimeout(() => {
            button.classList.remove('is-copied');
            if (label) label.textContent = button.dataset.idleText;
        }, 2000));
    });
});
