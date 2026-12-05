// The promotion form (Views/AdminPromotions/Form): ready percents and periods, the list of chosen products (the picker announces a
// pick, 'lookup:pick' from js/admin/lookup.js, and the list keeps it), and one plain sentence above Save that says what shoppers will
// see. Without this script the form still works: the fields are plain, the products already chosen stay listed.
kk.run('promotion-form', () => {
    const form = document.querySelector('[data-promo-form]');
    const says = form.querySelector('[data-promo-says]');
    const field = name => form.elements.namedItem(name);
    const percent = field('Percent');
    const from = field('From');
    const until = field('Until');
    const lang = says.dataset.lang || 'pl-PL';
    const fill = (template, ...args) => args.reduce((text, arg, i) => text.replaceAll('{' + i + '}', arg), template);
    const changed = input => input.dispatchEvent(new Event('input', { bubbles: true }));
    const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' });

    // ---------- Dates: yyyy-mm-dd in the staff's own day ----------
    const iso = date => [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');
    const day = text => {
        const [y, m, d] = (text || '').split('-').map(Number);
        return y ? new Date(y, m - 1, d) : null;
    };
    const today = () => { const d = new Date(); d.setHours(0, 0, 0, 0); return d; };
    const after = (date, days) => { const d = new Date(date); d.setDate(d.getDate() + days); return d; };
    const spoken = text => {
        const date = day(text);
        return date ? new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'long', year: 'numeric' }).format(date) : '';
    };

    // ---------- Ready values ----------
    const quick = form.querySelector('[data-promo-quick]');
    if (quick && percent) {
        quick.hidden = false;
        quick.querySelectorAll('[data-quick-value]').forEach(button => button.addEventListener('click', () => {
            percent.value = button.dataset.quickValue;
            changed(percent);
            percent.focus();
        }));
    }

    // A period starts on the chosen first day (today when none is chosen, or one already past)
    const start = () => {
        const chosen = day(from?.value);
        return chosen && chosen >= today() ? chosen : today();
    };
    const periods = form.querySelector('[data-promo-periods]');
    if (periods && from && until) {
        periods.hidden = false;
        periods.querySelectorAll('[data-quick-days]').forEach(button => button.addEventListener('click', () => {
            const first = start();
            from.value = iso(first);
            until.value = iso(after(first, Number(button.dataset.quickDays) - 1));
            changed(from);
            changed(until);
        }));
    }

    // ---------- The chosen products ----------
    const picked = form.querySelector('[data-promo-picked]');
    const none = form.querySelector('[data-promo-none]');
    const template = form.querySelector('template[data-promo-row]');
    const count = () => picked ? picked.querySelectorAll('[data-promo-product]').length : 0;
    const showNone = () => { if (none) none.hidden = count() > 0; };

    form.addEventListener('lookup:pick', event => {
        const item = event.detail;
        if (!picked || !template || !item) return;
        const existing = picked.querySelector(`[data-promo-product="${CSS.escape(String(item.id))}"]`);
        if (existing) {
            existing.classList.remove('is-again');
            void existing.offsetWidth;   // restart the brief highlight
            existing.classList.add('is-again');
            return;
        }
        const row = template.content.firstElementChild.cloneNode(true);
        row.dataset.promoProduct = item.id;
        row.querySelector('input').value = item.id;
        row.querySelector('.adm-promo__name').textContent = item.name;
        row.querySelector('.adm-promo__price').textContent = money.format(item.price);
        const remove = row.querySelector('[data-promo-remove]');
        remove.setAttribute('aria-label', fill(picked.dataset.removeLabel || '{0}', item.name));
        picked.append(row);
        showNone();
        changed(row.querySelector('input'));
    });

    picked?.addEventListener('click', event => {
        const button = event.target.closest('[data-promo-remove]');
        if (!button) return;
        const row = button.closest('li');
        const next = row.nextElementSibling?.querySelector('[data-promo-remove]') || row.previousElementSibling?.querySelector('[data-promo-remove]');
        row.remove();
        showNone();
        changed(form);
        (next || form.querySelector('#promo-product'))?.focus();
    });

    // ---------- The sentence ----------
    const scope = () => form.querySelector('input[name="Scope"]:checked')?.value;

    function what() {
        const s = says.dataset;
        if (s.lockedWhat) return s.lockedWhat;
        switch (scope()) {
            case 'shop': return s.shop;
            case 'category': {
                const option = field('CategoryId')?.selectedOptions[0];
                return option?.value ? fill(s.category, option.dataset.name || option.textContent.trim()) : '';
            }
            default: return count() > 0 ? fill(s.products, count()) : '';
        }
    }

    function sentence() {
        const s = says.dataset;
        const off = Number((percent?.value || '').trim());
        const things = what();
        const first = s.lockedFrom || from?.value;
        const last = until?.value;

        const text = !(off >= 1 && off <= 90) ? s.noPercent
            : !things ? s.noWhat
            : !first || !last ? s.noDates
            : fill(s.text, spoken(first), spoken(last), things, off);
        says.replaceChildren(Object.assign(document.createElement('strong'), { textContent: s.label }), ' ' + text);
        says.hidden = false;

        // The ready buttons that match what is chosen now look pressed
        quick?.querySelectorAll('[data-quick-value]').forEach(button =>
            button.setAttribute('aria-pressed', String(String(off) === button.dataset.quickValue)));
        periods?.querySelectorAll('[data-quick-days]').forEach(button => {
            const begin = day(from?.value);
            const match = !!begin && last === iso(after(begin, Number(button.dataset.quickDays) - 1));
            button.setAttribute('aria-pressed', String(match));
        });
    }

    form.addEventListener('input', sentence);
    form.addEventListener('change', sentence);
    form.addEventListener('lookup:pick', () => setTimeout(sentence));
    picked?.addEventListener('click', () => setTimeout(sentence));
    showNone();
    sentence();
}, { when: '[data-promo-form]' });
