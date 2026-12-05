// ============================================
// KOKOMIJA - sign-in and sign-up (Views/Account/Login.cshtml, Register.cshtml)
// Show/hide password, a Caps Lock hint, the live password checklist (its rules are rendered from the server's
// Identity settings), a busy state on submit, and social sign-in in a small window: the result page posts
// "loginSuccess" back here. A blocked window shows an inline message instead of an alert.
// ============================================

kk.run('signin', root => {
    'use strict';

    // ---------- Show / hide password ----------
    root.querySelectorAll('[data-signin-eye]').forEach(button => {
        const input = document.getElementById(button.getAttribute('aria-controls'));
        const icon = button.querySelector('i');
        button.addEventListener('click', () => {
            const show = input.type === 'password';
            input.type = show ? 'text' : 'password';
            button.setAttribute('aria-pressed', String(show));
            button.setAttribute('aria-label', show ? button.dataset.labelHide : button.dataset.labelShow);
            icon.classList.toggle('fa-eye', !show);
            icon.classList.toggle('fa-eye-slash', show);
            input.focus();
        });
    });

    // ---------- Caps Lock ----------
    root.querySelectorAll('input[type="password"]').forEach(input => {
        const hint = input.closest('.signin__field')?.querySelector('[data-signin-caps]');
        if (!hint) return;
        const check = event => {
            if (typeof event.getModifierState === 'function') hint.hidden = !event.getModifierState('CapsLock');
        };
        input.addEventListener('keydown', check);
        input.addEventListener('keyup', check);
        input.addEventListener('blur', () => { hint.hidden = true; });
    });

    // ---------- Password checklist (sign-up) ----------
    const newPassword = root.querySelector('[data-signin-new-password]');
    const weak = root.querySelector('[data-signin-weak]');
    const tests = {
        length: value => value.length >= Number(newPassword?.dataset.minLength || 8),
        upper: value => /\p{Lu}/u.test(value),
        lower: value => /\p{Ll}/u.test(value),
        digit: value => /\d/.test(value),
        symbol: value => /[^\p{L}\p{N}]/u.test(value),
    };
    const rules = newPassword ? [...root.querySelectorAll('[data-rule]')] : [];
    const passwordOk = () => rules.every(rule => rule.classList.contains('is-met'));
    if (newPassword) {
        newPassword.addEventListener('input', () => {
            rules.forEach(rule => rule.classList.toggle('is-met', tests[rule.dataset.rule](newPassword.value)));
            if (weak && passwordOk()) weak.hidden = true;
        });
    }

    // ---------- Busy state on submit ----------
    root.querySelectorAll('[data-signin-form]').forEach(form => {
        form.addEventListener('submit', event => {
            const $form = window.jQuery ? window.jQuery(form) : null;
            const valid = $form && typeof $form.valid === 'function' ? $form.valid() : true;
            if (newPassword && form.contains(newPassword) && !passwordOk()) {
                event.preventDefault();
                if (weak) weak.hidden = false;
                newPassword.focus();
                return;
            }
            if (!valid) return;
            const button = form.querySelector('.signin__submit');
            if (!button) return;  // pages that only borrow the password checklist keep their own button
            const label = button.querySelector('[data-signin-label]');
            if (button.classList.contains('is-busy')) { event.preventDefault(); return; }
            button.classList.add('is-busy');
            button.setAttribute('aria-disabled', 'true');
            if (label && button.dataset.busyLabel) label.textContent = button.dataset.busyLabel;
        });
    });

    // ---------- Social sign-in in a small window ----------
    const blocked = root.querySelector('[data-signin-popup-blocked]');
    root.querySelectorAll('[data-signin-popup]').forEach(form => {
        form.addEventListener('submit', event => {
            const button = event.submitter || form.querySelector('button');
            const name = `kk-signin-${button.value}`;
            const width = 500;
            const height = 640;
            const left = Math.max(0, (window.screen.width - width) / 2);
            const top = Math.max(0, (window.screen.height - height) / 2);
            const popup = window.open('', name, `width=${width},height=${height},left=${left},top=${top},scrollbars=yes,resizable=yes`);
            if (!popup || popup.closed) {
                // Blocked: say so, and let the form go ahead in this tab instead
                if (blocked) blocked.hidden = false;
                return;
            }
            if (blocked) blocked.hidden = true;
            form.querySelector('[data-signin-popup-mode]').value = 'true';
            form.target = name;
            button.classList.add('is-busy');
            const poll = setInterval(() => {
                if (popup.closed) { clearInterval(poll); button.classList.remove('is-busy'); }
            }, 500);
        });
    });

    window.addEventListener('message', event => {
        if (event.origin !== window.location.origin || !event.data || event.data.type !== 'loginSuccess') return;
        const target = event.data.redirectUrl;
        if (target && target.startsWith('/') && !target.startsWith('//')) window.location.href = target;
        else window.location.reload();
    });
}, { when: '.signin, [data-signin-scope]' });
