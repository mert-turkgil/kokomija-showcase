// Payment by QR (Views/AdminPaymentQr). Picking: the search adds lines, and the total follows quantities and prices; the
// server checks everything again. On screen: ask for the state every few seconds and reload when it changes.
kk.run('qr-form', root => {
    const lines = root.querySelector('[data-qr-lines]');
    const template = root.querySelector('[data-qr-line]');
    const total = root.querySelector('[data-qr-total]');
    const empty = root.querySelector('[data-qr-empty]');
    const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' });
    const amount = text => Number(String(text).replace(/\s/g, '').replace(',', '.')) || 0;

    const sum = () => {
        const goods = [...lines.querySelectorAll('[data-qr-row]')].reduce((all, row) =>
            all + Math.max(0, amount(row.querySelector('[data-qr-qty]').value)) * amount(row.querySelector('[data-qr-price]').value), 0);
        const ships = root.querySelector('input[name="Ships"][type="checkbox"]')?.checked;
        const value = goods + (ships ? amount(root.querySelector('[name="DeliveryCost"]')?.value) : 0);
        total.textContent = value > 0 ? money.format(value) : '–';
        empty.hidden = lines.children.length > 0;
    };

    root.addEventListener('lookup:pick', event => {
        const item = event.detail;
        // The same product again means one more
        const existing = lines.querySelector(`[data-qr-row="${item.id}"] [data-qr-qty]`);
        if (existing) {
            existing.value = Math.min(amount(existing.value) + 1, item.stock);
            sum();
            return;
        }

        const row = template.content.firstElementChild.cloneNode(true);
        row.dataset.qrRow = item.id;
        row.querySelector('[data-qr-name]').textContent = item.name;
        row.querySelector('[data-qr-details]').textContent = item.details;
        const quantity = row.querySelector('[data-qr-qty]');
        quantity.name = `Quantities[${item.id}]`;
        quantity.max = item.stock;
        const price = row.querySelector('[data-qr-price]');
        price.name = `Prices[${item.id}]`;
        price.value = item.price.toFixed(2).replace('.', ',');
        lines.append(row);
        sum();
    });

    root.addEventListener('click', event => {
        const remove = event.target.closest('[data-qr-remove]');
        if (!remove) return;
        remove.closest('[data-qr-row]').remove();
        sum();
    });

    root.addEventListener('input', sum);
    root.addEventListener('change', sum);
    sum();
}, { when: '[data-qr-form]' });

kk.run('qr-status', root => {
    const address = root.dataset.qrStatus;
    if (!address) return;

    const started = root.dataset.qrState;
    const check = async () => {
        if (document.hidden) return;
        try {
            const response = await fetch(address, { headers: { Accept: 'application/json' } });
            if (!response.ok) return;
            const { state } = await response.json();
            if (state !== started) location.reload();
        } catch {
            // A dropped connection at a stall: the next check tries again
        }
    };
    setInterval(check, 3000);
}, { when: '[data-qr-status]' });

kk.run('qr-tools', () => {
    document.querySelectorAll('[data-print]').forEach(button => button.addEventListener('click', () => window.print()));

    document.querySelectorAll('[data-copy]').forEach(button => button.addEventListener('click', async () => {
        const field = document.getElementById(button.dataset.copy);
        try {
            await navigator.clipboard.writeText(field.value);
            kkToast(button.dataset.copied, 'ok');
        } catch {
            // No clipboard permission: leave the address selected for Ctrl+C
            field.select();
        }
    }));
}, { when: '[data-print], [data-copy]' });
