// ============================================
// KOKOMIJA - module runner (The_VI_House main.ts pattern, plain scripts, no bundler)
//
//   kk.run('product-page', root => { … }, { when: '[data-pp]' });
//
// Runs `init` once the DOM is ready, only when the `when` selector matches (the root element is passed in),
// once per name, inside try/catch: one broken module logs its name and never stops the others.
// Loaded by the layout before every page script.
//
// Also: [data-reveal] elements fade up once as they scroll into view. Hidden only while this script runs and
// the browser can observe (so the content is visible without JS), never with reduced motion.
// ============================================

(function () {
    'use strict';

    const ran = new Set();

    function ready(fn) {
        if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fn, { once: true });
        else fn();
    }

    function run(name, init, options) {
        const when = options && options.when;
        ready(() => {
            if (ran.has(name)) return;
            const root = when ? document.querySelector(when) : document;
            if (!root) return;
            ran.add(name);
            try {
                init(root);
            } catch (error) {
                console.error(`[kk] module "${name}" failed`, error);
            }
        });
    }

    window.kk = Object.freeze({ run, ready });

    // ---------- Reveal ----------
    run('reveal', () => {
        const items = document.querySelectorAll('[data-reveal]');
        if (!('IntersectionObserver' in window) || window.matchMedia('(prefers-reduced-motion: reduce)').matches) return;

        document.documentElement.classList.add('kk-reveal');
        const observer = new IntersectionObserver(entries => {
            entries.forEach(entry => {
                if (!entry.isIntersecting) return;
                entry.target.classList.add('is-revealed');
                observer.unobserve(entry.target);
            });
        }, { rootMargin: '0px 0px -8% 0px' });
        items.forEach(item => observer.observe(item));
    }, { when: '[data-reveal]' });
})();
