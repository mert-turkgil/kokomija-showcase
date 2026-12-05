// ============================================
// KOKOMIJA - Product page (Views/Product/Details.cshtml)
//  - gallery: a native scroll-snap strip (swipe), arrows, thumbnails, keyboard arrows, full-screen zoom
//    (viewerjs); choosing a colour shows that colour's first photo when the photos are tagged;
//  - size × colour picker over data-variants ([sizeId, colorId, packQuantityId, stock, sku]): sold-out
//    combinations greyed out, stock line, SKU, quantity capped at the stock;
//  - add to cart through cartManager.addItem, wishlist heart, share, size guide dialog, review form;
//  - a sticky "Add to cart" bar on phones once the main button scrolls away.
// ============================================

kk.run('product-page', function () {
    'use strict';

    const page = document.querySelector('[data-pp]');
    if (!page) return;

    const productId = Number(page.dataset.productId);
    const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const toast = message => { if (message && window.kkToast) window.kkToast(message); };
    let variants = [];
    try { variants = JSON.parse(page.dataset.variants || '[]'); } catch { variants = []; }

    // ---------- Gallery ----------
    const track = page.querySelector('[data-pp-track]');
    let showPhoto = () => {};
    if (track) {
        const slides = [...track.children];
        const thumbs = [...page.querySelectorAll('[data-pp-thumb]')];
        const counter = page.querySelector('[data-pp-current]');
        let index = 0;

        const mark = i => {
            index = i;
            thumbs.forEach((thumb, n) => thumb.setAttribute('aria-current', String(n === i)));
            if (counter) counter.textContent = String(i + 1);
        };
        showPhoto = (i, smooth = true) => {
            const target = (i + slides.length) % slides.length;
            track.scrollTo({ left: slides[target].offsetLeft, behavior: smooth && !reduceMotion ? 'smooth' : 'auto' });
            mark(target);
        };

        // Swiping moves the strip: follow it
        let frame = 0;
        track.addEventListener('scroll', () => {
            cancelAnimationFrame(frame);
            frame = requestAnimationFrame(() => {
                const i = Math.round(track.scrollLeft / Math.max(1, track.clientWidth));
                if (i !== index && slides[i]) mark(i);
            });
        }, { passive: true });

        thumbs.forEach(thumb => thumb.addEventListener('click', () => showPhoto(Number(thumb.dataset.ppThumb))));
        page.querySelector('[data-pp-prev]')?.addEventListener('click', () => showPhoto(index - 1));
        page.querySelector('[data-pp-next]')?.addEventListener('click', () => showPhoto(index + 1));
        track.addEventListener('keydown', event => {
            if (event.key === 'ArrowLeft') { event.preventDefault(); showPhoto(index - 1); }
            if (event.key === 'ArrowRight') { event.preventDefault(); showPhoto(index + 1); }
        });

        // Full-screen zoom: viewerjs and the full photos load on the first zoom, then the viewer is built once
        const viewerSource = page.querySelector('[data-pp-viewer]');
        let viewer = null;
        let viewerLoading = null;
        function loadViewer() {
            if (typeof Viewer !== 'undefined') return Promise.resolve();
            viewerLoading = viewerLoading || new Promise((resolve, reject) => {
                const style = document.createElement('link');
                style.rel = 'stylesheet';
                style.href = viewerSource.dataset.viewerCss;
                document.head.appendChild(style);
                const script = document.createElement('script');
                script.src = viewerSource.dataset.viewerJs;
                script.onload = resolve;
                script.onerror = () => { viewerLoading = null; reject(); };
                document.head.appendChild(script);
            });
            return viewerLoading;
        }
        page.querySelectorAll('[data-pp-zoom]').forEach(button => button.addEventListener('click', async () => {
            if (!viewerSource) return;
            try {
                await loadViewer();
            } catch {
                return;   // offline or blocked: the photo stays where it is
            }
            viewerSource.querySelectorAll('img[data-src]').forEach(img => {
                img.src = img.dataset.src;
                img.removeAttribute('data-src');
            });
            viewer = viewer || new Viewer(viewerSource, {
                navbar: slides.length > 1,
                title: false,
                transition: !reduceMotion,
                toolbar: { zoomIn: 1, zoomOut: 1, oneToOne: 1, reset: 1, prev: slides.length > 1, play: 0, next: slides.length > 1, rotateLeft: 0, rotateRight: 0, flipHorizontal: 0, flipVertical: 0 }
            });
            viewer.view(Number(button.dataset.ppZoom));
        }));

        page.addEventListener('pp:color', event => {
            const i = slides.findIndex(slide => slide.dataset.colorId === String(event.detail));
            if (i >= 0 && i !== index) showPhoto(i);
        });
    }

    // ---------- Size × colour × stock ----------
    const form = page.querySelector('[data-pp-buy]');
    if (!form) return;

    const texts = form.dataset;
    const groups = {
        size: form.querySelector('[data-pp-group="size"]'),
        color: form.querySelector('[data-pp-group="color"]')
    };
    const stockLine = form.querySelector('[data-pp-stock]');
    const colorName = form.querySelector('[data-pp-color-name]');
    const sku = page.querySelector('[data-pp-sku]');
    const qtyInput = form.querySelector('[data-pp-qty-input]');
    const addButton = form.querySelector('[data-pp-add]');
    const addLabel = form.querySelector('[data-pp-add-label]');
    const message = form.querySelector('[data-pp-msg]');
    const minQty = Number(qtyInput?.min) || 1;

    const selected = group => {
        const input = groups[group]?.querySelector('input:checked');
        return input ? Number(input.value) : null;
    };
    const inStock = (size, color) => variants.some(v =>
        v[3] > 0 && (size == null || v[0] === size) && (color == null || v[1] === color));

    // The chosen variant, or null while a choice is missing
    function chosen() {
        const size = selected('size');
        const color = selected('color');
        if ((groups.size && size == null) || (groups.color && color == null)) return null;
        return variants.find(v => v[0] === size && v[1] === color) || null;
    }

    function setStock(state, text) {
        stockLine.dataset.state = state;
        stockLine.textContent = text;
    }

    function maxQty(variant) {
        return variant ? Math.max(minQty, Math.min(99, variant[3])) : 99;
    }

    function refresh() {
        const size = selected('size');
        const color = selected('color');
        groups.size?.querySelectorAll('input').forEach(input => { input.disabled = !inStock(Number(input.value), color); });
        groups.color?.querySelectorAll('input').forEach(input => { input.disabled = !inStock(size, Number(input.value)); });
        form.querySelectorAll('input[type=radio]:checked:disabled').forEach(input => { input.checked = false; });

        const colourInput = groups.color?.querySelector('input:checked');
        if (colorName) colorName.textContent = colourInput ? colourInput.dataset.name : '';

        const variant = chosen();
        if (!variant) {
            const missingSize = groups.size && selected('size') == null;
            const missingColor = groups.color && selected('color') == null;
            setStock('pick', missingSize && missingColor ? texts.pickBoth : missingSize ? texts.pickSize : texts.pickColor);
        } else if (variant[3] <= 0) {
            setStock('out', texts.soldOut);
        } else if (variant[3] <= 5) {
            setStock('low', (texts.lowStock || '').replace('{0}', variant[3]));
        } else {
            setStock('ok', texts.inStock);
        }

        if (sku) sku.textContent = variant && variant[4] ? variant[4] : sku.dataset.empty;
        if (qtyInput) {
            qtyInput.max = String(maxQty(variant));
            if (Number(qtyInput.value) > maxQty(variant)) qtyInput.value = String(maxQty(variant));
        }
    }

    form.addEventListener('change', event => {
        if (event.target.name === 'color') page.dispatchEvent(new CustomEvent('pp:color', { detail: event.target.value }));
        if (event.target.type === 'radio') {
            message.textContent = '';
            refresh();
        }
    });

    // ---------- Quantity ----------
    form.querySelectorAll('[data-pp-qty]').forEach(button => button.addEventListener('click', () => {
        const step = Number(button.dataset.ppQty);
        const next = Math.min(maxQty(chosen()), Math.max(minQty, (Number(qtyInput.value) || minQty) + step));
        qtyInput.value = String(next);
    }));
    qtyInput?.addEventListener('change', () => {
        const value = Math.round(Number(qtyInput.value) || minQty);
        qtyInput.value = String(Math.min(maxQty(chosen()), Math.max(minQty, value)));
    });

    // ---------- Add to cart ----------
    function focusMissing() {
        const group = (groups.color && selected('color') == null) ? groups.color : groups.size;
        group?.querySelector('input:not(:disabled)')?.focus();
        group?.scrollIntoView({ block: 'center', behavior: reduceMotion ? 'auto' : 'smooth' });
    }

    form.addEventListener('submit', async event => {
        event.preventDefault();
        if (!addButton || addButton.classList.contains('is-loading')) return;

        const variant = chosen();
        if (!variant) {
            message.textContent = stockLine.textContent;
            focusMissing();
            return;
        }
        if (variant[3] <= 0) {
            message.textContent = texts.soldOut;
            return;
        }
        const quantity = Math.max(minQty, Number(qtyInput?.value) || minQty);
        if (quantity > variant[3]) {
            message.textContent = (texts.maxStock || '').replace('{0}', variant[3]);
            return;
        }

        message.textContent = '';
        const idle = addLabel.textContent;
        addButton.classList.add('is-loading');
        addButton.setAttribute('aria-busy', 'true');
        try {
            await window.cartManager.addItem({ productId, sizeId: variant[0], colorId: variant[1], packQuantityId: variant[2], quantity });
            addButton.classList.remove('is-loading');
            addButton.classList.add('is-done');
            addLabel.textContent = texts.added;
            toast(texts.added);
            setTimeout(() => {
                addButton.classList.remove('is-done');
                addLabel.textContent = idle;
            }, 1800);
        } catch (error) {
            addButton.classList.remove('is-loading');
            message.textContent = error.message || texts.error;
        } finally {
            addButton.removeAttribute('aria-busy');
        }
    });

    // ---------- Wishlist ----------
    const wish = form.querySelector('button[data-pp-wish]');
    wish?.addEventListener('click', async () => {
        if (wish.classList.contains('is-busy')) return;
        const was = wish.getAttribute('aria-pressed') === 'true';
        const setState = on => {
            wish.setAttribute('aria-pressed', String(on));
            wish.setAttribute('aria-label', on ? texts.wishRemove : texts.wishAdd);
        };
        setState(!was);
        wish.classList.add('is-busy');
        try {
            const response = await fetch('/Wishlist/Toggle', {
                method: 'POST',
                headers: { 'X-Requested-With': 'XMLHttpRequest' },
                body: new URLSearchParams({ productId: String(productId) })
            });
            const data = await response.json();
            if (!response.ok || !data.success) throw new Error();
            setState(!!data.added);
            toast(data.added ? texts.wishAdded : texts.wishRemoved);
        } catch {
            setState(was);
            toast(texts.wishError);
        } finally {
            wish.classList.remove('is-busy');
        }
    });

    // ---------- Share ----------
    page.querySelector('[data-pp-share]')?.addEventListener('click', async event => {
        const button = event.currentTarget;
        const url = button.dataset.url;
        if (navigator.share && window.matchMedia('(pointer: coarse)').matches) {
            try { await navigator.share({ title: button.dataset.title, url }); } catch { /* the shopper closed the sheet */ }
            return;
        }
        try {
            await navigator.clipboard.writeText(url);
            toast(button.dataset.copied);
        } catch { /* clipboard blocked */ }
    });

    // ---------- Size guide ----------
    const guide = page.querySelector('[data-pp-guide]');
    if (guide) {
        page.querySelector('[data-pp-guide-open]')?.addEventListener('click', () => guide.showModal());
        guide.querySelector('[data-pp-guide-close]')?.addEventListener('click', () => guide.close());
        guide.addEventListener('click', event => { if (event.target === guide) guide.close(); });
    }

    // ---------- Sticky bar (phones) ----------
    const sticky = page.querySelector('[data-pp-sticky]');
    if (sticky && addButton && 'IntersectionObserver' in window) {
        const stickyButton = sticky.querySelector('[data-pp-sticky-add]');
        new IntersectionObserver(([entry]) => {
            // Show it only once the main button has scrolled up out of view
            const show = !entry.isIntersecting && entry.boundingClientRect.top < 0;
            sticky.classList.toggle('is-visible', show);
            sticky.setAttribute('aria-hidden', String(!show));
            stickyButton.tabIndex = show ? 0 : -1;
        }).observe(addButton);
        stickyButton.addEventListener('click', () => {
            if (chosen()) {
                form.requestSubmit();
            } else {
                message.textContent = stockLine.textContent;
                focusMissing();
            }
        });
    }

    // ---------- Review form ----------
    const reviewForm = page.querySelector('[data-pp-review]');
    reviewForm?.addEventListener('submit', async event => {
        event.preventDefault();
        const out = reviewForm.querySelector('[data-pp-review-msg]');
        const submit = reviewForm.querySelector('[data-pp-review-submit]');
        const rating = Number(reviewForm.querySelector('input[name=rating]:checked')?.value || 0);
        const comment = reviewForm.querySelector('textarea').value.trim();
        out.classList.remove('is-ok');
        if (!rating) { out.textContent = reviewForm.dataset.pickRating; return; }
        if (comment.length < 3) { out.textContent = reviewForm.dataset.writeSomething; return; }

        submit.classList.add('is-loading');
        submit.disabled = true;
        try {
            const response = await fetch('/Review/Create', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ productId, rating, comment })
            });
            const data = await response.json();
            out.textContent = data.message || '';
            if (data.success) {
                out.classList.add('is-ok');
                reviewForm.reset();
                setTimeout(() => window.location.reload(), 1500);
            }
        } catch {
            out.textContent = reviewForm.dataset.error;
        } finally {
            submit.classList.remove('is-loading');
            submit.disabled = false;
        }
    });

    // A link to one size and colour (?size=…&color=…, the variant links search engines are given) arrives with them chosen
    const wanted = new URLSearchParams(window.location.search);
    ['size', 'color'].forEach(group => {
        const value = wanted.get(group);
        const input = value && groups[group]?.querySelector(`input[value="${CSS.escape(value)}"]`);
        if (!input) return;
        input.checked = true;
        if (group === 'color') page.dispatchEvent(new CustomEvent('pp:color', { detail: input.value }));
    });

    // A product with nothing in stock keeps the page's own "sold out" line
    if (variants.some(v => v[3] > 0)) refresh();
    else stockLine.dataset.state = 'out';
}, { when: '[data-pp]' });
