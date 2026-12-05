// ============================================
// KOKOMIJA - after signing in with an outside provider: tell the page that opened this small window, then close it
// ============================================

(() => {
    'use strict';

    const { redirectUrl, popup } = document.body.dataset;

    if (popup === 'true' && window.opener && !window.opener.closed) {
        window.opener.postMessage({ type: 'loginSuccess', redirectUrl }, window.location.origin);
        setTimeout(() => window.close(), 1000);
    } else {
        setTimeout(() => { window.location.href = redirectUrl; }, 1000);
    }
})();
