// ============================================
// KOKOMIJA - cart page (Views/Cart/Index.cshtml, _CartBody)
// Every change (quantity, remove, delivery option, coupon) goes to the cart API, then the lines and the summary
// are fetched again (?partial=body) and swapped in place, so the page always shows what the server will charge.
// Removing a line offers "Cofnij" for a few seconds. "Przejdź do kasy" opens the Stripe page the server prepares.
// The header badge follows through cartManager (js/cart.js).
// ============================================

kk.run('cart-page', root => {
    'use strict';

    const body = root.querySelector('[data-cart-body]');
    const toast = root.querySelector('[data-cart-toast]');
    let undoLine = null;
    let toastTimer = 0;
    let busy = false;

    // A photo that fails to load gives way to the sewn placeholder (also for photos that failed before this ran)
    function placeholder(img) {
        img.closest('.cart-line__media')?.classList.add('cart-line__media--empty');
        img.remove();
    }
    const checkPhotos = () => body.querySelectorAll('.cart-line__media img').forEach(img => {
        if (img.complete && img.naturalWidth === 0) placeholder(img);
    });
    document.addEventListener('error', event => {
        if (event.target instanceof HTMLImageElement && event.target.closest('.cart-line__media')) placeholder(event.target);
    }, true);
    checkPhotos();

    const post = (url, data) => fetch(url, {
        method: 'POST',
        headers: { 'Content-Type': 'application/json', 'X-Requested-With': 'XMLHttpRequest' },
        body: JSON.stringify(data ?? {}),
    }).then(response => response.json());

    function lineData(line) {
        const id = name => (line.dataset[name] ? Number(line.dataset[name]) : null);
        return { productId: id('product'), sizeId: id('size'), colorId: id('color'), packQuantityId: id('pack'), quantity: id('quantity') };
    }

    function lineKey(line) {
        return ['product', 'size', 'color', 'pack'].map(k => line.dataset[k] || '').join('-');
    }

    // Swap the lines and summary; put focus back on the same control of the same line when it still exists
    async function refresh(focus) {
        const response = await fetch('/Cart?partial=body', { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
        if (!response.ok) { window.location.reload(); return; }
        body.innerHTML = await response.text();
        checkPhotos();
        window.cartManager?.updateCartCount?.();
        if (!focus) return;
        const line = focus.key && [...body.querySelectorAll('[data-cart-line]')].find(l => lineKey(l) === focus.key);
        const target = (line || body).querySelector(focus.selector) || body.querySelector('[data-cart-checkout]');
        target?.focus({ preventScroll: true });
    }

    async function run(action, focus) {
        if (busy) return;
        busy = true;
        body.classList.add('is-busy');
        try {
            const result = await action();
            if (result && result.success === false) return result;
            await refresh(focus);
            return result;
        } catch {
            window.location.reload();
        } finally {
            busy = false;
            body.classList.remove('is-busy');
        }
    }

    // ---------- Quantity and remove ----------
    body.addEventListener('click', event => {
        const step = event.target.closest('[data-cart-step]');
        if (step) {
            const line = step.closest('[data-cart-line]');
            const data = lineData(line);
            data.quantity = Math.max(1, data.quantity + Number(step.dataset.cartStep));
            run(() => post('/Cart/api/update-quantity', data), { key: lineKey(line), selector: `[data-cart-step="${step.dataset.cartStep}"]` });
            return;
        }

        const remove = event.target.closest('[data-cart-remove]');
        if (remove) {
            const line = remove.closest('[data-cart-line]');
            undoLine = { ...lineData(line), name: line.dataset.name };
            run(() => post('/Cart/api/remove', undoLine), { selector: '[data-cart-remove]' }).then(result => {
                if (!result || result.success !== false) showToast(undoLine.name);
            });
            return;
        }

        if (event.target.closest('[data-cart-coupon-remove]')) {
            run(() => post('/Cart/api/remove-coupon'), { selector: '#cart-coupon' });
            return;
        }

        const apply = event.target.closest('.apply-coupon-btn');
        if (apply) {
            applyCoupon(apply.dataset.coupon);
            return;
        }

        const checkout = event.target.closest('[data-cart-checkout]');
        if (checkout) startCheckout(checkout);
    });

    // ---------- Delivery option ----------
    body.addEventListener('change', event => {
        if (!event.target.matches('[data-cart-shipping]')) return;
        run(() => post('/Cart/api/update-shipping', { shippingOption: event.target.value }), { selector: `[data-cart-shipping][value="${event.target.value}"]` });
    });

    // ---------- Coupon ----------
    body.addEventListener('submit', event => {
        if (!event.target.matches('[data-cart-coupon-form]')) return;
        event.preventDefault();
        const code = event.target.elements.code.value.trim();
        if (code) applyCoupon(code);
    });

    async function applyCoupon(code) {
        const result = await run(() => post('/Cart/api/apply-coupon', { couponCode: code }), { selector: '[data-cart-coupon-remove]' });
        if (result && result.success === false) {
            const error = body.querySelector('[data-cart-coupon-error]');
            const input = body.querySelector('#cart-coupon');
            if (input) { input.value = code; input.setAttribute('aria-invalid', 'true'); input.focus(); }
            if (error) { error.textContent = result.message; error.hidden = false; }
        }
    }

    // ---------- Undo ----------
    function showToast(name) {
        if (!toast) return;
        toast.querySelector('[data-cart-toast-text]').textContent = toast.dataset.template
            ? toast.dataset.template.replace('{0}', name) : name;
        toast.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(hideToast, 6000);
    }

    function hideToast() {
        if (toast) toast.hidden = true;
        undoLine = null;
    }

    toast?.querySelector('[data-cart-undo]')?.addEventListener('click', () => {
        if (!undoLine) return;
        const line = undoLine;
        hideToast();
        run(() => post('/Cart/api/add', line));
    });

    // ---------- Checkout ----------
    async function startCheckout(button) {
        if (button.disabled || button.classList.contains('is-busy')) return;
        const buttons = [...body.querySelectorAll('[data-cart-checkout]')];
        const error = body.querySelector('[data-cart-checkout-error]');
        const setBusy = on => buttons.forEach(b => {
            const label = b.querySelector('[data-cart-checkout-label]');
            if (on) {
                b.dataset.label = label?.textContent ?? '';
                if (label && b.dataset.busyLabel) label.textContent = b.dataset.busyLabel;
            } else if (label && b.dataset.label) {
                label.textContent = b.dataset.label;
            }
            b.classList.toggle('is-busy', on);
            b.toggleAttribute('aria-disabled', on);
        });

        setBusy(true);
        if (error) error.hidden = true;
        try {
            const result = await post('/Checkout/CreateCheckoutSession');
            if (result.success && result.url) {
                window.location.assign(result.url);  // the button stays busy while the payment page opens
                return;
            }
            throw new Error(result.message || '');
        } catch (e) {
            setBusy(false);
            if (error) {
                error.textContent = e.message || error.dataset.fallback;
                error.hidden = false;
                error.scrollIntoView({ block: 'nearest' });
            }
        }
    }
}, { when: '[data-cart]' });
