// ============================================
// KOKOMIJA - admin frame (Views/Shared/_AdminLayout.cshtml)
// - the side menu as a drawer under 992 px (Esc, the scrim and the close button close it; focus comes back);
// - one confirm dialog for destructive actions: data-confirm="question" on a form, a submit button or a link,
//   optional data-confirm-ok="button text" and data-confirm-tone="primary" for a non-destructive confirm;
//   scripts call window.kkConfirm({ text, ok, tone }) → Promise<boolean>;
// - data-dirty-guard on a form warns before leaving with unsaved changes;
// - window.kkToast(message, tone) with tone 'success' | 'error' | 'info'.
// ============================================

kk.run('admin-nav', root => {
    'use strict';

    const nav = root.querySelector('[data-admin-nav]');
    const scrim = root.querySelector('.adm-scrim');
    const opener = root.querySelector('[data-admin-nav-open]');
    const narrow = window.matchMedia('(max-width: 991.98px)');
    if (!nav || !opener) return;

    const setOpen = open => {
        nav.classList.toggle('is-open', open);
        if (scrim) scrim.hidden = !open;
        opener.setAttribute('aria-expanded', String(open));
        document.documentElement.classList.toggle('adm-nav-open', open);
        if (open) nav.querySelector('a, button')?.focus();
        else opener.focus({ preventScroll: true });
    };

    opener.addEventListener('click', () => setOpen(true));
    root.querySelectorAll('[data-admin-nav-close]').forEach(el => el.addEventListener('click', () => setOpen(false)));
    document.addEventListener('keydown', e => {
        if (e.key === 'Escape' && nav.classList.contains('is-open')) setOpen(false);
    });
    narrow.addEventListener('change', () => { if (!narrow.matches && nav.classList.contains('is-open')) setOpen(false); });

    // Folded groups: one opened by hand stays open on the next page (this browser only). The group holding the
    // current page is always open, whatever was remembered.
    const storeKey = 'kk-admin-nav-open';
    let opened = [];
    try { opened = JSON.parse(localStorage.getItem(storeKey) || '[]'); } catch { opened = []; }
    nav.querySelectorAll('details[data-admin-nav-group]').forEach(group => {
        if (opened.includes(group.dataset.adminNavGroup)) group.open = true;
        group.addEventListener('toggle', () => {
            const key = group.dataset.adminNavGroup;
            opened = opened.filter(k => k !== key);
            if (group.open) opened.push(key);
            try { localStorage.setItem(storeKey, JSON.stringify(opened)); } catch { /* storage blocked: it just won't be remembered */ }
        });
    });

    // Keep the current page in view in a long menu
    nav.querySelector('[aria-current="page"]')?.scrollIntoView({ block: 'nearest' });
}, { when: '[data-admin]' });

kk.run('admin-confirm', root => {
    'use strict';

    const dialog = root.querySelector('[data-admin-confirm]');
    if (!dialog) return;
    const titleEl = dialog.querySelector('[data-admin-confirm-title]');
    const textEl = dialog.querySelector('[data-admin-confirm-text]');
    const okBtn = dialog.querySelector('[data-admin-confirm-ok]');
    const defaults = { title: titleEl.textContent, ok: okBtn.textContent };

    // Opens the dialog; resolves true only when the person pressed the confirm button
    window.kkConfirm = ({ text = '', title, ok, tone = 'danger' } = {}) => new Promise(resolve => {
        titleEl.textContent = title || defaults.title;
        textEl.textContent = text;
        textEl.hidden = !text;
        okBtn.textContent = ok || defaults.ok;
        okBtn.className = `adm-btn adm-btn--${tone === 'primary' ? 'primary' : 'danger'}`;
        dialog.classList.toggle('adm-confirm--primary', tone === 'primary');
        const opener = document.activeElement;
        dialog.addEventListener('close', () => {
            resolve(dialog.returnValue === 'ok');
            opener?.focus?.({ preventScroll: true });
        }, { once: true });
        dialog.returnValue = '';
        dialog.showModal();
    });

    // A click outside the box cancels
    dialog.addEventListener('click', e => { if (e.target === dialog) dialog.close('cancel'); });

    const ask = el => window.kkConfirm({ text: el.dataset.confirm, ok: el.dataset.confirmOk, title: el.dataset.confirmTitle, tone: el.dataset.confirmTone });

    document.addEventListener('submit', async e => {
        const form = e.target;
        const source = e.submitter?.dataset.confirm ? e.submitter : form.dataset.confirm ? form : null;
        if (!source || form.dataset.confirmed === '1') return;
        e.preventDefault();
        if (await ask(source)) {
            form.dataset.confirmed = '1';
            form.requestSubmit(e.submitter || undefined);
            delete form.dataset.confirmed;
        }
    }, true);

    document.addEventListener('click', async e => {
        const link = e.target.closest('a[data-confirm]');
        if (!link) return;
        e.preventDefault();
        if (await ask(link)) window.location.href = link.href;
    });
}, { when: '[data-admin]' });

