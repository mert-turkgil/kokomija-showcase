// The coupon form (Views/AdminCoupons/Form): ready values for the discount and the dates, and one plain sentence above Save that
// says what the coupon will do, kept up to date as staff fill the form. Without this script the form works as plain fields.
kk.run('coupon-form', () => {
    const form = document.querySelector('[data-coupon-form]');
    const says = form.querySelector('[data-coupon-says]');
    const field = name => form.elements.namedItem(name);
    const value = field('DiscountValue');
    const from = field('ValidFrom');
    const until = field('ValidUntil');
    const lang = says.dataset.lang || 'pl-PL';
    const fill = (template, ...args) => args.reduce((text, arg, i) => text.replace('{' + i + '}', arg), template);
    const changed = input => input.dispatchEvent(new Event('input', { bubbles: true }));

    // ---------- Dates: yyyy-mm-dd in the staff's own day ----------
    const iso = date => [date.getFullYear(), String(date.getMonth() + 1).padStart(2, '0'), String(date.getDate()).padStart(2, '0')].join('-');
    const today = () => { const d = new Date(); d.setHours(0, 0, 0, 0); return d; };
    const plus = days => { const d = today(); d.setDate(d.getDate() + days); return d; };
    const spoken = text => {
        const [y, m, d] = (text || '').split('-').map(Number);
        return y ? new Intl.DateTimeFormat(lang, { day: 'numeric', month: 'long', year: 'numeric' }).format(new Date(y, m - 1, d)) : '';
    };

    // ---------- Ready values ----------
    const values = form.querySelector('[data-quick-values]');
    if (values && value) {
        values.hidden = false;
        values.querySelectorAll('[data-quick-value]').forEach(button => button.addEventListener('click', () => {
            value.value = button.dataset.quickValue;
            changed(value);
            value.focus();
        }));
    }

    const dates = form.querySelector('[data-quick-dates]');
    if (dates) {
        dates.hidden = false;
        dates.querySelectorAll('[data-quick-days]').forEach(button => button.addEventListener('click', () => {
            const days = Number(button.dataset.quickDays);
            from.value = iso(today());
            until.value = days > 0 ? iso(plus(days - 1)) : '';
            changed(from);
            changed(until);
        }));
    }

    // ---------- The sentence ----------
    const discountType = () => form.dataset.fixedType || form.querySelector('input[name="DiscountType"]:checked')?.value || 'percentage';

    function sentence() {
        const s = says.dataset;
        const amount = (form.dataset.fixedValue || value?.value || '').trim();
        const type = discountType();
        const parts = [];

        let discount = !amount ? s.noValue : fill(type === 'fixed_amount' ? s.amount : s.percent, amount.replace(/\s*(%|zł)$/i, ''));
        const applies = field('AppliesTo');
        if (applies?.value) {
            const name = applies.value === 'p'
                ? form.querySelector('[data-lookup-label]')?.textContent.trim()
                : applies.selectedOptions[0]?.textContent.trim();
            if (name) discount += ' ' + fill(s.cart, name);
        }
        const minimum = field('MinimumOrder')?.value.trim();
        if (minimum) discount += ' ' + fill(s.minimum, minimum);
        parts.push(discount);

        let who = form.dataset.fixedWho || field('CouponType')?.selectedOptions[0]?.textContent.trim();
        const tier = field('VipTier');
        if ((form.dataset.fixedWho ? form.querySelector('[data-kind="vip"]') : field('CouponType')?.value === 'vip') && tier?.value) who += ' (' + tier.value + ')';
        if (who) parts.push(fill(s.who, who));

        const start = from?.value;
        const end = until?.value;
        parts.push(start && end ? fill(s.range, spoken(start), spoken(end))
            : start ? fill(s.from, spoken(start))
            : end ? fill(s.until, spoken(end))
            : s.always);

        const code = (form.dataset.fixedCode || field('Code')?.value || '').trim().toUpperCase();
        let text = parts.join(', ') + '. ' + (code ? fill(s.code, code) : s.codeAuto);
        if (!form.querySelector('input[name="IsActive"][type="checkbox"]')?.checked) text += ' ' + s.off;

        says.replaceChildren(Object.assign(document.createElement('strong'), { textContent: s.label }), ' ' + text);
        says.hidden = false;

        // The ready buttons that match what is typed now look pressed
        const group = type === 'fixed_amount' ? 'adm-quick--amount' : 'adm-quick--percent';
        values?.querySelectorAll('[data-quick-value]').forEach(button =>
            button.setAttribute('aria-pressed', String(button.classList.contains(group) && amount === button.dataset.quickValue)));
        dates?.querySelectorAll('[data-quick-days]').forEach(button => {
            const days = Number(button.dataset.quickDays);
            const match = start === iso(today()) && (days > 0 ? end === iso(plus(days - 1)) : !end);
            button.setAttribute('aria-pressed', String(match));
        });
    }

    form.addEventListener('input', sentence);
    form.addEventListener('change', sentence);
    form.addEventListener('lookup:pick', () => setTimeout(sentence));
    form.addEventListener('click', e => { if (e.target.closest('[data-lookup-clear]')) setTimeout(sentence); });
    sentence();
}, { when: '[data-coupon-form]' });
