// ============================================
// KOKOMIJA - cookie notice and settings
// Saves the visitor's choice (on the device, and on the account if signed in), without reloading the page. The footer's
// "Ustawienia cookies" and the account page open the same dialog: anything with [data-cookie-settings].
// ============================================

kk.run('cookie-consent', () => {
    'use strict';

    const notice = document.querySelector('[data-cookie-notice]');
    const dialog = document.querySelector('[data-cookie-dialog]');
    const form = dialog.querySelector('[data-cookie-form]');
    const errors = document.querySelectorAll('[data-cookie-error]');

    async function save(analytics, marketing) {
        errors.forEach(error => { error.hidden = true; });
        try {
            const response = await fetch('/api/choices/cookies', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ analytics, marketing }),
            });
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            notice.hidden = true;
            if (dialog.open) dialog.close();
            // What was agreed to takes effect on the next page
            window.dispatchEvent(new CustomEvent('kk:cookies', { detail: { analytics, marketing } }));
        } catch (error) {
            console.error('[kk] cookie choice', error);
            errors.forEach(message => { message.hidden = false; });
        }
    }

    notice.querySelector('[data-cookie-all]')?.addEventListener('click', () => save(true, true));
    notice.querySelector('[data-cookie-necessary]')?.addEventListener('click', () => save(false, false));

    document.addEventListener('click', event => {
        if (event.target.closest('[data-cookie-settings]')) dialog.showModal();
    });
    dialog.querySelector('[data-cookie-close]').addEventListener('click', () => dialog.close());

    form.addEventListener('submit', event => {
        event.preventDefault();
        save(!!form.elements.analytics?.checked, !!form.elements.marketing?.checked);
    });
}, { when: '[data-cookie-dialog]' });
