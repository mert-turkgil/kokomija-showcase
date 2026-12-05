// ============================================
// KOKOMIJA - "Add a product" steps (Views/AdminNewProduct/Step.cshtml) and the product edit page (AdminProductEdit)
// Everything works without this script (plain form posts); it only makes the steps quicker:
// - photos upload as soon as they are chosen or dropped on the field;
// - steps 2–5 save themselves a moment after typing (the server keeps the draft; status line in the action bar);
// - the price per piece follows the pack price; packs not chosen hide their price fields;
// - "the same number everywhere" fills a pack's stock table;
// - "Translate now" fills the English name and description from the Polish ones;
// - Publish shows that it is working (several products are created in Stripe and the shop).
// ============================================

kk.run('product-new', root => {
    'use strict';

    const form = root.querySelector('form[data-autosave], form[enctype="multipart/form-data"], form[data-dirty-guard]');
    const plMoney = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' });
    const parseMoney = text => {
        const n = parseFloat(String(text || '').replace(/\s/g, '').replace('zł', '').replace(',', '.'));
        return Number.isFinite(n) && n > 0 ? n : null;
    };

    // ---------- Photos ----------
    const drop = root.querySelector('[data-drop]');
    if (drop) {
        const input = drop.querySelector('[data-drop-input]');
        const submit = drop.querySelector('[data-drop-submit]');
        submit.hidden = true;
        const send = () => {
            if (!input.files.length) return;
            drop.classList.add('is-busy');
            input.form.requestSubmit(submit);
        };
        input.addEventListener('change', send);
        ['dragenter', 'dragover'].forEach(type => drop.addEventListener(type, e => {
            e.preventDefault();
            drop.classList.add('is-over');
        }));
        ['dragleave', 'drop'].forEach(type => drop.addEventListener(type, () => drop.classList.remove('is-over')));
        drop.addEventListener('drop', e => {
            e.preventDefault();
            if (!e.dataTransfer?.files.length) return;
            input.files = e.dataTransfer.files;
            send();
        });
    }

    // ---------- Autosave ----------
    if (form?.matches('[data-autosave]')) {
        const status = root.querySelector('[data-autosave-status]');
        const time = new Intl.DateTimeFormat(document.documentElement.lang, { hour: '2-digit', minute: '2-digit' });
        let timer = null;
        const save = async () => {
            const body = new FormData(form);
            body.set('go', 'autosave');
            status.textContent = status.dataset.saving;
            try {
                const response = await fetch(form.action, { method: 'POST', body, headers: { 'X-Requested-With': 'XMLHttpRequest' } });
                if (!response.ok) throw new Error(response.status);
                status.textContent = status.dataset.saved.replace('{0}', time.format(new Date()));
                form.dispatchEvent(new CustomEvent('kk:saved'));
            } catch {
                status.textContent = status.dataset.saveFailed;
            }
        };
        const later = () => { clearTimeout(timer); timer = setTimeout(save, 1200); };
        form.addEventListener('input', later);
        form.addEventListener('change', later);
        form.addEventListener('submit', () => clearTimeout(timer));
    }

    // ---------- Packs and prices ----------
    const businessToggle = root.querySelector('[data-business-toggle]');
    const syncPacks = () => {
        const chosen = new Set();
        root.querySelectorAll('[data-pack]').forEach(pack => {
            const on = pack.querySelector('[data-pack-toggle]').checked;
            pack.dataset.packOn = String(on);
            if (on) chosen.add(pack.dataset.pack);
        });
        root.querySelectorAll('[data-business-pack]').forEach(field => { field.hidden = !chosen.has(field.dataset.businessPack); });
        const fields = root.querySelector('[data-business-fields]');
        if (fields && businessToggle) fields.hidden = !businessToggle.checked;
    };
    root.querySelectorAll('[data-pack-toggle]').forEach(box => box.addEventListener('change', () => {
        syncPacks();
        if (box.checked) box.closest('[data-pack]').querySelector('[data-pack-price]')?.focus();
    }));
    businessToggle?.addEventListener('change', syncPacks);
    syncPacks();

    root.querySelectorAll('[data-pack-price]').forEach(input => {
        const hint = (input.closest('[data-pack-fields]') || input.closest('.adm-field'))?.querySelector('[data-per-piece]');
        const quantity = Number(hint?.dataset.quantity || 1);
        if (!hint || quantity <= 1) return;
        input.addEventListener('input', () => {
            const price = parseMoney(input.value);
            hint.textContent = price ? hint.dataset.perPieceText.replace('{0}', plMoney.format(Math.round(price / quantity * 100) / 100)) : '';
        });
    });

    // ---------- Stock ----------
    // ---------- "Zaznacz wszystkie": every size in the list, one press (the autosave sees the change) ----------
    root.querySelectorAll('[data-check-all]').forEach(button => {
        const boxes = [...button.closest('fieldset').querySelectorAll('input[type="checkbox"]')];
        const sync = () => { button.disabled = boxes.length > 0 && boxes.every(box => box.checked); };
        button.hidden = false;
        boxes.forEach(box => box.addEventListener('change', sync));
        sync();
        button.addEventListener('click', () => {
            boxes.forEach(box => {
                if (box.checked) return;
                box.checked = true;
                box.dispatchEvent(new Event('change', { bubbles: true }));
            });
        });
    });

    root.querySelectorAll('[data-fill]').forEach(button => button.addEventListener('click', () => {
        const section = button.closest('[data-stock-pack]');
        const value = section.querySelector('[data-fill-value]').value;
        if (value === '' || Number(value) < 0) return;
        section.querySelectorAll('tbody input[type="number"]').forEach(input => { input.value = String(Math.floor(Number(value))); });
        form?.dispatchEvent(new Event('change', { bubbles: true }));
    }));

    // ---------- Translate ----------
    const translate = root.querySelector('[data-translate]');
    translate?.addEventListener('click', async () => {
        const pick = (key, fallback) => root.querySelector(translate.dataset[key] || fallback);
        const name = pick('sourceName', '#NamePl')?.value.trim();
        const description = pick('sourceDescription', '#DescriptionPl')?.value.trim();
        if (!name && !description) {
            window.kkToast?.(translate.dataset.translateEmpty, 'error');
            return;
        }
        translate.classList.add('is-loading');
        translate.disabled = true;
        try {
            const response = await fetch(translate.dataset.translateUrl, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ sourceLanguage: 'pl', targetLanguage: 'en', name, description })
            });
            const result = await response.json();
            if (!result.success) throw new Error(result.message);
            if (result.translations?.name) pick('targetName', '#NameEn').value = result.translations.name;
            if (result.translations?.description) pick('targetDescription', '#DescriptionEn').value = result.translations.description;
            form?.dispatchEvent(new Event('change', { bubbles: true }));
        } catch {
            window.kkToast?.(translate.dataset.translateFailed, 'error');
        } finally {
            translate.classList.remove('is-loading');
            translate.disabled = false;
        }
    });

    // ---------- Publish ----------
    root.querySelector('.adm-preview__publish')?.addEventListener('submit', e => {
        if (e.defaultPrevented) return; // still asking for confirmation
        e.target.querySelector('[data-busy]')?.classList.add('is-loading');
    });
}, { when: '[data-product-new], [data-product-edit]' });
