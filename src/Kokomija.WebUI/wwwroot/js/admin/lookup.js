// Product pickers in the admin (Views/Shared/_AdminProductPicker, AdminPaymentQr/Create): type, and the database returns
// a few matches. Enter takes the first one, so a barcode scanner, which types the code and presses Enter, just works.
// A picker with a [data-lookup-value] field keeps one choice; otherwise it only announces the pick ('lookup:pick').
kk.run('lookup', () => {
    const money = new Intl.NumberFormat('pl-PL', { style: 'currency', currency: 'PLN' });

    document.querySelectorAll('[data-lookup]').forEach(root => {
        const input = root.querySelector('[data-lookup-input]');
        const list = root.querySelector('[data-lookup-results]');
        const value = root.querySelector('[data-lookup-value]');
        const chosen = root.querySelector('[data-lookup-chosen]');
        const label = root.querySelector('[data-lookup-label]');
        let items = [];
        let active = -1;
        let timer;
        let running;

        const close = () => {
            list.hidden = true;
            active = -1;
            input.setAttribute('aria-expanded', 'false');
        };

        const mark = () => [...list.children].forEach((row, index) => row.setAttribute('aria-selected', String(index === active)));

        const pick = item => {
            root.dispatchEvent(new CustomEvent('lookup:pick', { detail: item, bubbles: true }));
            close();
            input.value = '';
            if (!value) {
                input.focus();
                return;
            }
            value.value = item.id;
            value.dispatchEvent(new Event('input', { bubbles: true }));
            label.textContent = item.name;
            chosen.hidden = false;
            input.hidden = true;
        };

        const show = results => {
            items = results;
            active = -1;
            list.replaceChildren();
            if (results.length === 0) {
                const none = document.createElement('li');
                none.className = 'adm-lookup__none';
                none.textContent = root.dataset.lookupEmpty;
                list.append(none);
            }
            results.forEach(item => {
                const row = document.createElement('li');
                row.className = 'adm-lookup__option';
                row.setAttribute('role', 'option');
                const text = document.createElement('span');
                const name = document.createElement('strong');
                name.textContent = item.name;
                text.append(name);
                if (item.details) {
                    const details = document.createElement('small');
                    details.textContent = item.details;
                    text.append(details);
                }
                const price = document.createElement('span');
                price.className = 'adm-lookup__price';
                price.textContent = money.format(item.price);
                row.append(text, price);
                // mousedown: a click would blur the field and close the list first
                row.addEventListener('mousedown', event => {
                    event.preventDefault();
                    pick(item);
                });
                list.append(row);
            });
            list.hidden = false;
            input.setAttribute('aria-expanded', 'true');
        };

        const search = async () => {
            const term = input.value.trim();
            running?.abort();
            if (term.length < 2) {
                close();
                return;
            }
            running = new AbortController();
            try {
                const response = await fetch(`${root.dataset.lookup}?q=${encodeURIComponent(term)}`, { signal: running.signal });
                if (!response.ok) return;
                const results = await response.json();
                // A code read by "Skanuj kod" (js/admin/scan.js) that names one thing is taken at once; several are listed
                if (input.dataset.scanPick) {
                    delete input.dataset.scanPick;
                    if (results.length === 1) {
                        pick(results[0]);
                        return;
                    }
                }
                show(results);
            } catch (error) {
                // A newer search replaced this one, or the connection dropped: the next key tries again
                if (error.name !== 'AbortError') close();
            }
        };

        input.addEventListener('input', () => {
            clearTimeout(timer);
            timer = setTimeout(search, 180);
        });

        input.addEventListener('keydown', async event => {
            if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
                event.preventDefault();
                if (!items.length) return;
                active = (active + (event.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length;
                mark();
            } else if (event.key === 'Enter') {
                // Never submits the form from here. A scanner is faster than the wait, so search first
                event.preventDefault();
                clearTimeout(timer);
                if (active < 0 && input.value.trim().length >= 2) await search();
                const item = items[Math.max(active, 0)];
                if (item) pick(item);
            } else if (event.key === 'Escape') {
                close();
            }
        });

        input.addEventListener('blur', () => setTimeout(close, 120));

        root.querySelector('[data-lookup-clear]')?.addEventListener('click', () => {
            value.value = '';
            value.dispatchEvent(new Event('input', { bubbles: true }));
            chosen.hidden = true;
            input.hidden = false;
            input.focus();
        });
    });
}, { when: '[data-lookup]' });
