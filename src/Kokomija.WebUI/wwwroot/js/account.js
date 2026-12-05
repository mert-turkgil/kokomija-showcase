// ============================================
// KOKOMIJA - account pages (Views/Account/_AccountLayout and the pages in it)
// Cancel-order and delete-account ask first in a <dialog>; the NIP check and the business-mode switch post JSON
// (js/antiforgery.js adds the token); the return form previews its photos and keeps to five; forms show a busy
// button; a missing product photo gives way to the sewn placeholder.
// ============================================

kk.run('account', root => {
    'use strict';

    const postJson = (url, data) => fetch(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
        body: JSON.stringify(data ?? {}),
    }).then(r => r.json());

    const postForm = (url, data) => fetch(url, {
        method: 'POST',
        headers: { 'X-Requested-With': 'XMLHttpRequest' },
        body: new URLSearchParams(data),
    }).then(r => r.json());

    const busy = (button, on) => {
        if (!button) return;
        button.classList.toggle('is-busy', on);
        button.toggleAttribute('aria-disabled', on);
    };

    // ---------- Photos that do not exist ----------
    const placeholder = img => {
        img.closest('[data-account-photo]')?.classList.add('acct-thumb--empty');
        img.remove();
    };
    root.querySelectorAll('[data-account-photo] img').forEach(img => {
        if (img.complete && img.naturalWidth === 0) placeholder(img);
        else img.addEventListener('error', () => placeholder(img), { once: true });
    });
    root.querySelectorAll('[data-account-photo]:not(:has(img))').forEach(el => el.classList.add('acct-thumb--empty'));

    // ---------- Busy submit buttons ----------
    root.querySelectorAll('[data-account-form]').forEach(form => {
        form.addEventListener('submit', event => {
            if (event.defaultPrevented) return;
            const $form = window.jQuery?.(form);
            if ($form && typeof $form.valid === 'function' && !$form.valid()) return;
            busy(form.querySelector('button[type="submit"]'), true);
        });
    });

    // Plain forms that ask first (withdraw a return)
    root.querySelectorAll('form[data-account-confirm]').forEach(form => {
        form.addEventListener('submit', event => {
            if (!window.confirm(form.dataset.accountConfirm)) event.preventDefault();
        });
    });

    // ---------- A dialog that confirms, then runs an action ----------
    function confirmDialog(dialog, run) {
        const error = dialog.querySelector('[data-account-dialog-error]');
        const confirm = dialog.querySelector('[data-account-cancel-confirm], [data-account-delete-confirm]');
        if (error) error.hidden = true;
        dialog.showModal();
        confirm.onclick = async event => {
            event.preventDefault();
            busy(confirm, true);
            try {
                const result = await run();
                if (!result.success) throw new Error(result.message);
            } catch (e) {
                if (error) { error.textContent = e.message; error.hidden = false; }
                busy(confirm, false);
            }
        };
    }

    const cancelButton = root.querySelector('[data-account-cancel]');
    const cancelDialog = root.querySelector('[data-account-cancel-dialog]');
    if (cancelButton && cancelDialog) {
        cancelButton.addEventListener('click', () => confirmDialog(cancelDialog, async () => {
            const reason = cancelDialog.querySelector('[data-account-cancel-reason]').value;
            const result = await postForm('/Account/CancelOrder', { id: cancelButton.dataset.accountCancel, reason });
            if (result.success) window.location.reload();
            return result;
        }));
    }

    const deleteButton = root.querySelector('[data-account-delete]');
    const deleteDialog = root.querySelector('[data-account-delete-dialog]');
    if (deleteButton && deleteDialog) {
        const password = deleteDialog.querySelector('[data-account-delete-password]');
        // Enter would otherwise press the dialog's first button, "keep"
        password?.addEventListener('keydown', event => {
            if (event.key === 'Enter') {
                event.preventDefault();
                deleteDialog.querySelector('[data-account-delete-confirm]').click();
            }
        });
        deleteButton.addEventListener('click', () => confirmDialog(deleteDialog, async () => {
            const result = await postJson('/Account/DeleteAccount', { password: password?.value });
            if (result.success) window.location.assign(result.redirectUrl || '/');
            return result;
        }));
    }

    // ---------- NIP verification ----------
    const nipForm = root.querySelector('[data-account-nip]');
    if (nipForm) {
        const error = nipForm.querySelector('[data-account-nip-error]');
        nipForm.addEventListener('submit', async event => {
            event.preventDefault();
            const button = nipForm.querySelector('button[type="submit"]');
            const data = Object.fromEntries(new FormData(nipForm));
            data.nip = (data.nip || '').replace(/\D/g, '');
            error.hidden = true;
            busy(button, true);
            try {
                const result = await postJson('/Account/VerifyNIP', data);
                if (!result.success) throw new Error(result.message);
                window.location.reload();
            } catch (e) {
                error.textContent = e.message;
                error.hidden = false;
                busy(button, false);
            }
        });
    }

    // ---------- Business mode ----------
    const mode = root.querySelector('[data-account-mode]');
    if (mode) {
        const text = root.querySelector('[data-account-mode-text]');
        mode.addEventListener('click', async () => {
            busy(mode, true);
            try {
                const result = await postJson('/Account/ToggleBusinessMode');
                if (!result.success) throw new Error(result.message);
                const on = !!result.isBusinessModeActive;
                mode.setAttribute('aria-pressed', String(on));
                mode.textContent = on ? mode.dataset.off : mode.dataset.on;
                mode.classList.toggle('acct-button--primary', !on);
                if (text) text.textContent = on ? mode.dataset.onText : mode.dataset.offText;
                window.kkToast?.(result.message);
            } catch (e) {
                window.kkToast?.(e.message);
            } finally {
                busy(mode, false);
            }
        });
    }

    // ---------- Return photos ----------
    const photos = root.querySelector('[data-account-photos]');
    if (photos) {
        const list = root.querySelector('[data-account-previews]');
        const label = root.querySelector('[data-account-photos-label]');
        const max = Number(photos.dataset.max || 5);
        photos.addEventListener('change', () => {
            if (photos.files.length > max) {
                const keep = new DataTransfer();
                [...photos.files].slice(0, max).forEach(f => keep.items.add(f));
                photos.files = keep.files;
            }
            list.replaceChildren(...[...photos.files].map(file => {
                const li = document.createElement('li');
                const img = document.createElement('img');
                img.alt = '';
                img.src = URL.createObjectURL(file);
                img.onload = () => URL.revokeObjectURL(img.src);
                li.append(img);
                return li;
            }));
            if (label) label.textContent = photos.files.length
                ? photos.dataset.chosen.replace('{0}', photos.files.length)
                : label.textContent;
        });
    }
}, { when: '[data-account]' });
