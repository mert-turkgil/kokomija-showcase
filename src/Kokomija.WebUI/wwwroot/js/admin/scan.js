// "Skanuj kod" (Views/Shared/_AdminScan): the camera, or a photo of the code, reads a barcode (EAN), the SKU on a label (Code 128)
// or one of the shop's QR codes, and AdminLookup/Code finds its product in the database. One product opens straight away; several
// are listed; none says so and offers a plain text search. The browser's own BarcodeDetector is used where it exists (Android,
// macOS, ChromeOS); elsewhere the ZXing reader (lib/zxing, ~108 KB compressed) loads on the first scan, never with the page.
kk.run('scan', () => {
    const FORMATS = ['qr_code', 'ean_13', 'ean_8', 'upc_a', 'upc_e', 'code_128', 'code_39'];
    const fill = (template, ...args) => args.reduce((text, arg, i) => text.replace('{' + i + '}', arg), template || '');

    document.querySelectorAll('[data-scan]').forEach(root => {
        const S = root.dataset;
        const open = root.querySelector('[data-scan-open]');
        const dialog = root.querySelector('[data-scan-dialog]');
        const view = dialog.querySelector('[data-scan-view]');
        const video = dialog.querySelector('[data-scan-video]');
        const status = dialog.querySelector('[data-scan-status]');
        const results = dialog.querySelector('[data-scan-results]');
        const asText = dialog.querySelector('[data-scan-text]');
        const file = dialog.querySelector('[data-scan-file]');
        let stop = null;
        let busy = false;
        let zxing = null;
        let detector;

        const say = (text, tone) => {
            status.textContent = text || '';
            status.dataset.tone = tone || '';
        };
        const clear = () => {
            results.hidden = true;
            results.replaceChildren();
            asText.hidden = true;
        };

        // ---------- The readers ----------
        async function native() {
            if (detector !== undefined) return detector;
            detector = null;
            if ('BarcodeDetector' in window) {
                try {
                    const supported = await window.BarcodeDetector.getSupportedFormats();
                    const formats = FORMATS.filter(f => supported.includes(f));
                    if (formats.includes('qr_code') && formats.includes('ean_13')) detector = new window.BarcodeDetector({ formats });
                } catch { /* the library below reads instead */ }
            }
            return detector;
        }

        function library() {
            if (window.ZXing) return Promise.resolve(window.ZXing);
            zxing ??= new Promise((resolve, reject) => {
                const script = document.createElement('script');
                script.src = S.scanLib;
                script.onload = () => (window.ZXing ? resolve(window.ZXing) : reject(new Error('zxing')));
                script.onerror = () => { zxing = null; reject(new Error('zxing')); };
                document.head.append(script);
            });
            return zxing;
        }

        function reader(Z) {
            const hints = new Map();
            hints.set(Z.DecodeHintType.POSSIBLE_FORMATS, [Z.BarcodeFormat.QR_CODE, Z.BarcodeFormat.EAN_13, Z.BarcodeFormat.EAN_8,
                Z.BarcodeFormat.UPC_A, Z.BarcodeFormat.UPC_E, Z.BarcodeFormat.CODE_128, Z.BarcodeFormat.CODE_39]);
            hints.set(Z.DecodeHintType.TRY_HARDER, true);
            return new Z.BrowserMultiFormatReader(hints);
        }

        // ---------- A photo ----------
        async function readPhoto(picked) {
            const own = await native();
            if (own) {
                const bitmap = await createImageBitmap(picked);
                try {
                    const codes = await own.detect(bitmap);
                    return codes[0]?.rawValue || null;
                } finally {
                    bitmap.close?.();
                }
            }
            // ZXing misses some codes at one size and reads them at another, so a photo is tried at a few sizes (a phone's photo
            // first shrunk to 1600 px), each with two ways of telling black from white; the first reading wins.
            const Z = await library();
            const bitmap = await createImageBitmap(picked);
            try {
                const base = Math.min(1, 1600 / Math.max(bitmap.width, bitmap.height));
                const hints = new Map([[Z.DecodeHintType.TRY_HARDER, true]]);
                const canvas = document.createElement('canvas');
                const context = canvas.getContext('2d', { willReadFrequently: true });
                for (const scale of new Set([base, base * 0.5, base * 0.75, Math.min(1, base * 1.5)])) {
                    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
                    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
                    context.fillStyle = '#fff';
                    context.fillRect(0, 0, canvas.width, canvas.height);
                    context.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
                    const source = new Z.HTMLCanvasElementLuminanceSource(canvas);
                    for (const Binarizer of [Z.HybridBinarizer, Z.GlobalHistogramBinarizer]) {
                        try {
                            return new Z.MultiFormatReader().decode(new Z.BinaryBitmap(new Binarizer(source)), hints).getText();
                        } catch { /* ZXing throws when it sees no code: try the next way */ }
                    }
                }
                return null;
            } finally {
                bitmap.close?.();
            }
        }

        // ---------- The camera ----------
        const constraints = { video: { facingMode: { ideal: 'environment' } }, audio: false };
        const cameraProblem = error => say(error?.name === 'NotAllowedError' || error?.name === 'SecurityError' ? S.blocked : S.noCamera, 'warn');

        async function startCamera() {
            stopCamera();
            clear();
            if (!navigator.mediaDevices?.getUserMedia) { say(S.noCamera, 'warn'); return; }
            say(S.starting);
            const own = await native();

            if (own) {
                let stream;
                try {
                    stream = await navigator.mediaDevices.getUserMedia(constraints);
                } catch (error) {
                    cameraProblem(error);
                    return;
                }
                let alive = true;
                stop = () => {
                    alive = false;
                    stream.getTracks().forEach(track => track.stop());
                    video.srcObject = null;
                    view.hidden = true;
                };
                video.srcObject = stream;
                view.hidden = false;
                try { await video.play(); } catch { /* autoplay of a muted stream is allowed; a refusal shows a still frame */ }
                say(S.aim);
                const look = async () => {
                    if (!alive) return;
                    try {
                        const codes = await own.detect(video);
                        if (codes.length) {
                            stopCamera();
                            found(codes[0].rawValue);
                            return;
                        }
                    } catch { /* a frame that isn't ready yet */ }
                    setTimeout(look, 200);
                };
                look();
                return;
            }

            let Z;
            try {
                Z = await library();
            } catch {
                say(S.error, 'warn');
                return;
            }
            const scanner = reader(Z);
            view.hidden = false;
            stop = () => {
                scanner.reset();
                view.hidden = true;
            };
            try {
                await scanner.decodeFromConstraints(constraints, video, result => {
                    if (!result || !stop) return;
                    stopCamera();
                    found(result.getText());
                });
                say(S.aim);
            } catch (error) {
                stopCamera();
                cameraProblem(error);
            }
        }

        function stopCamera() {
            if (!stop) return;
            const halt = stop;
            stop = null;
            halt();
        }

        // ---------- The code → its product ----------
        async function found(text) {
            if (busy || !text) return;
            // In a product picker: the code goes into its field, the picker searches, and one result is taken by itself (lookup.js)
            const field = S.scanFor ? document.querySelector(S.scanFor) : null;
            if (field) {
                dialog.close();
                field.value = text;
                field.dataset.scanPick = 'true';
                field.focus();
                field.dispatchEvent(new Event('input', { bubbles: true }));
                return;
            }
            busy = true;
            clear();
            say(fill(S.found, text));
            try {
                const response = await fetch(S.scanUrl + '?q=' + encodeURIComponent(text), { headers: { Accept: 'application/json' } });
                if (!response.ok) throw new Error(String(response.status));
                const data = await response.json();
                const products = data.products || [];
                if (products.length === 1) {
                    say(fill(S.opening, products[0].name));
                    location.assign(products[0].url);
                    return;
                }
                if (products.length > 1) {
                    say(S.many);
                    results.replaceChildren(...products.map(product => {
                        const item = document.createElement('li');
                        const link = Object.assign(document.createElement('a'), { className: 'adm-scan__result', href: product.url });
                        link.append(Object.assign(document.createElement('strong'), { textContent: product.name }));
                        if (product.details) link.append(Object.assign(document.createElement('span'), { textContent: product.details }));
                        item.append(link);
                        return item;
                    }));
                    results.hidden = false;
                    results.querySelector('a')?.focus();
                    return;
                }
                say(data.category ? fill(S.category, data.category) : fill(S.notFound, text), 'warn');
                asText.href = S.searchUrl + '?searchTerm=' + encodeURIComponent(text) + '&searchType=name';
                asText.hidden = false;
            } catch {
                say(S.error, 'warn');
            } finally {
                busy = false;
            }
        }

        // ---------- The window ----------
        open.hidden = false;
        open.addEventListener('click', () => {
            say('');
            clear();
            dialog.showModal();
            startCamera();
        });
        dialog.querySelector('[data-scan-camera]').addEventListener('click', startCamera);
        dialog.querySelector('[data-scan-close]').addEventListener('click', () => dialog.close());
        dialog.addEventListener('close', stopCamera);
        file.addEventListener('change', async () => {
            const picked = file.files?.[0];
            file.value = '';
            if (!picked) return;
            stopCamera();
            clear();
            say(S.looking);
            let text = null;
            try {
                text = await readPhoto(picked);
            } catch { /* an image the browser can't open */ }
            if (text) found(text);
            else say(S.noCode, 'warn');
        });
    });
}, { when: '[data-scan]' });
