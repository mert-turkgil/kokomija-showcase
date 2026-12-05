// ============================================
// KOKOMIJA - Site header
// Category menus (hover intent, click, keyboard), search panel, sticky state, cart badge.
// Account, language and mini-cart menus are Bootstrap dropdowns; the mobile drawer is a Bootstrap offcanvas.
// ============================================

kk.run('site-header', function () {
    'use strict';

    const header = document.querySelector('[data-site-header]');
    if (!header) return;

    const OPEN_DELAY = 90;    // ms the pointer must rest on a category before its menu opens
    const CLOSE_DELAY = 240;  // ms of grace when the pointer slips off the menu
    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');

    // ---------- Category menus ----------
    const items = Array.from(header.querySelectorAll('[data-cat-item]'))
        .filter(item => item.querySelector('[data-cat-menu]'));
    let openItem = null;

    function placeMenu(menu) {
        // Keep the panel inside the viewport when its category sits near an edge
        menu.style.setProperty('--menu-shift', '0px');
        const rect = menu.getBoundingClientRect();
        const gutter = 12;
        const overflowRight = rect.right - (document.documentElement.clientWidth - gutter);
        const overflowLeft = gutter - rect.left;
        if (overflowRight > 0) menu.style.setProperty('--menu-shift', `${-overflowRight}px`);
        else if (overflowLeft > 0) menu.style.setProperty('--menu-shift', `${overflowLeft}px`);
    }

    function setOpen(item, open, opts = {}) {
        const toggle = item.querySelector('[data-cat-toggle]');
        const menu = item.querySelector('[data-cat-menu]');
        if (open) {
            if (openItem && openItem !== item) setOpen(openItem, false);
            closeBootstrapDropdowns();
            placeMenu(menu);
            item.classList.add('is-open');
            item.dataset.openedBy = opts.by || 'click';
            toggle.setAttribute('aria-expanded', 'true');
            openItem = item;
            if (opts.focusFirst) menu.querySelector('a')?.focus();
        } else {
            item.classList.remove('is-open');
            toggle.setAttribute('aria-expanded', 'false');
            if (openItem === item) openItem = null;
        }
    }

    items.forEach(item => {
        const toggle = item.querySelector('[data-cat-toggle]');
        const menu = item.querySelector('[data-cat-menu]');
        let timer;

        item.addEventListener('pointerenter', e => {
            if (e.pointerType !== 'mouse') return;
            clearTimeout(timer);
            // Moving straight from one open menu to the next feels instant
            timer = setTimeout(() => setOpen(item, true, { by: 'hover' }), openItem ? 0 : OPEN_DELAY);
        });
        item.addEventListener('pointerleave', e => {
            if (e.pointerType !== 'mouse') return;
            clearTimeout(timer);
            timer = setTimeout(() => setOpen(item, false), CLOSE_DELAY);
        });

        toggle.addEventListener('click', () => {
            clearTimeout(timer);
            const isOpen = item.classList.contains('is-open');
            // A click right after hover-open keeps the menu open instead of snapping it shut
            if (isOpen && item.dataset.openedBy === 'hover') {
                item.dataset.openedBy = 'click';
                return;
            }
            setOpen(item, !isOpen);
        });

        toggle.addEventListener('keydown', e => {
            if (e.key === 'ArrowDown') {
                e.preventDefault();
                e.stopPropagation(); // the item handler below would move focus one link further
                setOpen(item, true, { focusFirst: true });
            }
        });

        item.addEventListener('keydown', e => {
            if (e.key === 'Escape' && item.classList.contains('is-open')) {
                setOpen(item, false);
                toggle.focus();
                return;
            }
            if (!menu.contains(document.activeElement) || (e.key !== 'ArrowDown' && e.key !== 'ArrowUp')) return;
            e.preventDefault();
            const links = Array.from(menu.querySelectorAll('a'));
            const index = links.indexOf(document.activeElement);
            const next = e.key === 'ArrowDown' ? Math.min(index + 1, links.length - 1) : index - 1;
            if (next < 0) toggle.focus(); else links[next].focus();
        });

        item.addEventListener('focusout', e => {
            if (!item.contains(e.relatedTarget)) setOpen(item, false);
        });
    });

    document.addEventListener('click', e => {
        if (openItem && !openItem.contains(e.target)) setOpen(openItem, false);
    });

    // Opening the account, language or cart menu closes any open category menu, and the reverse
    function closeBootstrapDropdowns() {
        window.kkMenus?.closeDropdowns();   // js/menus.js
    }
    header.addEventListener('show.bs.dropdown', () => {
        if (openItem) setOpen(openItem, false);
        closeSearch(false);
    });

    // ---------- Search panel ----------
    const panel = header.querySelector('[data-search-panel]');
    const searchTriggers = header.querySelectorAll('[data-search-open]');
    const searchInput = panel?.querySelector('input[type="search"]');
    let lastTrigger = null;
    let hideTimer;

    function openSearch(trigger) {
        if (!panel) return;
        clearTimeout(hideTimer);
        lastTrigger = trigger || lastTrigger;
        if (openItem) setOpen(openItem, false);
        closeBootstrapDropdowns();
        panel.hidden = false;
        requestAnimationFrame(() => panel.classList.add('is-open'));
        searchTriggers.forEach(t => t.setAttribute('aria-expanded', 'true'));
        searchInput?.focus({ preventScroll: true });
    }

    function closeSearch(returnFocus) {
        if (!panel || panel.hidden) return;
        panel.classList.remove('is-open');
        searchTriggers.forEach(t => t.setAttribute('aria-expanded', 'false'));
        // Hide after the fade so the panel leaves the tab order; no transition to wait for in reduced motion
        hideTimer = setTimeout(() => { panel.hidden = true; }, reducedMotion.matches ? 0 : 260);
        if (returnFocus) lastTrigger?.focus();
    }

    searchTriggers.forEach(trigger => {
        trigger.addEventListener('click', e => {
            if (!panel) return; // no panel: the link opens the search page
            e.preventDefault();
            if (panel.hidden || !panel.classList.contains('is-open')) openSearch(trigger); else closeSearch(true);
        });
    });
    panel?.querySelector('[data-search-close]')?.addEventListener('click', () => closeSearch(true));
    panel?.addEventListener('keydown', e => {
        if (e.key === 'Escape') closeSearch(true);
    });
    document.addEventListener('click', e => {
        if (panel && !panel.hidden && !header.contains(e.target)) closeSearch(false);
    });
    document.getElementById('siteDrawer')?.addEventListener('show.bs.offcanvas', () => closeSearch(false));

    // ---------- Sticky header ----------
    // The utility bar scrolls away (sticky top = minus its height); the category bar stays and gets a shadow.
    const utility = header.querySelector('.utility-bar');
    function measureUtility() {
        const h = utility && utility.offsetParent !== null ? utility.offsetHeight : 0;
        header.style.setProperty('--kk-utility-h', `${h}px`);
        return h;
    }
    let utilityHeight = measureUtility();
    if ('ResizeObserver' in window && utility) {
        new ResizeObserver(() => { utilityHeight = measureUtility(); }).observe(utility);
    }

    let ticking = false;
    function updateStuck() {
        header.classList.toggle('is-stuck', window.scrollY > utilityHeight + 4);
        ticking = false;
    }
    window.addEventListener('scroll', () => {
        if (!ticking) {
            ticking = true;
            requestAnimationFrame(updateStuck);
        }
    }, { passive: true });
    updateStuck();

    // ---------- Retail / business price switch ----------
    // A plain form (works without JS); here it posts in the background, then reloads so every price on the
    // page switches, and the confirmation is shown after the reload.
    const TOAST_KEY = 'kokomija-toast';
    document.querySelectorAll('[data-business-toggle]').forEach(form => {
        form.addEventListener('submit', async e => {
            e.preventDefault();
            form.querySelectorAll('button').forEach(b => { b.disabled = true; });
            form.classList.add('is-loading');
            try {
                const response = await fetch(form.action, {
                    method: 'POST',
                    body: new FormData(form), // antiforgery token
                    headers: { 'X-Requested-With': 'XMLHttpRequest' }
                });
                const data = await response.json();
                if (data.message) {
                    try { sessionStorage.setItem(TOAST_KEY, data.message); } catch (err) { /* storage blocked */ }
                }
                window.location.reload();
            } catch (err) {
                // Network trouble: fall back to the normal form post
                form.submit();
            }
        });
    });

    // One toast at a time; other scripts (product cards, the assistant) use it through window.kkToast
    let currentToast = null;
    function showToast(message) {
        currentToast?.remove();
        const toast = document.createElement('div');
        toast.className = 'kk-toast';
        toast.setAttribute('role', 'status');
        toast.textContent = message;
        document.body.appendChild(toast);
        currentToast = toast;
        requestAnimationFrame(() => toast.classList.add('is-visible'));
        setTimeout(() => {
            toast.classList.remove('is-visible');
            setTimeout(() => {
                toast.remove();
                if (currentToast === toast) currentToast = null;
            }, 400);
        }, 4000);
    }
    window.kkToast = showToast;

    try {
        const pending = sessionStorage.getItem(TOAST_KEY);
        if (pending) {
            sessionStorage.removeItem(TOAST_KEY);
            showToast(pending);
        }
    } catch (err) { /* storage blocked */ }

    // ---------- Cart badge bump ----------
    // cart.js dispatches cart:count whenever it refreshes the count
    let lastCount = null;
    window.addEventListener('cart:count', e => {
        const count = e.detail?.count ?? 0;
        if (lastCount !== null && count > lastCount && !reducedMotion.matches) {
            document.querySelectorAll('.cart-badge').forEach(badge => {
                badge.classList.remove('is-bumping');
                void badge.offsetWidth; // restart the animation
                badge.classList.add('is-bumping');
            });
        }
        lastCount = count;
    });
}, { when: '[data-site-header]' });
