// ============================================
// KOKOMIJA - Antiforgery token for script requests
// Same-origin POST/PUT/PATCH/DELETE requests made with fetch carry the token from
// <meta name="request-verification-token"> in the header ASP.NET Core checks ([ValidateAntiForgeryToken]),
// so the JSON endpoints (cart, checkout, wishlist, cookie consent) are protected without every caller
// having to remember it. Load it before any script that posts.
// ============================================

(function () {
    'use strict';

    const meta = document.querySelector('meta[name="request-verification-token"]');
    if (!meta || !meta.content) return;

    const HEADER = 'RequestVerificationToken';
    const token = meta.content;
    const isUnsafe = method => !/^(GET|HEAD|OPTIONS|TRACE)$/i.test(method || 'GET');
    const isSameOrigin = url => {
        try {
            return new URL(url, window.location.href).origin === window.location.origin;
        } catch (e) {
            return false;
        }
    };

    const originalFetch = window.fetch;
    window.fetch = function (input, init) {
        const isRequest = typeof Request !== 'undefined' && input instanceof Request;
        const url = isRequest ? input.url : String(input);
        const method = (init && init.method) || (isRequest ? input.method : 'GET');

        if (isUnsafe(method) && isSameOrigin(url)) {
            const headers = new Headers((init && init.headers) || (isRequest ? input.headers : undefined));
            if (!headers.has(HEADER)) headers.set(HEADER, token);
            init = Object.assign({}, init, { headers });
        }
        return originalFetch.call(this, input, init);
    };
})();
