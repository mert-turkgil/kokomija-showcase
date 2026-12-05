// The "How it works" box under each admin page title (Views/Shared/_AdminHelp.cshtml). Closing it is remembered for
// that section in a cookie the page reads on the server, so a closed box never flashes open. A staff preference only.
kk.run('admin-help', () => {
    const NAME = 'kk_admin_help';

    function closedSections() {
        const match = document.cookie.match(new RegExp('(?:^|; )' + NAME + '=([^;]*)'));
        return new Set((match ? match[1] : '').split('.').filter(Boolean));
    }

    document.querySelectorAll('details[data-admin-help]').forEach(box => {
        box.addEventListener('toggle', () => {
            const closed = closedSections();
            if (box.open) closed.delete(box.dataset.adminHelp);
            else closed.add(box.dataset.adminHelp);
            const secure = location.protocol === 'https:' ? '; secure' : '';
            document.cookie = `${NAME}=${[...closed].join('.')}; path=/; max-age=31536000; samesite=lax${secure}`;
        });
    });
}, { when: '[data-admin-help]' });
