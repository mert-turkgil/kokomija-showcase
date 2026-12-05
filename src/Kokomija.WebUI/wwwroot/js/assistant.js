// ============================================
// KOKOMIJA - Shop assistant (AssistantViewComponent)
// A guided chat in the corner of every storefront page, or set into the page itself (data-assistant-inline, the
// FAQ page: open from the start, the greeting already there, no launcher). Topic → question → answer, played as a conversation:
// the shopper's choice appears as their message, the answer arrives after a short "typing" pause, followed by
// links and the next questions as buttons. A typed question is matched against the questions and their
// keywords; anything without an answer goes to the shop's e-mail and contact form. "Ask for a quote" walks
// through a few questions and sends a wholesale quote request (POST /assistant/quote) to the shop inbox.
// Nothing is stored or sent until the shopper presses Send. Without JavaScript the launcher is a plain link
// to the contact page.
// ============================================

kk.run('assistant', function () {
    'use strict';

    const root = document.querySelector('[data-assistant]');
    if (!root) return;

    const inline = root.hasAttribute('data-assistant-inline');
    const link = root.querySelector('[data-assistant-launcher]');
    const panel = root.querySelector('[data-assistant-panel]');
    const log = panel.querySelector('[data-assistant-log]');
    const choices = panel.querySelector('[data-assistant-choices]');
    const form = panel.querySelector('[data-assistant-form]');
    const input = form.querySelector('input');

    let data;
    try { data = JSON.parse(panel.querySelector('[data-assistant-data]').textContent || '{}'); } catch { return; }
    const S = data.strings || {};
    const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const phone = window.matchMedia('(max-width: 575.98px)');

    // Every question knows its topic (for the follow-up questions after an answer)
    (data.topics || []).forEach(topic => topic.items.forEach(item => { item.topic = topic; }));
    const items = (data.topics || []).flatMap(topic => topic.items);
    const humanItem = items.find(item => item.id === 'human');
    let started = false;
    let busy = false;
    let flow = null; // the quote conversation while it runs

    // ---------- Launcher (corner only): the no-script link becomes the button that opens the panel ----------
    const launcher = inline ? null : document.createElement('button');
    if (launcher) {
        launcher.type = 'button';
        launcher.className = link.className;
        launcher.innerHTML = link.innerHTML;
        launcher.setAttribute('aria-label', link.getAttribute('aria-label') || '');
        launcher.setAttribute('aria-controls', panel.id);
        launcher.setAttribute('aria-expanded', 'false');
        link.replaceWith(launcher);
    }
    root.classList.add('is-ready');

    function openPanel() {
        panel.hidden = false;
        root.classList.add('is-open');
        launcher.setAttribute('aria-expanded', 'true');
        if (phone.matches) document.documentElement.classList.add('assistant-locked');
        panel.focus({ preventScroll: true });
        if (!started) {
            started = true;
            showTopics(S.greeting);
        }
    }

    function closePanel() {
        panel.hidden = true;
        root.classList.remove('is-open');
        launcher.setAttribute('aria-expanded', 'false');
        document.documentElement.classList.remove('assistant-locked');
        launcher.focus({ preventScroll: true });
    }

    if (launcher) {
        launcher.addEventListener('click', () => (panel.hidden ? openPanel() : closePanel()));
        panel.querySelector('[data-assistant-close]').addEventListener('click', closePanel);
        panel.addEventListener('keydown', event => {
            if (event.key === 'Escape') {
                event.preventDefault();
                closePanel();
            }
        });
        phone.addEventListener('change', () => {
            document.documentElement.classList.toggle('assistant-locked', phone.matches && !panel.hidden);
        });
    }

    // ---------- Rendering ----------
    function el(tag, className, text) {
        const node = document.createElement(tag);
        if (className) node.className = className;
        if (text != null) node.textContent = text;
        return node;
    }

    function icon(className) {
        const i = el('i', className);
        i.setAttribute('aria-hidden', 'true');
        return i;
    }

    const scrollDown = () => requestAnimationFrame(() => { log.scrollTop = log.scrollHeight; });

    function say(text, who) {
        const message = el('div', `amsg amsg--${who}`);
        const bubble = el('p', 'amsg__bubble');
        if (who === 'user') bubble.append(el('span', 'visually-hidden', `${S.you}: `));
        bubble.append(document.createTextNode(text));
        message.append(bubble);
        log.append(message);
        scrollDown();
        return message;
    }

    // The assistant "types" for a moment (longer answers a little longer), then speaks
    function botSay(text, then) {
        busy = true;
        setChoices([]);
        const typing = el('div', 'amsg amsg--bot amsg--typing');
        const dots = el('p', 'amsg__bubble');
        dots.append(el('span', 'visually-hidden', S.typing), el('span', 'amsg__dot'), el('span', 'amsg__dot'), el('span', 'amsg__dot'));
        typing.append(dots);
        log.append(typing);
        scrollDown();
        setTimeout(() => {
            typing.remove();
            say(text, 'bot');
            busy = false;
            if (then) then();
        }, reduceMotion ? 0 : Math.min(1100, 360 + text.length * 4));
    }

    function links(list) {
        if (!list || !list.length) return;
        const row = el('div', 'alinks');
        list.forEach(item => {
            const a = el('a', 'alink');
            a.href = item.href;
            a.append(icon(item.icon), document.createTextNode(item.label));
            row.append(a);
        });
        log.append(row);
        scrollDown();
    }

    // layout 'grid': two columns of short labels (the topic menu); otherwise one column of questions
    // The same ticket as Views/Shared/_CouponCard.cshtml; Copy is handled by js/coupons.js
    function couponTickets(list) {
        if (!list || !list.length) return;
        const wrap = el('div', 'amsg amsg--bot amsg--wide');
        const tickets = el('div', 'coupon-list');
        list.forEach(coupon => {
            const ticket = el('div', 'coupon-ticket');
            const main = el('span', 'coupon-ticket__main');
            main.append(el('span', 'coupon-ticket__code', coupon.code));
            if (coupon.description) main.append(el('span', 'coupon-ticket__desc', coupon.description));
            if (coupon.terms) main.append(el('span', 'coupon-ticket__terms', coupon.terms));
            const copy = el('button', 'coupon-ticket__btn');
            copy.type = 'button';
            copy.dataset.copyCode = coupon.code;
            copy.dataset.copiedText = S.copied;
            copy.setAttribute('aria-label', (S.copyFor || '').replace('{0}', coupon.code));
            const label = el('span', null, S.copy);
            label.setAttribute('data-copy-label', '');
            copy.append(icon('fa-regular fa-copy'), label);
            const actions = el('span', 'coupon-ticket__actions');
            actions.append(copy);
            ticket.append(el('span', 'coupon-ticket__value', coupon.value), main, actions);
            tickets.append(ticket);
        });
        wrap.append(tickets);
        log.append(wrap);
        scrollDown();
    }

    function setChoices(list, layout) {
        choices.replaceChildren();
        choices.classList.toggle('assistant__choices--grid', layout === 'grid');
        list.forEach((choice, i) => {
            const button = el('button', 'achoice'
                + (choice.ghost ? ' achoice--ghost' : '')
                + (choice.primary ? ' achoice--primary' : ''));
            button.type = 'button';
            button.style.setProperty('--i', i);
            if (choice.icon) button.append(icon(choice.icon));
            button.append(el('span', null, choice.label));
            button.addEventListener('click', () => { if (!busy) choice.run(button); });
            choices.append(button);
        });
        choices.hidden = list.length === 0;
        if (list.length) scrollDown();
    }

    // ---------- Conversation ----------
    const topicsChoice = {
        label: S.otherTopic, icon: 'fa-solid fa-grip', ghost: true,
        run: () => { flow = null; resetInput(); say(S.otherTopic, 'user'); showTopics(S.anything); }
    };
    const humanChoice = humanItem && {
        label: S.human, icon: 'fa-regular fa-envelope', ghost: true, run: () => pick(humanItem)
    };

    function topicChoices() {
        return (data.topics || []).map(topic => ({ label: topic.label, icon: topic.icon, run: () => pickTopic(topic) }));
    }

    function showTopics(text) {
        botSay(text, () => setChoices(topicChoices(), 'grid'));
    }

    function pickTopic(topic) {
        say(topic.label, 'user');
        botSay(S.pickQuestion, () => setChoices(topic.items
            .filter((item, i, all) => all.findIndex(other => other.q === item.q) === i)
            .map(item => ({ label: item.q, run: () => pick(item) }))
            .concat([topicsChoice])));
    }

    function pick(item) {
        say(item.q, 'user');
        answer(item);
    }

    function answer(item) {
        if (item.id === 'quote') {
            startQuote();
            return;
        }
        botSay(item.a, () => {
            links(item.links);
            if (item.action === 'coupons') couponTickets(data.coupons);
            const next = [];
            if (item.action === 'quote') {
                next.push({ label: S.quoteStart, icon: 'fa-solid fa-file-signature', primary: true, run: () => { say(S.quoteStart, 'user'); startQuote(); } });
            }
            item.topic.items
                .filter(other => other.id !== item.id && other.q !== item.q)
                .slice(0, 3)
                .forEach(other => next.push({ label: other.q, run: () => pick(other) }));
            next.push(topicsChoice);
            if (humanChoice && item.id !== 'human') next.push(humanChoice);
            setChoices(next);
        });
    }

    // ---------- Typed questions: matched against the questions and their keywords ----------
    const normalize = text => String(text || '').toLowerCase().replace(/ł/g, 'l')
        .normalize('NFD').replace(/[̀-ͯ]/g, '').replace(/[^a-z0-9\s]/g, ' ');
    items.forEach(item => {
        item._text = normalize(item.q);
        item._keys = (item.keywords || []).map(normalize);
    });

    function rank(text) {
        const words = normalize(text).split(/\s+/).filter(word => word.length >= 3);
        const seen = new Set();
        return items
            .map(item => {
                let score = 0;
                words.forEach(word => {
                    if (item._keys.some(key => key === word || (word.length >= 4 && (key.startsWith(word) || word.startsWith(key))))) score += 3;
                    else if (item._text.includes(word)) score += 1;
                });
                return { item, score };
            })
            .filter(result => result.score > 0)
            .sort((a, b) => b.score - a.score)
            .filter(result => !seen.has(result.item.q) && seen.add(result.item.q));
    }

    function handleTyped(text) {
        const results = rank(text);
        if (results.length && results[0].score >= 3 && (results.length === 1 || results[0].score > results[1].score)) {
            answer(results[0].item);
        } else if (results.length) {
            botSay(S.maybe, () => setChoices(results.slice(0, 3).map(result => ({ label: result.item.q, run: () => pick(result.item) })).concat([topicsChoice])));
        } else {
            botSay(S.notFound, () => {
                links(humanItem ? humanItem.links : []);
                setChoices([topicsChoice]);
            });
        }
    }

    form.addEventListener('submit', event => {
        event.preventDefault();
        const text = input.value.trim();
        if (!text || busy) return;
        input.value = '';
        if (flow) {
            respond(text, false);
            return;
        }
        say(text, 'user');
        handleTyped(text);
    });

    // ---------- Wholesale quote request ----------
    const prefill = (data.quote && data.quote.prefill) || {};
    const emailPattern = /^[^\s@]+@[^\s@]+\.[^\s@]{2,}$/;
    const steps = [
        { key: 'products', ask: S.askProducts, min: 2, chips: () => data.quote.categories || [] },
        { key: 'quantity', ask: S.askQuantity, min: 1, chips: () => data.quote.quantities || [] },
        { key: 'company', ask: S.askCompany, min: 2, autocomplete: 'organization', chips: () => (prefill.company ? [prefill.company] : []) },
        {
            key: 'nip', ask: S.askNip, optional: true, mode: 'numeric', chips: () => (prefill.nip ? [prefill.nip] : []),
            clean: value => value.replace(/[\s-]/g, ''),
            check: value => (/^\d{10}$/.test(value) ? null : S.badNip)
        },
        {
            key: 'email', ask: S.askEmail, type: 'email', mode: 'email', autocomplete: 'email', chips: () => (prefill.email ? [prefill.email] : []),
            check: value => (emailPattern.test(value) ? null : S.badEmail)
        },
        { key: 'phone', ask: S.askPhone, optional: true, type: 'tel', mode: 'tel', autocomplete: 'tel' },
        { key: 'message', ask: S.askNote, optional: true }
    ];

    function configureInput(step) {
        input.type = step.type || 'text';
        input.inputMode = step.mode || 'text';
        input.autocomplete = step.autocomplete || 'off';
        input.placeholder = S.placeholderAnswer;
    }

    function resetInput() {
        input.type = 'text';
        input.inputMode = 'text';
        input.autocomplete = 'off';
        input.placeholder = S.placeholder;
    }

    function stepChoices(step) {
        const list = (step.chips ? step.chips() : []).map(value => ({ label: value, run: () => respond(value, false) }));
        if (step.optional) list.push({ label: S.skip, ghost: true, run: () => respond('', true) });
        list.push({ label: S.cancel, icon: 'fa-solid fa-xmark', ghost: true, run: cancelQuote });
        return list;
    }

    function waitFor(step) {
        configureInput(step);
        setChoices(stepChoices(step));
        if (!phone.matches) input.focus({ preventScroll: true });
    }

    function startQuote() {
        flow = { step: 0, answers: {}, token: null, widget: null };
        botSay(S.quoteIntro, ask);
    }

    function ask() {
        const step = steps[flow.step];
        botSay(step.ask, () => waitFor(step));
    }

    function respond(raw, skipped) {
        if (!flow) return;
        const step = steps[flow.step];
        const value = String(raw || '').trim();
        say(skipped ? S.skip : value, 'user');

        if (!skipped) {
            const cleaned = step.clean ? step.clean(value) : value;
            const problem = cleaned.length < (step.min || 1) ? S.tooShort : (step.check ? step.check(cleaned) : null);
            if (problem) {
                botSay(problem, () => waitFor(step));
                return;
            }
            flow.answers[step.key] = cleaned;
        }

        flow.step += 1;
        if (flow.step < steps.length) ask();
        else summary();
    }

    function summary() {
        resetInput();
        botSay(S.summary, () => {
            const card = el('div', 'amsg amsg--bot');
            const list = el('dl', 'aquote');
            const labels = { products: S.labelProducts, quantity: S.labelQuantity, company: S.labelCompany, nip: S.labelNip, email: S.labelEmail, phone: S.labelPhone, message: S.labelNote };
            steps.forEach(step => {
                const value = flow.answers[step.key];
                if (!value) return;
                list.append(el('dt', null, labels[step.key]), el('dd', null, value));
            });
            const consent = el('p', 'aquote__consent', `${S.consent} `);
            const privacy = el('a', null, S.privacy);
            privacy.href = data.contact.privacy;
            consent.append(privacy);
            card.append(list, consent);

            if (data.quote.siteKey) {
                const check = el('div', 'aquote__check');
                card.append(check);
                loadTurnstile()
                    .then(() => {
                        if (!flow) return;
                        flow.widget = window.turnstile.render(check, {
                            sitekey: data.quote.siteKey,
                            theme: document.documentElement.dataset.bsTheme === 'dark' ? 'dark' : 'light',
                            callback: token => { if (flow) flow.token = token; },
                            'expired-callback': () => { if (flow) flow.token = null; }
                        });
                    })
                    .catch(() => { /* the server answers with the bot-check message */ });
            }

            log.append(card);
            scrollDown();
            setChoices(sendChoices());
        });
    }

    function sendChoices() {
        return [
            { label: S.send, icon: 'fa-solid fa-paper-plane', primary: true, run: send },
            { label: S.cancel, icon: 'fa-solid fa-xmark', ghost: true, run: cancelQuote }
        ];
    }

    async function send(button) {
        if (!flow || busy) return;
        busy = true;
        button.classList.add('is-loading');
        button.querySelector('span').textContent = S.sending;

        let result = {};
        let ok = false;
        try {
            const response = await fetch(data.quote.endpoint, {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify(Object.assign({ website: '', turnstileToken: flow.token }, flow.answers))
            });
            try { result = await response.json(); } catch { /* not JSON */ }
            ok = response.ok && result.success === true;
        } catch {
            ok = false;
        }
        busy = false;

        if (ok) {
            flow = null;
            botSay(result.message, () => setChoices([topicsChoice]));
            return;
        }
        if (result.retry && flow && flow.widget != null && window.turnstile) {
            window.turnstile.reset(flow.widget);
            flow.token = null;
        }
        botSay(result.message || S.failed, () => setChoices(sendChoices()));
    }

    function cancelQuote() {
        say(S.cancel, 'user');
        flow = null;
        resetInput();
        botSay(S.cancelled, () => setChoices(topicChoices(), 'grid'));
    }

    let turnstileLoading = null;
    function loadTurnstile() {
        if (window.turnstile) return Promise.resolve();
        turnstileLoading = turnstileLoading || new Promise((resolve, reject) => {
            const script = document.createElement('script');
            script.src = 'https://challenges.cloudflare.com/turnstile/v0/api.js?render=explicit';
            script.async = true;
            script.onload = resolve;
            script.onerror = reject;
            document.head.append(script);
        });
        return turnstileLoading;
    }

    // ---------- Start over ----------
    panel.querySelector('[data-assistant-restart]').addEventListener('click', () => {
        if (busy) return;
        flow = null;
        resetInput();
        log.replaceChildren();
        showTopics(S.greeting);
    });

    // ---------- Inline: the conversation is open from the start ----------
    // The greeting is already on the page (no typing pause on load): the topics go under it and the form appears
    if (inline) {
        started = true;
        form.hidden = false;
        if (log.querySelector('[data-assistant-greeting]')) setChoices(topicChoices(), 'grid');
        else showTopics(S.greeting);
    }
}, { when: '[data-assistant]' });
