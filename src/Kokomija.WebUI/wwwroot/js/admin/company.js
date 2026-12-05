// ============================================
// KOKOMIJA - company details (admin): fill the form from the public register. Nothing saves until Save is pressed.
// ============================================

kk.run('company', root => {
    'use strict';

    const button = root.querySelector('[data-company-lookup]');
    const status = root.querySelector('[data-company-status]');
    const nip = root.querySelector('#Nip');

    button.addEventListener('click', async () => {
        button.disabled = true;
        status.textContent = '';
        try {
            const response = await fetch(root.dataset.lookupUrl, { method: 'POST', body: new URLSearchParams({ nip: nip.value }) });
            const result = await response.json();
            status.textContent = result.message;
            if (result.success) {
                root.querySelectorAll('[data-company-field]').forEach(field => {
                    const value = result[field.dataset.companyField];
                    if (value) field.value = value;
                });
            }
        } catch {
            status.textContent = root.dataset.lookupError;
        } finally {
            button.disabled = false;
        }
    });
}, { when: '[data-company-form]' });
