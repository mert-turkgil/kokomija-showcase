// ============================================
// KOKOMIJA - Theme Management
// Dark/Light Mode Toggle
// ============================================

(function() {
    'use strict';

    const THEME_KEY = 'kokomija-theme';
    const THEME_DARK = 'dark';
    const THEME_LIGHT = 'light';

    class ThemeManager {
        constructor() {
            // Every [data-theme-toggle] button flips the theme (utility bar and mobile drawer)
            this.toggles = document.querySelectorAll('[data-theme-toggle]');
            this.init();
        }

        init() {
            // theme-init.js already applied the theme in <head>; sync the rest of the page to it
            this.setTheme(this.getSavedTheme(), false);

            this.toggles.forEach(button => {
                button.addEventListener('click', () => this.toggleTheme());
            });

            // Follow the system setting until the visitor picks a theme themselves
            window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', (e) => {
                if (!this.readStorage()) {
                    this.setTheme(e.matches ? THEME_DARK : THEME_LIGHT, false);
                }
            });
        }

        readStorage() {
            const cookie = /(?:^|; )kk_theme=(light|dark)/.exec(document.cookie);
            if (cookie) return cookie[1];
            try {
                return localStorage.getItem(THEME_KEY);
            } catch (e) {
                return null;
            }
        }

        // On the device for everyone, and on the account for anyone signed in (CookieConsentController)
        remember(theme) {
            try {
                localStorage.setItem(THEME_KEY, theme);
            } catch (e) { /* storage blocked: the cookie below still holds it */ }
            const secure = location.protocol === 'https:' ? '; secure' : '';
            document.cookie = `kk_theme=${theme}; path=/; max-age=31536000; samesite=lax${secure}`;
            if (document.body.dataset.authenticated === 'true') {
                fetch('/api/choices/theme', {
                    method: 'POST',
                    headers: { 'Content-Type': 'application/json' },
                    body: JSON.stringify({ theme }),
                }).catch(error => console.error('[kk] theme', error));
            }
        }

        getSavedTheme() {
            const saved = this.readStorage();
            if (saved === THEME_DARK || saved === THEME_LIGHT) return saved;

            if (window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches) {
                return THEME_DARK;
            }

            return THEME_LIGHT;
        }

        setTheme(theme, save = true) {
            // Bootstrap 5 reads data-bs-theme; our SCSS still has [data-theme] selectors on html and body
            const html = document.documentElement;
            html.setAttribute('data-bs-theme', theme);
            html.setAttribute('data-theme', theme);
            html.classList.remove(THEME_DARK, THEME_LIGHT);
            html.classList.add(theme);
            document.body.setAttribute('data-theme', theme);
            document.body.setAttribute('data-bs-theme', theme);

            // The button announces (and, when it has a text label, shows) what it will do next
            this.toggles.forEach(button => {
                const label = theme === THEME_DARK ? button.dataset.labelLight : button.dataset.labelDark;
                if (label) {
                    button.setAttribute('aria-label', label);
                    if (button.hasAttribute('title')) button.setAttribute('title', label);
                    const text = button.querySelector('.theme-btn__text');
                    if (text) text.textContent = label;
                }
            });

            const metaThemeColor = document.querySelector('meta[name="theme-color"]');
            if (metaThemeColor) {
                metaThemeColor.setAttribute('content', getComputedStyle(html).getPropertyValue('--kk-surface').trim()
                    || (theme === THEME_DARK ? '#1A1D23' : '#FFFFFF'));
            }

            if (save) this.remember(theme);

            window.dispatchEvent(new CustomEvent('themeChanged', { detail: { theme } }));
        }

        toggleTheme() {
            const currentTheme = document.documentElement.getAttribute('data-bs-theme');
            this.setTheme(currentTheme === THEME_DARK ? THEME_LIGHT : THEME_DARK);
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', () => {
            window.themeManager = new ThemeManager();
        });
    } else {
        window.themeManager = new ThemeManager();
    }

})();
