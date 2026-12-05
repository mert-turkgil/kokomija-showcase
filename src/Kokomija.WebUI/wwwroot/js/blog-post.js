// ============================================
// KOKOMIJA - one blog article (Views/Blog/Details.cshtml)
// Copies the article's link, opens the phone's own share sheet where the browser has one, and tells a reader when a
// table is wider than the column and moves sideways. Videos and photos need no script: the server builds the players
// (Services/ArticleDom.cs), so the article reads the same with scripts off.
// ============================================

kk.run('blog-post', root => {
    'use strict';

    root.querySelectorAll('[data-blog-copy]').forEach(button => {
        button.addEventListener('click', () => {
            const copied = () => window.kkToast?.(button.dataset.copied);
            const failed = () => window.kkToast?.(button.dataset.failed);
            if (!navigator.clipboard) {
                failed();
                return;
            }
            navigator.clipboard.writeText(button.dataset.blogCopy).then(copied, failed);
        });
    });

    const share = root.querySelector('[data-blog-share]');
    if (share && typeof navigator.share === 'function') {
        share.closest('[data-blog-share-native]').hidden = false;
        share.addEventListener('click', () => {
            // A reader who closes the sheet without sharing has done nothing wrong
            navigator.share({ title: share.dataset.title, url: share.dataset.url }).catch(() => { });
        });
    }

    // A table wider than the column scrolls inside its frame. The frame then takes keyboard focus (arrow keys move it)
    // and a line under it says so; when the table fits again, both go away.
    const body = root.querySelector('[data-article-body]');
    const frames = body ? [...body.querySelectorAll('figure.table')] : [];
    if (frames.length === 0) return;

    const hintText = body.dataset.tableHint;
    const mark = () => frames.forEach(frame => {
        const wide = frame.scrollWidth > frame.clientWidth + 1;
        const next = frame.nextElementSibling;
        const hint = next?.classList.contains('article-table-hint') ? next : null;

        if (wide && !hint) {
            const line = document.createElement('p');
            line.className = 'article-table-hint';
            const icon = document.createElement('i');
            icon.className = 'fa-solid fa-arrows-left-right';
            icon.setAttribute('aria-hidden', 'true');
            line.append(icon, hintText);
            frame.after(line);
            frame.tabIndex = 0;
            frame.setAttribute('role', 'region');
            frame.setAttribute('aria-label', hintText);
        } else if (!wide && hint) {
            hint.remove();
            frame.removeAttribute('tabindex');
            frame.removeAttribute('role');
            frame.removeAttribute('aria-label');
        }
    });

    mark();
    if ('ResizeObserver' in window) {
        new ResizeObserver(mark).observe(body);
    } else {
        window.addEventListener('resize', mark);
    }
}, { when: '[data-blog-post]' });
