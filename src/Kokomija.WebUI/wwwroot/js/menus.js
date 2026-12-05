// ============================================
// KOKOMIJA - The header's menus and the phone drawer, in place of Bootstrap's 78 KB script (phase 9.3).
// It reads Bootstrap's own attributes, so the markup stays as it was:
// - data-bs-toggle="dropdown": the next .dropdown-menu opens under its button (data-bs-offset="x,y" sets the gap,
//   data-bs-auto-close="outside" keeps it open for clicks inside). Esc, a click elsewhere or another menu closes it;
//   arrow keys move through its links.
// - data-bs-toggle="offcanvas" + data-bs-target: the drawer slides in over a backdrop, the page behind stops
//   scrolling, Tab stays inside, Esc / the backdrop / data-bs-dismiss="offcanvas" close it and focus returns.
// The same events Bootstrap sent are sent (show.bs.dropdown, show.bs.offcanvas, hidden.bs.offcanvas), and
// window.kkMenus.closeDropdowns() closes every open menu. Styles: Bootstrap's dropdown and offcanvas parts in shop.css.
// ============================================

(function () {
    'use strict';

    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)');
    const focusable = 'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

    // ---------- Dropdowns ----------
    const menuOf = toggle => toggle.parentElement?.querySelector(':scope > .dropdown-menu');
    const openToggles = () => document.querySelectorAll('[data-bs-toggle="dropdown"].show');

    function showDropdown(toggle) {
        const menu = menuOf(toggle);
        if (!menu || toggle.classList.contains('show')) return;
        const event = new CustomEvent('show.bs.dropdown', { bubbles: true, cancelable: true });
        if (!toggle.dispatchEvent(event)) return;

        closeDropdowns(toggle);
        const gap = Number((toggle.dataset.bsOffset || '').split(',')[1]);
        if (!Number.isNaN(gap) && toggle.dataset.bsOffset) menu.style.setProperty('--bs-dropdown-spacer', gap + 'px');
        menu.setAttribute('data-bs-popper', 'static');
        toggle.classList.add('show');
        menu.classList.add('show');
        toggle.setAttribute('aria-expanded', 'true');
    }

    function hideDropdown(toggle, returnFocus) {
        const menu = menuOf(toggle);
        if (!toggle.classList.contains('show')) return;
        toggle.classList.remove('show');
        menu?.classList.remove('show');
        toggle.setAttribute('aria-expanded', 'false');
        if (returnFocus) toggle.focus();
    }

    function closeDropdowns(except) {
        openToggles().forEach(toggle => { if (toggle !== except) hideDropdown(toggle, false); });
    }

    function items(menu) {
        return [...menu.querySelectorAll('.dropdown-item, ' + focusable)].filter(el => el.offsetParent !== null);
    }

    document.addEventListener('click', e => {
        const toggle = e.target.closest('[data-bs-toggle="dropdown"]');
        if (toggle) {
            e.preventDefault();
            if (toggle.classList.contains('show')) hideDropdown(toggle, false); else showDropdown(toggle);
            return;
        }
        openToggles().forEach(open => {
            const menu = menuOf(open);
            const inside = menu?.contains(e.target);
            // A click inside keeps an "outside" menu open; a link chosen in any other menu closes it
            if (inside && open.dataset.bsAutoClose === 'outside') return;
            if (inside && !e.target.closest('a, button')) return;
            hideDropdown(open, false);
        });
    });

    document.addEventListener('keydown', e => {
        const open = document.querySelector('[data-bs-toggle="dropdown"].show');
        const onToggle = e.target.closest?.('[data-bs-toggle="dropdown"]');

        if (e.key === 'Escape' && open) {
            hideDropdown(open, true);
            return;
        }
        if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;

        if (onToggle) {
            e.preventDefault();
            showDropdown(onToggle);
            const list = items(menuOf(onToggle));
            (e.key === 'ArrowDown' ? list[0] : list[list.length - 1])?.focus();
            return;
        }
        const menu = e.target.closest?.('.dropdown-menu.show');
        if (!menu) return;
        e.preventDefault();
        const list = items(menu);
        const i = list.indexOf(document.activeElement);
        const next = e.key === 'ArrowDown' ? Math.min(list.length - 1, i + 1) : Math.max(0, i - 1);
        list[next]?.focus();
    });

    // ---------- The drawer (offcanvas) ----------
    let drawer = null;
    let opener = null;
    let backdrop = null;

    function afterTransition(el, done) {
        if (reducedMotion.matches) { done(); return; }
        let finished = false;
        const finish = () => { if (!finished) { finished = true; done(); } };
        el.addEventListener('transitionend', finish, { once: true });
        setTimeout(finish, 400);
    }

    function showDrawer(target, from) {
        if (!target || drawer) return;
        if (!target.dispatchEvent(new CustomEvent('show.bs.offcanvas', { bubbles: true, cancelable: true }))) return;
        closeDropdowns();
        drawer = target;
        opener = from;

        backdrop = document.createElement('div');
        backdrop.className = 'offcanvas-backdrop fade';
        backdrop.addEventListener('click', hideDrawer);
        document.body.appendChild(backdrop);

        // The page behind keeps its width when its scrollbar goes
        const scrollbar = window.innerWidth - document.documentElement.clientWidth;
        document.body.style.overflow = 'hidden';
        if (scrollbar > 0) document.body.style.paddingRight = scrollbar + 'px';

        target.setAttribute('aria-modal', 'true');
        target.setAttribute('role', 'dialog');
        // One layout read between "hidden" and "shown" starts the slide and the fade. Not requestAnimationFrame: it doesn't
        // run in a background tab, and the drawer would stay shut while the page behind is already locked.
        void backdrop.offsetWidth;
        target.classList.add('showing');
        backdrop.classList.add('show');
        target.classList.add('show');
        afterTransition(target, () => target.classList.remove('showing'));
        target.focus({ preventScroll: true });
        from?.setAttribute('aria-expanded', 'true');
    }

    function hideDrawer() {
        const target = drawer;
        if (!target) return;
        drawer = null;
        target.classList.add('hiding');
        target.classList.remove('show');
        backdrop?.classList.remove('show');
        const gone = backdrop;
        backdrop = null;
        afterTransition(target, () => {
            target.classList.remove('hiding');
            target.removeAttribute('aria-modal');
            target.removeAttribute('role');
            gone?.remove();
            document.body.style.overflow = '';
            document.body.style.paddingRight = '';
            target.dispatchEvent(new CustomEvent('hidden.bs.offcanvas', { bubbles: true }));
        });
        opener?.setAttribute('aria-expanded', 'false');
        opener?.focus({ preventScroll: true });
        opener = null;
    }

    document.addEventListener('click', e => {
        const toggle = e.target.closest('[data-bs-toggle="offcanvas"]');
        if (toggle) {
            e.preventDefault();
            showDrawer(document.querySelector(toggle.dataset.bsTarget || toggle.getAttribute('href')), toggle);
            return;
        }
        if (drawer && e.target.closest('[data-bs-dismiss="offcanvas"]')) hideDrawer();
    });

    document.addEventListener('keydown', e => {
        if (!drawer) return;
        if (e.key === 'Escape') {
            hideDrawer();
            return;
        }
        if (e.key !== 'Tab') return;
        // Tab stays inside the drawer while it is open
        const list = [...drawer.querySelectorAll(focusable)].filter(el => el.offsetParent !== null);
        if (list.length === 0) return;
        const first = list[0];
        const last = list[list.length - 1];
        if (e.shiftKey && (document.activeElement === first || document.activeElement === drawer)) {
            e.preventDefault();
            last.focus();
        } else if (!e.shiftKey && document.activeElement === last) {
            e.preventDefault();
            first.focus();
        }
    });

    window.kkMenus = { closeDropdowns: () => closeDropdowns(), closeDrawer: hideDrawer };
})();
