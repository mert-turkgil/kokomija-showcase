// ============================================
// KOKOMIJA - product listing (Views/Product/Index.cshtml, _ListingBody, _ListingItems)
// Without this script the filter form submits and every chip, "clear" and "show more" is a plain link. With it:
// each change fetches only the filters and results (?partial=results) and swaps them in place, the address
// follows (back/forward work), focus stays on the control that was used, and "Pokaż więcej" appends the next
// page of cards. On phones the filter column is a bottom sheet: Filtry opens it, Escape / the scrim / the ✕ / the
// "Pokaż (n)" button close it, and focus returns to the button.
// ============================================

kk.run('listing', root => {
    'use strict';

    const body = root.querySelector('[data-listing-body]');
    const sheetQuery = window.matchMedia('(max-width: 991.98px)');
    let controller = null;
    let sheetOpen = false;
    let opener = null;

    root.classList.add('is-enhanced');

    // ---------- Fetch and swap ----------
    function partialUrl(url, partial) {
        const u = new URL(url, window.location.origin);
        u.searchParams.set('partial', partial);
        return u;
    }

    async function load(url, { push = true } = {}) {
        controller?.abort();
        controller = new AbortController();
        const results = body.querySelector('[data-listing-results]');
        const focusedId = document.activeElement?.id;
        results?.setAttribute('aria-busy', 'true');
        body.classList.add('is-loading');
        try {
            const response = await fetch(partialUrl(url, 'results'), {
                headers: { 'X-Requested-With': 'XMLHttpRequest' },
                signal: controller.signal,
            });
            if (!response.ok) throw new Error(response.status);
            body.innerHTML = await response.text();
            const clean = new URL(url, window.location.origin);
            clean.searchParams.delete('partial');
            if (push) history.pushState({ listing: true }, '', clean);
            else history.replaceState({ listing: true }, '', clean);
            if (sheetOpen) setSheet(true, { focus: false });
            const again = focusedId && document.getElementById(focusedId);
            if (again) again.focus({ preventScroll: true });
        } catch (error) {
            if (error.name === 'AbortError') return;
            window.location.href = url;  // fall back to a normal page load
        } finally {
            body.classList.remove('is-loading');
            body.querySelector('[data-listing-results]')?.removeAttribute('aria-busy');
        }
    }

    function formUrl(form) {
        const params = new URLSearchParams();
        new FormData(form).forEach((value, name) => {
            if (value !== '') params.append(name, value);
        });
        const sort = body.querySelector('[data-listing-sort]');
        if (sort && sort.value) params.set('sort', sort.value);
        const query = params.toString();
        return form.getAttribute('action') + (query ? `?${query}` : '');
    }

    // ---------- Filters ----------
    body.addEventListener('change', event => {
        const form = body.querySelector('[data-listing-form]');
        if (!form) return;
        if (event.target.closest('[data-listing-form]') || event.target.matches('[data-listing-sort]')) {
            load(formUrl(form));
        }
    });

    body.addEventListener('submit', event => {
        if (!event.target.matches('[data-listing-form]')) return;
        event.preventDefault();
        if (sheetOpen) setSheet(false);
        load(formUrl(event.target));
    });

    // Chips, "clear", the empty state's "clear"
    body.addEventListener('click', event => {
        const link = event.target.closest('[data-listing-link]');
        if (link) {
            event.preventDefault();
            load(link.href);
            return;
        }

        const more = event.target.closest('[data-listing-more]');
        if (more) {
            event.preventDefault();
            loadMore(more);
            return;
        }

        if (event.target.closest('[data-listing-open]')) setSheet(true);
        else if (event.target.closest('[data-listing-close]')) setSheet(false);
    });

    // ---------- Show more ----------
    async function loadMore(button) {
        if (button.classList.contains('is-busy')) return;
        button.classList.add('is-busy');
        button.setAttribute('aria-disabled', 'true');
        try {
            const response = await fetch(partialUrl(button.href, 'items'), { headers: { 'X-Requested-With': 'XMLHttpRequest' } });
            if (!response.ok) throw new Error(response.status);
            const grid = body.querySelector('[data-listing-grid]');
            const template = document.createElement('template');
            template.innerHTML = await response.text();
            const meta = template.content.querySelector('[data-listing-meta]');
            meta?.remove();
            const firstNew = template.content.querySelector('.listing__item');
            grid.append(template.content);
            history.replaceState({ listing: true }, '', button.href);

            const shown = body.querySelector('[data-listing-shown]');
            if (meta && shown) shown.textContent = meta.dataset.shown;
            if (meta && meta.dataset.next) {
                button.href = meta.dataset.next;
                button.classList.remove('is-busy');
                button.removeAttribute('aria-disabled');
            } else {
                button.closest('.listing__more')?.remove();
            }
            // Move focus to the first new card's link so keyboard users continue where the list grew
            firstNew?.querySelector('a, button')?.focus({ preventScroll: false });
        } catch {
            window.location.href = button.href;
        }
    }

    // ---------- Phone filter sheet ----------
    function setSheet(open, { focus = true } = {}) {
        const sheet = body.querySelector('[data-listing-sheet]');
        const scrim = body.querySelector('.listing__scrim');
        const toggle = body.querySelector('[data-listing-open]');
        if (!sheet) return;
        if (open && !sheetQuery.matches) return;

        sheetOpen = open;
        sheet.classList.toggle('is-open', open);
        if (scrim) scrim.hidden = !open;
        toggle?.setAttribute('aria-expanded', String(open));
        document.documentElement.classList.toggle('listing-sheet-open', open);
        if (open) {
            sheet.setAttribute('role', 'dialog');
            sheet.setAttribute('aria-modal', 'true');
            if (focus) {
                opener = document.activeElement;
                sheet.querySelector('[data-listing-close]')?.focus();
            }
        } else {
            sheet.removeAttribute('role');
            sheet.removeAttribute('aria-modal');
            (opener && document.contains(opener) ? opener : body.querySelector('[data-listing-open]'))?.focus();
            opener = null;
        }
    }

    document.addEventListener('keydown', event => {
        if (!sheetOpen) return;
        if (event.key === 'Escape') {
            setSheet(false);
            return;
        }
        // Keep Tab inside the open sheet
        if (event.key === 'Tab') {
            const sheet = body.querySelector('[data-listing-sheet]');
            const focusable = [...sheet.querySelectorAll('button, a[href], input:not([disabled]), select')].filter(el => el.offsetParent !== null);
            if (focusable.length === 0) return;
            const first = focusable[0];
            const last = focusable[focusable.length - 1];
            if (event.shiftKey && document.activeElement === first) { event.preventDefault(); last.focus(); }
            else if (!event.shiftKey && document.activeElement === last) { event.preventDefault(); first.focus(); }
        }
    });

    sheetQuery.addEventListener('change', () => { if (sheetOpen) setSheet(false); });

    window.addEventListener('popstate', () => load(window.location.href, { push: false }));
}, { when: '[data-listing]' });