kk.run('admin-dirty-guard', () => {
    'use strict';

    document.querySelectorAll('form[data-dirty-guard]').forEach(form => {
        let dirty = false;
        // A form being sent is leaving on purpose. The photo field sends itself from its own "change" listener, and that
        // same event then reaches this form and marked it unsaved again: the page warned while uploading the photo just
        // chosen. Kept for a second, so a submit stopped by validation still warns if the person then walks away.
        let sending = false;
        const mark = () => { dirty = true; };
        form.addEventListener('input', mark);
        form.addEventListener('change', mark);
        form.addEventListener('submit', () => {
            dirty = false;
            sending = true;
            setTimeout(() => { sending = false; }, 1000);
        });
        // Scripts that save without a submit (autosave) clear the flag with this event
        form.addEventListener('kk:saved', () => { dirty = false; });
        window.addEventListener('beforeunload', e => {
            if (!dirty || sending) return;
            e.preventDefault();
            e.returnValue = '';
        });
    });
}, { when: 'form[data-dirty-guard]' });

(function () {
    'use strict';

    // One toast at a time, announced politely; errors stay longer and are announced at once
    let current = null;
    window.kkToast = (message, tone = 'info') => {
        current?.remove();
        const toast = document.createElement('div');
        toast.className = `kk-toast kk-toast--${tone}`;
        toast.setAttribute('role', tone === 'error' ? 'alert' : 'status');
        toast.textContent = message;
        document.body.appendChild(toast);
        current = toast;
        requestAnimationFrame(() => toast.classList.add('is-visible'));
        setTimeout(() => {
            toast.classList.remove('is-visible');
            setTimeout(() => { toast.remove(); if (current === toast) current = null; }, 400);
        }, tone === 'error' ? 7000 : 4000);
    };
})();

// Photo fields (Views/Shared/_AdminFile): the chosen file's name, or how many, in place of "no file chosen"
kk.run('admin-file', () => {
    document.querySelectorAll('input[data-admin-file]').forEach(input => {
        const label = input.closest('.adm-file').querySelector('[data-admin-file-name]');
        const empty = label.textContent;
        input.addEventListener('change', () => {
            const files = input.files;
            label.textContent = !files.length ? empty
                : files.length === 1 ? files[0].name
                : input.dataset.many.replace('{0}', files.length);
        });
    });
}, { when: 'input[data-admin-file]' });

// Kody EAN (product edit): a column pasted from a spreadsheet goes into the table top to bottom, one code per row
kk.run('admin-ean-paste', () => {
    const button = document.querySelector('[data-ean-paste]');
    const source = document.querySelector('[data-ean-source]');
    const status = document.querySelector('[data-ean-paste-status]');
    const inputs = [...document.querySelectorAll('input[data-ean]')];
    button.addEventListener('click', () => {
        const codes = source.value.split(/\r?\n/).map(line => line.trim()).filter(Boolean);
        codes.slice(0, inputs.length).forEach((code, i) => {
            inputs[i].value = code;
            inputs[i].dispatchEvent(new Event('input', { bubbles: true }));
        });
        status.textContent = (codes.length > inputs.length ? button.dataset.tooMany : button.dataset.done)
            .replace('{0}', Math.min(codes.length, inputs.length)).replace('{1}', codes.length - inputs.length);
        if (codes.length) inputs[Math.min(codes.length, inputs.length) - 1].focus();
    });
}, { when: '[data-ean-paste]' });

// Labels: one number for every size and colour at once
kk.run('admin-labels-all', () => {
    const all = document.querySelector('[data-labels-all]');
    all.addEventListener('input', () => {
        if (all.value === '') return;
        document.querySelectorAll('[data-labels-count]').forEach(input => { input.value = all.value; });
    });
}, { when: '[data-labels-all]' });
