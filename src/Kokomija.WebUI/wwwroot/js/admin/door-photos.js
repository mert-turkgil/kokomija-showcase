// ============================================
// KOKOMIJA - door photos (admin): pick a product, then one of its photos
// ============================================

kk.run('door-photos', () => {
    'use strict';

    document.querySelectorAll('[data-door-photos]').forEach(door => {
        const picks = door.querySelector('[data-door-picks]');
        const thumbs = door.querySelector('[data-door-thumbs]');
        const none = door.querySelector('[data-door-none]');

        door.addEventListener('lookup:pick', async event => {
            thumbs.replaceChildren();
            none.hidden = true;
            picks.hidden = false;

            let photos = [];
            try {
                const response = await fetch(`${door.dataset.photosUrl}?id=${encodeURIComponent(event.detail.id)}`);
                if (response.ok) photos = await response.json();
            } catch (error) {
                console.error('[kk] door photos', error);
            }

            none.hidden = photos.length > 0;
            photos.forEach(photo => {
                const button = document.createElement('button');
                button.type = 'submit';
                button.name = 'productImageId';
                button.value = photo.id;
                button.className = 'adm-door__thumb';
                button.setAttribute('aria-label', thumbs.dataset.choose);
                const image = document.createElement('img');
                image.src = photo.url;
                image.alt = '';
                image.loading = 'lazy';
                button.append(image);
                thumbs.append(button);
            });
        });
    });
}, { when: '[data-door-photos]' });
