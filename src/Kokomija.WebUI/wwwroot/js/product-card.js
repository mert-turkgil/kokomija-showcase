// ============================================
// KOKOMIJA - Product cards (ProductCard view component)
// One script for every card on the page, through event delegation:
//  - quick add: a single-variant product goes straight into the cart; otherwise a size/colour picker opens
//    over the photo (a bottom sheet with a scrim on phones), sold-out combinations are greyed out, and the
//    chosen variant is added through cartManager.addItem;
//  - the wishlist heart for signed-in shoppers (Wishlist/Toggle);
//  - a photo that fails to load gives way to the card's placeholder;
//  - the second (hover) photo loads on the first hover with a mouse, never on a phone.
// ============================================

kk.run('product-card', function () {
    'use strict';

    const sheetQuery = window.matchMedia('(max-width: 575.98px)');
    let open = null; // { card, panel, trigger, home, scrim, sheet }

    const toast = message => { if (message && window.kkToast) window.kkToast(message); };

    // ---------- Photos ----------
    function dropPhoto(img) {
        const media = img.closest('.pcard__media');
        if (!media) return;
        if (img.classList.contains('pcard__img--alt')) {
            img.remove();
            return;
        }
        media.querySelectorAll('.pcard__img').forEach(photo => photo.remove());
        media.classList.add('pcard__media--empty');
    }

    document.addEventListener('error', event => {
        const img = event.target;
        if (img instanceof HTMLImageElement && img.classList.contains('pcard__img')) dropPhoto(img);
    }, true);

    // Photos that failed before this script ran
    document.querySelectorAll('img.pcard__img').forEach(img => {
        if (img.complete && img.naturalWidth === 0 && img.currentSrc) dropPhoto(img);
    });

    // The second photo waits for the first hover with a mouse (kk-later keeps its addresses in data-kk-*): a phone never
    // downloads it. Its sizes go in before the address, so the browser picks once.
    function wakePhotos(card) {
        card.querySelectorAll('source[data-kk-srcset]').forEach(source => {
            source.srcset = source.dataset.kkSrcset;
            delete source.dataset.kkSrcset;
        });
        card.querySelectorAll('img[data-kk-src]').forEach(img => {
            img.src = img.dataset.kkSrc;
            delete img.dataset.kkSrc;
        });
    }

    document.addEventListener('pointerover', event => {
        if (event.pointerType !== 'mouse' || !(event.target instanceof Element)) return;
        const card = event.target.closest('[data-pcard]');
        if (card) wakePhotos(card);
    }, { passive: true });

    // ---------- Picker ----------
    // data-variants: [[sizeId, colorId, packQuantityId, stock], ...]
    function variantsOf(panel) {
        try { return JSON.parse(panel.dataset.variants || '[]'); } catch { return []; }
    }

    const hasGroup = (panel, group) => !!panel.querySelector(`[data-pcard-group="${group}"]`);

    function selected(panel, group) {
        const input = panel.querySelector(`[data-pcard-group="${group}"] input:checked`);
        return input ? Number(input.value) : null;
    }

    function message(panel, text) {
        const box = panel.querySelector('[data-pcard-msg]');
        if (box) box.textContent = text || '';
    }

    // Grey out what can't be bought with the other choice, and name the chosen colour
    function refresh(panel) {
        const variants = variantsOf(panel);
        const inStock = (size, color) => variants.some(v =>
            v[3] > 0 && (size == null || v[0] === size) && (color == null || v[1] === color));

        const size = selected(panel, 'size');
        const color = selected(panel, 'color');
        panel.querySelectorAll('[data-pcard-group="size"] input').forEach(input => {
            input.disabled = !inStock(Number(input.value), color);
        });
        panel.querySelectorAll('[data-pcard-group="color"] input').forEach(input => {
            input.disabled = !inStock(size, Number(input.value));
        });
        panel.querySelectorAll('input:checked:disabled').forEach(input => { input.checked = false; });

        const name = panel.querySelector('[data-pcard-color-name]');
        if (name) name.textContent = panel.querySelector('[data-pcard-group="color"] input:checked')?.dataset.name || '';
    }

    function openPicker(card, trigger) {
        closePicker({ restoreFocus: false });
        const panel = card.querySelector('[data-pcard-pick]');
        if (!panel) return;

        const sheet = sheetQuery.matches;
        const home = panel.parentElement;
        let scrim = null;
        if (sheet) {
            // On phones the picker is a bottom sheet: moved to <body> so no card or grid can clip or cover it
            scrim = document.createElement('div');
            scrim.className = 'pcard-scrim';
            scrim.addEventListener('click', () => closePicker());
            document.body.append(scrim, panel);
            document.documentElement.classList.add('pcard-locked');
            panel.setAttribute('role', 'dialog');
            panel.setAttribute('aria-modal', 'true');
        }

        panel.hidden = false;
        trigger.setAttribute('aria-expanded', 'true');
        card.classList.add('is-picking');
        open = { card, panel, trigger, home, scrim, sheet };
        message(panel, '');
        refresh(panel);

        const first = panel.querySelector('input:checked:not(:disabled)')
            || panel.querySelector('input:not(:disabled)')
            || panel.querySelector('[data-pcard-add]');
        first?.focus({ preventScroll: true });
    }

    function closePicker({ restoreFocus = true } = {}) {
        if (!open) return;
        const { card, panel, trigger, home, scrim, sheet } = open;
        open = null;

        panel.hidden = true;
        if (sheet) {
            panel.setAttribute('role', 'group');
            panel.removeAttribute('aria-modal');
        }
        if (panel.parentElement !== home) home.append(panel);
        scrim?.remove();
        document.documentElement.classList.remove('pcard-locked');
        trigger.setAttribute('aria-expanded', 'false');
        card.classList.remove('is-picking');
        if (restoreFocus) trigger.focus({ preventScroll: true });
    }

    // ---------- Cart ----------
    async function addToCart(button, item, texts) {
        if (!window.cartManager?.addItem || button.classList.contains('is-loading')) return false;

        const label = button.querySelector('[data-pcard-add-label], .pcard__quick-text');
        const original = label?.textContent;
        button.classList.add('is-loading');
        button.setAttribute('aria-busy', 'true');
        button.disabled = true;

        try {
            await window.cartManager.addItem(Object.assign({ quantity: 1 }, item));
            button.classList.remove('is-loading');
            button.classList.add('is-done');
            if (label) label.textContent = texts.addedText;
            toast(texts.addedText);
            setTimeout(() => {
                button.classList.remove('is-done');
                if (label) label.textContent = original;
                button.disabled = false;
            }, 1600);
            return true;
        } catch (error) {
            button.classList.remove('is-loading');
            button.disabled = false;
            throw error;
        } finally {
            button.removeAttribute('aria-busy');
        }
    }

    async function addFromPicker(panel, button) {
        const card = open?.card;
        if (!card) return;

        const needSize = hasGroup(panel, 'size');
        const needColor = hasGroup(panel, 'color');
        const size = selected(panel, 'size');
        const color = selected(panel, 'color');

        if (needSize && size == null) {
            message(panel, panel.dataset.pickSizeText);
            panel.querySelector('[data-pcard-group="size"] input:not(:disabled)')?.focus();
            return;
        }
        if (needColor && color == null) {
            message(panel, panel.dataset.pickColorText);
            panel.querySelector('[data-pcard-group="color"] input:not(:disabled)')?.focus();
            return;
        }

        const variant = variantsOf(panel).find(v => v[3] > 0 && v[0] === size && v[1] === color);
        if (!variant) {
            message(panel, panel.dataset.errorText);
            return;
        }

        message(panel, '');
        try {
            await addToCart(button, {
                productId: Number(card.dataset.productId),
                sizeId: variant[0],
                colorId: variant[1],
                packQuantityId: variant[2]
            }, panel.dataset);
            setTimeout(() => { if (open?.panel === panel) closePicker(); }, 900);
        } catch (error) {
            message(panel, error.message || panel.dataset.errorText);
        }
    }

    async function addDirect(card, button) {
        const id = name => (button.dataset[name] ? Number(button.dataset[name]) : null);
        try {
            await addToCart(button, {
                productId: Number(card.dataset.productId),
                sizeId: id('sizeId'),
                colorId: id('colorId'),
                packQuantityId: id('packId')
            }, button.dataset);
        } catch (error) {
            toast(error.message || button.dataset.errorText);
        }
    }

    // ---------- Wishlist ----------
    async function toggleWish(button) {
        const card = button.closest('[data-pcard]');
        if (!card || button.classList.contains('is-busy')) return;

        const was = button.getAttribute('aria-pressed') === 'true';
        button.setAttribute('aria-pressed', String(!was));
        button.classList.add('is-busy');
        try {
            const response = await fetch('/Wishlist/Toggle', {
                method: 'POST',
                headers: { 'X-Requested-With': 'XMLHttpRequest' },
                body: new URLSearchParams({ productId: card.dataset.productId })
            });
            const data = await response.json();
            if (!response.ok || !data.success) throw new Error();
            button.setAttribute('aria-pressed', String(!!data.added));
            toast(data.added ? button.dataset.addedText : button.dataset.removedText);
        } catch {
            button.setAttribute('aria-pressed', String(was));
            toast(button.dataset.errorText);
        } finally {
            button.classList.remove('is-busy');
        }
    }

    // ---------- Events ----------
    document.addEventListener('click', event => {
        const target = event.target;

        const quick = target.closest('[data-pcard-quick]');
        if (quick) {
            event.preventDefault();
            const card = quick.closest('[data-pcard]');
            if (quick.dataset.direct === 'true') addDirect(card, quick);
            else if (open?.trigger === quick) closePicker();
            else openPicker(card, quick);
            return;
        }

        const wish = target.closest('button[data-pcard-wish]');
        if (wish) {
            event.preventDefault();
            toggleWish(wish);
            return;
        }

        if (!open) return;
        if (target.closest('[data-pcard-close]')) {
            closePicker();
            return;
        }
        const add = target.closest('[data-pcard-add]');
        if (add && open.panel.contains(add)) {
            addFromPicker(open.panel, add);
            return;
        }
        // A click anywhere else closes the picker without pulling focus back
        if (!open.panel.contains(target) && !(open.scrim && open.scrim === target)) {
            closePicker({ restoreFocus: false });
        }
    });

    document.addEventListener('change', event => {
        const panel = event.target.closest('[data-pcard-pick]');
        if (!panel) return;
        message(panel, '');
        refresh(panel);
    });

    document.addEventListener('keydown', event => {
        if (!open) return;
        if (event.key === 'Escape') {
            event.preventDefault();
            closePicker();
            return;
        }
        // The bottom sheet keeps focus inside until it closes
        if (event.key === 'Tab' && open.sheet) {
            const focusable = [...open.panel.querySelectorAll('button:not(:disabled), input:not(:disabled)')]
                .filter((el, i, all) => el.type !== 'radio' || el.checked || !all.some(o => o.name === el.name && o.checked));
            if (!focusable.length) return;
            const first = focusable[0];
            const last = focusable[focusable.length - 1];
            if (event.shiftKey && document.activeElement === first) {
                event.preventDefault();
                last.focus();
            } else if (!event.shiftKey && document.activeElement === last) {
                event.preventDefault();
                first.focus();
            }
        }
    });

    // Rotating a phone into a wider layout: close the sheet rather than leave it stranded
    sheetQuery.addEventListener('change', () => closePicker({ restoreFocus: false }));
});
