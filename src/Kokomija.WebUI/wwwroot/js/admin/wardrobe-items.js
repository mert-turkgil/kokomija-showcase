// ============================================
// KOKOMIJA - what hangs in a home page wardrobe (admin, AdminBanner/Doors)
// Each slot's silhouette follows its choice: the object's outline (WardrobeShapes, the same outlines the 3D rail draws) in
// the chosen colour. An empty optional slot hides its colours, which then aren't sent. The form works without this script.
// ============================================

kk.run('wardrobe-items', () => {
    'use strict';

    const grid = document.querySelector('[data-wardrobe-shapes]');
    let shapes = {};
    try { shapes = JSON.parse(grid?.dataset.wardrobeShapes || '{}'); } catch { shapes = {}; }

    function paint(slot) {
        const kind = slot.querySelector('[data-wardrobe-kind]').value;
        const svg = slot.querySelector('[data-wardrobe-shape]');
        const radios = slot.querySelectorAll('input[type="radio"]');
        const chosen = slot.querySelector('input[type="radio"]:checked');
        const shape = shapes[kind];

        svg.setAttribute('viewBox', shape ? shape[0] : '0 0 1 1');
        svg.querySelector('path').setAttribute('d', shape ? shape[1] : '');
        if (chosen) svg.style.setProperty('--swatch', chosen.dataset.swatch);

        slot.classList.toggle('is-empty', !kind);
        slot.querySelector('[data-wardrobe-colours]').hidden = !kind;
        radios.forEach(radio => { radio.disabled = !kind; });
    }

    document.querySelectorAll('[data-wardrobe-slot]').forEach(slot => {
        slot.addEventListener('change', () => paint(slot));
        paint(slot);
    });
}, { when: '[data-wardrobe]' });
