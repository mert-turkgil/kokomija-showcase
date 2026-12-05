// ============================================
// KOKOMIJA - FAQ list (Views/Home/FAQ.cshtml)
// A link to #question opens that question, and the topic index beside the list marks the topic being read.
// Typed questions go to the assistant at the top of the page (js/assistant.js), which replaced the old search box.
// ============================================

kk.run('faq', root => {
    'use strict';

    // The topic in the middle band of the screen is the one being read
    const topics = new Map([...root.querySelectorAll('.faq__topic')].map(a => [decodeURIComponent(a.hash.slice(1)), a]));
    if (topics.size && 'IntersectionObserver' in window) {
        const inView = new Map();
        const observer = new IntersectionObserver(entries => {
            entries.forEach(entry => inView.set(entry.target.id, entry.isIntersecting));
            const current = [...topics.keys()].find(id => inView.get(id));
            if (!current) return;
            topics.forEach((link, id) => {
                if (id === current) link.setAttribute('aria-current', 'location');
                else link.removeAttribute('aria-current');
            });
        }, { rootMargin: '-35% 0px -55% 0px' });
        topics.forEach((link, id) => { const group = document.getElementById(id); if (group) observer.observe(group); });
    }

    // Open the question named in the address (#jak-zwrocic)
    const open = () => {
        const target = location.hash ? document.getElementById(decodeURIComponent(location.hash.slice(1))) : null;
        if (target?.matches('[data-faq-item]')) { target.open = true; target.scrollIntoView({ block: 'start' }); }
    };
    window.addEventListener('hashchange', open);
    open();
}, { when: '[data-faq]' });
