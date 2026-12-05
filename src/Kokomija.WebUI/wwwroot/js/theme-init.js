// Runs in <head> before the first paint so a saved dark theme never flashes light.
// theme.js takes over after the page loads (toggle buttons, system changes).
(function () {
    // The cookie first: signing in writes the account's theme there, so a new device opens right on the first page
    var saved = /(?:^|; )kk_theme=(light|dark)/.exec(document.cookie);
    var theme = saved && saved[1];
    if (!theme) {
        try { theme = localStorage.getItem('kokomija-theme'); } catch (e) { /* storage blocked */ }
    }
    if (theme !== 'dark' && theme !== 'light') {
        theme = window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches ? 'dark' : 'light';
    }
    var root = document.documentElement;
    root.setAttribute('data-bs-theme', theme);
    root.setAttribute('data-theme', theme);
    root.classList.add(theme);

    // An image that fails shows data-fallback instead. Listening this early catches failures before the page's scripts load.
    // With data-photo-missing it steps aside: "remove" takes its frame away, any other value is a class the frame gets
    // (the sewn placeholder), so a lost photo is never a broken picture or a stretched logo.
    document.addEventListener('error', function (event) {
        var image = event.target;
        if (!(image instanceof HTMLImageElement)) return;
        if (image.dataset.fallback) {
            image.src = image.dataset.fallback;
            image.classList.add('logo-fallback');
            delete image.dataset.fallback;
        } else if (image.dataset.photoMissing && image.parentElement) {
            var frame = image.parentElement;
            if (image.dataset.photoMissing === 'remove') {
                frame.remove();
            } else {
                frame.classList.add(image.dataset.photoMissing);
                image.remove();
            }
        }
    }, true);
})();
