// ============================================
// KOKOMIJA - Site footer
// Newsletter sign-up without leaving the page (NewsletterController.Subscribe returns JSON).
// ============================================

kk.run('site-footer', function () {
    'use strict';

    const form = document.querySelector('[data-newsletter-form]');
    if (!form) return;

    const input = form.querySelector('input[type="email"]');
    const button = form.querySelector('button[type="submit"]');
    const buttonText = button.querySelector('.newsletter__submit-text');
    const status = form.querySelector('[role="status"]');
    const idleText = buttonText.textContent;

    function setStatus(message, kind) {
        status.textContent = message || '';
        status.dataset.kind = kind || '';
        input.setAttribute('aria-invalid', kind === 'error' ? 'true' : 'false');
    }

    input.addEventListener('input', () => {
        if (status.dataset.kind === 'error') setStatus('', '');
    });

    form.addEventListener('submit', async e => {
        e.preventDefault();
        input.value = input.value.trim();
        if (!input.checkValidity()) {
            setStatus(form.dataset.invalidText, 'error');
            input.focus();
            return;
        }

        button.disabled = true;
        button.classList.add('is-loading');
        buttonText.textContent = button.dataset.sendingText || idleText;
        setStatus('', '');

        try {
            const response = await fetch(form.action, {
                method: 'POST',
                body: new FormData(form), // carries the antiforgery token
                headers: { 'X-Requested-With': 'XMLHttpRequest' }
            });
            const data = await response.json();
            setStatus(data.message, data.success ? 'success' : 'error');
            if (data.success) form.reset();
        } catch (err) {
            setStatus(form.dataset.errorText, 'error');
        } finally {
            button.disabled = false;
            button.classList.remove('is-loading');
            buttonText.textContent = idleText;
        }
    });
});
