// ============================================
// KOKOMIJA - Campaign slides (admin carousel) on the home page
// Swiper with a visible pause button (WCAG 2.2.2), no scroll-wheel capture, and no autoplay when the
// visitor prefers reduced motion. Each slide's own duration comes from data-swiper-autoplay.
// ============================================

kk.run('campaign', function () {
    'use strict';

    const frame = document.querySelector('[data-campaign][data-multiple="true"]');
    if (!frame || typeof Swiper === 'undefined') return;

    const reducedMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const pauseBtn = frame.querySelector('[data-campaign-pause]');
    const label = name => frame.dataset[name] || '';

    const swiper = new Swiper(frame, {
        loop: true,
        speed: reducedMotion ? 0 : 700,
        effect: 'fade',
        fadeEffect: { crossFade: true },
        autoplay: reducedMotion ? false : { delay: 6000, disableOnInteraction: false, pauseOnMouseEnter: true },
        keyboard: { enabled: true, onlyInViewport: true },
        navigation: { prevEl: frame.querySelector('[data-campaign-prev]'), nextEl: frame.querySelector('[data-campaign-next]') },
        pagination: {
            el: frame.querySelector('[data-campaign-dots]'),
            clickable: true,
            bulletClass: 'campaign__dot',
            bulletActiveClass: 'is-active'
        },
        a11y: {
            prevSlideMessage: label('labelPrev'),
            nextSlideMessage: label('labelNext'),
            paginationBulletMessage: `${label('labelSlide')} {{index}}`
        }
    });

    function setPaused(paused) {
        if (!pauseBtn) return;
        pauseBtn.setAttribute('aria-pressed', String(paused));
        pauseBtn.setAttribute('aria-label', paused ? label('labelPlay') : label('labelPause'));
        pauseBtn.querySelector('i').className = paused ? 'fa-solid fa-play' : 'fa-solid fa-pause';
    }

    if (reducedMotion) {
        setPaused(true);
    }

    pauseBtn?.addEventListener('click', () => {
        const paused = pauseBtn.getAttribute('aria-pressed') !== 'true';
        if (paused) swiper.autoplay?.stop(); else swiper.autoplay?.start();
        setPaused(paused);
    });

    // Don't run slides in a background tab
    document.addEventListener('visibilitychange', () => {
        if (pauseBtn?.getAttribute('aria-pressed') === 'true' || !swiper.autoplay) return;
        if (document.hidden) swiper.autoplay.stop(); else swiper.autoplay.start();
    });
}, { when: '[data-campaign]' });
