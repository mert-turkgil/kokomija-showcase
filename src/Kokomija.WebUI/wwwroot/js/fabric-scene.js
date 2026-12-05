// ============================================
// KOKOMIJA - fabric scene (Three.js)
//
//   <div data-fabric-scene="doors">   the home doors: one canvas behind both doors
//   <div data-fabric-scene="panel">   the sign-in brand panel: one fabric, no seam, one hanger between logo and text
//
// Heavy cloth in each door's colour (--kk-door-fabric), hanging in folds from the top and sewn together by the amber running
// stitch. Each door's bay (.door__bay) holds an oak wardrobe, open at the front, with the door's cloth as its back wall: side by
// side the two doors share one wardrobe and one rail across the seam, stacked each has its own. On the rail hang the garments
// and the door's photo, chosen in the admin, as a framed print (js/fabric-rail.js). The bay is measured from the page, so the
// wardrobe never reaches the words under it.
//
// Three.js (~180 KB gzipped) loads only when it can't slow the page: on a computer after the page has loaded and is idle, on a
// phone (a touch screen or a narrow window) only after the visitor first scrolls, touches or types; until then a phone's
// door shows its photo framed in the bay (.fabric-waiting). Either way only once the scene is near the viewport, and the
// garments settle a slice at a time before the canvas fades in. Rendering stops off-screen and in background tabs. Reduced
// motion gets one still frame. Save-Data, 2 GB of memory or less, no WebGL, or a lost context mark the root .no-fabric-scene,
// which keeps the CSS weave and shows the door's photo as a framed image in the bay. Colours come from the tokens, so both
// themes and future palette changes follow.
// ============================================

kk.run('fabric-scene', root => {
    'use strict';

    const reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    const saveData = !!(navigator.connection && navigator.connection.saveData);

    // A door's framed photo shows once its pixels are in, so its frame never grows on screen (_home.scss, .door__media)
    root.querySelectorAll('.door__media').forEach(photo => {
        const shown = () => photo.classList.add('is-loaded');
        if (photo.complete && photo.naturalWidth > 0) shown();
        else photo.addEventListener('load', shown, { once: true });
    });
    const lowMemory = (navigator.deviceMemory || 8) <= 2;
    const giveUp = () => {
        root.classList.remove('has-fabric-scene', 'fabric-waiting');
        root.classList.add('no-fabric-scene');
    };
    if (saveData || lowMemory || !webglAvailable()) { giveUp(); return; }

    const mode = root.dataset.fabricScene;
    const doors = mode === 'doors' ? [...root.querySelectorAll('.door')] : [];

    // Quality follows the device: phones and small machines get fewer, coarser garments and no shadow map
    const small = window.innerWidth < 768 || (navigator.hardwareConcurrency || 8) <= 4 || (navigator.deviceMemory || 8) <= 4;
    const tier = small
        ? { cell: 1 / 17, iterations: 3, shadows: false, pixelRatio: 1.5, garments: 2 }
        : { cell: 1 / 26, iterations: 4, shadows: true, pixelRatio: 1.75, garments: 3 };

    // What hangs on each rail, with colours as token names. To show a new kind of product, draw it in fabric-rail.js and add it here.
    // What hangs when nothing else is said: the sign-in panel's one garment, and a door whose page names none
    const SETS = [
        [
            { kind: 'hoodie', color: '--kk-amber-400' },
            { kind: 'tee', color: '--kk-linen' },
            { kind: 'briefs', color: '--kk-terracotta-500' },
        ],
        [
            { kind: 'tee', color: '--kk-sage-500' },
            { kind: 'hoodie', color: '--kk-navy-500' },
            { kind: 'briefs', color: '--kk-linen' },
        ],
    ];

    // A door's data-items: [[kind, colour token], …], written by the home page from the owner's choice
    function chosenFor(door) {
        try {
            const list = door ? JSON.parse(door.dataset.items || 'null') : null;
            return Array.isArray(list) && list.length ? list.map(([kind, color]) => ({ kind, color })) : null;
        } catch {
            return null;
        }
    }

    const load = () => whenNear(root, () => {
        Promise.all([import(root.dataset.threeSrc), import(root.dataset.railSrc)])
            .then(([THREE, rail]) => build(THREE, rail))
            .catch(error => { console.error('[kk] fabric scene', error); giveUp(); });
    });
    const touchFirst = window.matchMedia('(pointer: coarse)').matches || window.innerWidth < 768;
    if (touchFirst) {
        root.classList.add('fabric-waiting');
        afterInteraction(load);
    } else {
        afterLoad(load);
    }

    function build(THREE, { createRail, oak }) {
        const canvas = document.createElement('canvas');
        canvas.className = 'fabric-scene';
        canvas.setAttribute('aria-hidden', 'true');
        root.prepend(canvas);

        const renderer = new THREE.WebGLRenderer({ canvas, antialias: true, powerPreference: 'low-power' });
        renderer.setPixelRatio(Math.min(window.devicePixelRatio || 1, tier.pixelRatio));
        renderer.toneMapping = THREE.NeutralToneMapping;  // keeps the brand colours true, unlike filmic curves
        renderer.toneMappingExposure = 1;
        renderer.shadowMap.enabled = tier.shadows;
        renderer.shadowMap.type = THREE.PCFSoftShadowMap;

        canvas.addEventListener('webglcontextlost', event => { event.preventDefault(); stopped = true; giveUp(); });

        const scene = new THREE.Scene();
        const camera = new THREE.PerspectiveCamera(30, 1, 10, 6000);

        const room = softRoom(THREE, renderer);
        scene.add(new THREE.HemisphereLight('white', 'white', 0.75));
        const sun = new THREE.DirectionalLight('white', 2.3);
        sun.castShadow = tier.shadows;
        sun.shadow.mapSize.set(2048, 2048);
        sun.shadow.radius = 7;
        sun.shadow.bias = -0.0006;
        sun.shadow.normalBias = 1.5;
        sun.shadow.intensity = 0.62;  // a wardrobe is lit from the room too: its shadows stay readable
        scene.add(sun, sun.target);

        // ---------- The door's cloth ----------
        const ripples = Array.from({ length: 4 }, () => new THREE.Vector4(0, 0, -100, 0));
        const uniforms = {
            uTime: { value: 0 },
            uMouse: { value: new THREE.Vector2(0, 0) },
            uPress: { value: 0 },
            uAmp: { value: 11 },
            uTop: { value: 0 },
            uDrop: { value: 1 },
            uRipples: { value: ripples },
            uColA: { value: new THREE.Color() },
            uColB: { value: new THREE.Color() },
            uStitch: { value: new THREE.Color() },
            uSplit: { value: new THREE.Vector2(0, 0) },  // x: seam position, y: 0 none, 1 vertical seam, 2 horizontal
            uSize: { value: new THREE.Vector2(1, 1) },
            uSew: { value: reduceMotion ? 1 : 0 },
        };
        // Not tone mapped: the mapper takes a fixed amount off every colour, expecting a sheen this matte cloth doesn't have, and the
        // doors' navy and terracotta would drift off their tokens
        const clothMaterial = new THREE.MeshStandardMaterial({ roughness: 0.93, metalness: 0, toneMapped: false });
        clothMaterial.onBeforeCompile = shader => {
            Object.assign(shader.uniforms, uniforms);
            shader.vertexShader = CLOTH_VERTEX_HEAD + shader.vertexShader
                .replace('#include <beginnormal_vertex>', CLOTH_NORMAL)
                .replace('#include <begin_vertex>', '#include <begin_vertex>\n transformed.z += heightAt(position.xy); vXY = position.xy;');
            shader.fragmentShader = CLOTH_FRAGMENT_HEAD + shader.fragmentShader
                .replace('#include <color_fragment>', CLOTH_COLOUR)
                .replace('#include <opaque_fragment>', '#include <opaque_fragment>\n' + CLOTH_SEAM);
        };
        const fabric = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), clothMaterial);
        fabric.receiveShadow = tier.shadows;
        fabric.renderOrder = -1;
        scene.add(fabric);

        // ---------- Rails ----------
        const colour = name => token(document.documentElement, name);
        const blob = tier.shadows ? null : shadowTexture(THREE);
        // A photo the scene can't draw (kept on another site, or it failed to load): the door shows it itself, framed, in its bay
        const plain = doors.map(door => door.classList.contains('door--photo-visible'));

        function railFor(index, door) {
            // What the owner hung in this wardrobe (Admin → Szafy na stronie głównej), then the photo
            const set = (chosenFor(door) || SETS[index % SETS.length]).slice(0, mode === 'panel' ? 1 : tier.garments);
            const photo = door && door.dataset.photo;
            if (photo) set.push({ kind: 'photo' });
            const rail = createRail(THREE, {
                items: set, tier, reduceMotion, colour, room, shadow: blob,
                sway: mode === 'panel' ? 0.7 : 1, seed: index * 2.6,
                // Garments turn toward the middle of the page
                turn: mode === 'panel' ? 0.6 : index === 0 ? 1 : -1,
            });
            const again = () => { layout(); if (reduceMotion) still(); };
            if (photo) rail.photo(photo, again, () => { plain[index] = true; again(); });
            scene.add(rail.group);
            return rail;
        }

        const rails = mode === 'panel' ? [railFor(0)] : doors.map((door, index) => railFor(index, door));

        // ---------- The wardrobe ----------
        // Boards with real depth, open at the front. The door's cloth is the back wall.
        const grain = grainTexture(THREE);
        const upright = grain.clone();
        upright.rotation = Math.PI / 2;
        upright.needsUpdate = true;
        const boardLook = map => new THREE.MeshStandardMaterial({ map, roughness: 0.6, metalness: 0, envMap: room, envMapIntensity: 0.45 });
        const boards = [boardLook(grain), boardLook(upright)];
        const fitting = new THREE.MeshStandardMaterial({ roughness: 0.32, metalness: 0.85, envMap: room, envMapIntensity: 1.2 });
        const unitBox = new THREE.BoxGeometry(1, 1, 1);
        const wardrobes = [];

        function wardrobe(n) {
            while (wardrobes.length <= n) {
                const group = new THREE.Group();
                const board = material => {
                    const mesh = new THREE.Mesh(unitBox, material);
                    mesh.castShadow = mesh.receiveShadow = tier.shadows;
                    group.add(mesh);
                    return mesh;
                };
                // The bracket that holds a long rail in the middle
                const post = new THREE.Mesh(new THREE.CylinderGeometry(1, 1, 1, 10), fitting);
                post.castShadow = tier.shadows;
                group.add(post);
                scene.add(group);
                wardrobes.push({ group, top: board(boards[0]), bottom: board(boards[0]), left: board(boards[1]), right: board(boards[1]), post });
            }
            return wardrobes[n];
        }

        // ---------- State ----------
        let width = 1;
        let height = 1;
        let hovered = -1;
        let stopped = false;
        let lastRing = 0;
        let ringIndex = 0;
        const pointer = new THREE.Vector2(0, 0);
        const pointerTarget = new THREE.Vector2(0, 0);
        let pressTarget = 0;
        let gust = 0;

        applyColours();
        layout();

        // ---------- Input ----------
        const toWorld = (clientX, clientY) => {
            const rect = root.getBoundingClientRect();
            return [clientX - rect.left - width / 2, height / 2 - (clientY - rect.top)];
        };

        root.addEventListener('pointermove', event => {
            const [x, y] = toWorld(event.clientX, event.clientY);
            pointerTarget.set(x, y);
            pressTarget = 1;
            hovered = mode === 'panel' ? 0 : doors.findIndex(door => door.contains(event.target));
            // A slow ring now and then while the pointer travels
            const now = performance.now();
            if (!reduceMotion && now - lastRing > 900) {
                lastRing = now;
                addRing(x, y, 0.45);
            }
        });
        root.addEventListener('pointerleave', () => { pressTarget = 0; hovered = -1; });
        root.addEventListener('pointerdown', event => {
            const [x, y] = toWorld(event.clientX, event.clientY);
            pointerTarget.set(x, y);
            if (reduceMotion) return;
            addRing(x, y, 1);
            gust = 1;
            rails.forEach(rail => rail.swing(0.5));
        });
        doors.forEach((door, index) => {
            door.addEventListener('focusin', () => {
                hovered = index;
                if (!reduceMotion) { gust = 1; rails[index].swing(0.4); }
            });
            door.addEventListener('focusout', () => { if (hovered === index) hovered = -1; });
        });

        function addRing(x, y, strength) {
            ripples[ringIndex].set(x, y, uniforms.uTime.value, strength);
            ringIndex = (ringIndex + 1) % ripples.length;
        }

        new ResizeObserver(() => { layout(); if (reduceMotion) still(); }).observe(root);
        new MutationObserver(() => { applyColours(); if (reduceMotion) still(); })
            .observe(document.documentElement, { attributes: true, attributeFilter: ['data-bs-theme'] });

        // ---------- Frame ----------
        const clock = new THREE.Clock();
        let slow = 0, frames = 0;

        function render(dt) {
            const t = clock.getElapsedTime();
            uniforms.uTime.value = t;

            const ease = 1 - Math.pow(0.001, dt);  // frame-rate independent smoothing
            pointer.lerp(pointerTarget, Math.min(1, ease * 2.5));
            uniforms.uMouse.value.copy(pointer);
            uniforms.uPress.value += (pressTarget - uniforms.uPress.value) * Math.min(1, ease * 1.5);
            uniforms.uSew.value = Math.min(1, (t - 0.15) / 1.4);
            gust *= Math.pow(0.02, dt);

            rails.forEach((rail, index) => rail.update(dt, t, pointer, uniforms.uPress.value, Math.max(gust, hovered === index ? 0.3 : 0)));
            renderer.render(scene, camera);
        }

        function still() {
            rails.forEach(rail => rail.settle());
            renderer.render(scene, camera);
        }

        // Settle the garments a slice at a time, yielding between slices, then start
        (function warm() {
            if (rails.every(rail => rail.warm(30))) start();
            else setTimeout(warm, 0);
        })();

        function start() {
            if (!reduceMotion && mode !== 'panel') rails.forEach(rail => rail.swing(0.8));
            if (reduceMotion) {
                still();
            } else {
                let previous = performance.now();
                animateWhileVisible(root, now => {
                    if (stopped) return;
                    const elapsed = now - previous;
                    previous = now;
                    render(Math.min(0.05, elapsed / 1000));

                    // A device that can't keep up gets fewer pixels before it gets a stutter
                    frames++;
                    slow += elapsed > 30 ? 1 : 0;
                    if (frames === 90) {
                        if (slow > 45) renderer.setPixelRatio(1);
                        frames = slow = 0;
                    }
                }, () => { previous = performance.now(); });
            }

            // The canvas fades in over the waiting photo; the photo leaves once it is covered
            requestAnimationFrame(() => root.classList.add('has-fabric-scene'));
            setTimeout(() => root.classList.remove('fabric-waiting'), 500);
        }

        // ---------- Layout ----------
        function layout() {
            const rect = root.getBoundingClientRect();
            width = Math.max(1, Math.round(rect.width));
            height = Math.max(1, Math.round(rect.height));
            renderer.setSize(width, height, false);

            // 1 world unit = 1 CSS pixel on the fabric plane
            camera.aspect = width / height;
            camera.position.set(0, 0, (height / 2) / Math.tan(THREE.MathUtils.degToRad(camera.fov / 2)));
            camera.updateProjectionMatrix();

            sun.position.set(-width * 0.34, height * 0.7, 1100);
            const reach = Math.max(width, height) * 0.8;
            Object.assign(sun.shadow.camera, { left: -reach, right: reach, top: reach, bottom: -reach, near: 100, far: 3000 });
            sun.shadow.camera.updateProjectionMatrix();

            const margin = 80;
            fabric.geometry.dispose();
            fabric.geometry = new THREE.PlaneGeometry(width + margin * 2, height + margin * 2,
                Math.min(220, Math.ceil(width / 7)), Math.min(150, Math.ceil(height / 7)));
            uniforms.uSize.value.set(width, height);
            uniforms.uTop.value = height / 2 + margin;
            uniforms.uDrop.value = height + margin * 2;

            // The seam: the centre of the gap between the two doors
            const seam = root.querySelector('.home-doors__seam');
            if (seam && doors.length > 1) {
                const s = seam.getBoundingClientRect();
                const vertical = s.height > s.width;
                uniforms.uSplit.value.set(
                    vertical ? s.left + s.width / 2 - rect.left - width / 2 : height / 2 - (s.top + s.height / 2 - rect.top),
                    vertical ? 1 : 2);
            } else {
                uniforms.uSplit.value.set(0, 0);
            }

            if (mode === 'panel') rails[0].place(panelSpace(rect, rails[0]));
            else layoutWardrobes(rect);
        }

        function clamp(value, low, high) { return Math.max(low, Math.min(high, value)); }

        // Each wardrobe fills its bay, or the two bays when the doors stand side by side. Its front is drawn where the bay is on
        // the page; the rest goes back from there, so the inside is seen in perspective.
        function layoutWardrobes(rect) {
            const cameraZ = camera.position.z;
            const bays = doors.map(door => door.querySelector('.door__bay')?.getBoundingClientRect());
            const usable = bay => bay && bay.width > 0 && bay.height > 0;
            const beside = doors.length > 1 && usable(bays[0]) && usable(bays[1])
                && bays[1].left >= bays[0].right && Math.abs(bays[0].top - bays[1].top) < bays[0].height / 2;
            const sets = beside ? [[0, 1]] : doors.map((_, index) => [index]);
            wardrobes.forEach(w => { w.group.visible = false; });

            const spaces = doors.map(() => null);
            sets.forEach((members, n) => {
                const own = members.map(index => bays[index]);
                if (!own.every(usable)) return;
                // The bays, in scene pixels on the wall (x right, y up, from the canvas centre)
                const x = value => value - rect.left - width / 2, y = value => height / 2 - (value - rect.top);
                const box = {
                    left: x(Math.min(...own.map(b => b.left))), right: x(Math.max(...own.map(b => b.right))),
                    top: y(Math.min(...own.map(b => b.top))), bottom: y(Math.max(...own.map(b => b.bottom))),
                };
                const tall = box.top - box.bottom, wide = box.right - box.left;
                if (tall < 150 || wide < 200) return;

                const depth = clamp(tall * 0.42, 64, 170);
                const front = (cameraZ - depth) / cameraZ;       // what is nearer looks bigger: the front is drawn smaller to land on the bay
                const board = clamp(tall * 0.045, 10, 18) * front;
                const L = box.left * front, R = box.right * front, T = box.top * front, B = box.bottom * front;
                const behind = -40;                             // the boards run on behind the cloth, which folds against them
                const zMid = (depth + behind) / 2, zLong = depth - behind;

                const w = wardrobe(n);
                w.group.visible = true;
                w.top.position.set((L + R) / 2, T - board / 2, zMid);
                w.top.scale.set(R - L, board, zLong);
                w.bottom.position.set((L + R) / 2, B + board / 2, zMid);
                w.bottom.scale.set(R - L, board, zLong);
                w.left.position.set(L + board / 2, (T + B) / 2, zMid);
                w.left.scale.set(board, T - B - board * 2, zLong);
                w.right.position.set(R - board / 2, (T + B) / 2, zMid);
                w.right.scale.set(board, T - B - board * 2, zLong);
                grain.repeat.set(Math.max(1, Math.round((R - L) / 420)), 1);
                upright.repeat.set(Math.max(1, Math.round((T - B) / 420)), 1);

                // Inside, at the depth the rail hangs at
                const z = depth * 0.5;
                const view = (cameraZ - z) / cameraZ;
                const inside = { left: L + board, right: R - board, top: T - board, bottom: B + board };
                const middle = members.length > 1
                    ? x((own[0].right + own[1].left) / 2) * view
                    : null;
                const pad = 16;

                const plans = members.map((index, m) => {
                    const rail = rails[index];
                    const low = m === 0 ? inside.left : middle, high = middle === null || m === 1 ? inside.right : middle;
                    const room = high - low - pad * 2;
                    const byHeight = Math.min(290, (inside.top - inside.bottom) / (rail.above + rail.below + 0.08));
                    // As many garments as hang at close to full size; the photo always stays
                    let count = rail.garments, size = 0;
                    for (; count >= 1; count--) {
                        size = Math.min(byHeight, room / rail.need(count));
                        if (size >= byHeight * 0.75) break;
                    }
                    count = Math.max(1, count);
                    return { index, m, rail, low, high, count, size };
                });
                // One size for the whole wardrobe: the two halves are one piece of furniture
                const size = Math.min(...plans.map(plan => plan.size));
                if (size < 72) return;

                const railY = inside.top - (plans[0].rail.above + 0.03) * size;
                plans.forEach(plan => {
                    if (plain[plan.index]) return;
                    const start = members.length > 1 ? plan.m === 0 : plan.index % 2 === 0;
                    spaces[plan.index] = {
                        size, z, view, y: railY, garments: plan.count,
                        left: plan.low, right: plan.high,
                        inLeft: plan.low + pad, inRight: plan.high - pad,
                        openRight: members.length > 1 && plan.m === 0, openLeft: members.length > 1 && plan.m === 1,
                        // The photo hangs by the seam. Nothing slides in through the wardrobe's side: what hangs here opens swinging.
                        photoSide: start ? 1 : -1,
                        from: 0,
                    };
                });

                w.post.visible = members.length > 1;
                if (members.length > 1) {
                    w.post.position.set(middle, (inside.top + railY) / 2, z);
                    w.post.scale.set(3.2, inside.top - railY + 4, 3.2);
                }
            });

            rails.forEach((rail, index) => {
                rail.place(spaces[index]);
                // No room for the rail, or a photo that didn't load: it shows as a framed image instead of being lost
                if (doors[index].dataset.photo) doors[index].classList.toggle('door--photo-visible', !spaces[index]);
            });
        }

        // The sign-in panel: one garment on a short rail between the logo and the text under it, kept near the logo (the sign-up
        // panel is tall, and the garment should be seen with the first screen of the form)
        function panelSpace(panelRect, rail) {
            const logo = root.querySelector('.signin__logo');
            const copy = root.querySelector('.signin__brand-copy');
            if (!logo || !copy) return null;
            const top = logo.getBoundingClientRect().bottom + 24;
            const bottom = Math.min(copy.getBoundingClientRect().top - 16, top + 300);
            const left = panelRect.left + 24, right = panelRect.right - 24;
            if (bottom <= top || right <= left) return null;
            const size = Math.min(270, (bottom - top) / 1.34, (right - left) / (rail.need(1) - 0.06));
            if (size < 74) return null;
            const x = value => value - panelRect.left - width / 2;
            return {
                size, y: height / 2 - (top - panelRect.top),
                left: x(left) - size * 0.12, right: x(right) + size * 0.12,
                from: 1,
            };
        }

        function applyColours() {
            // One oak for the wardrobe, the hangers and the photo's frame; quieter in the dark theme
            const dark = document.documentElement.getAttribute('data-bs-theme') === 'dark';
            boards.forEach(material => material.color.copy(oak(THREE, colour)).multiplyScalar(dark ? 0.72 : 1));
            fitting.color.set(colour('--kk-navy-300'));
            const doorColour = (door, fallback) => token(door || root, '--kk-door-fabric') || token(document.documentElement, fallback);
            uniforms.uColA.value.set(doorColour(doors[0], '--kk-navy-800'));
            uniforms.uColB.value.set(doorColour(doors[1], '--kk-terracotta-700'));
            uniforms.uStitch.value.set(token(document.documentElement, '--kk-stitch'));
            rails.forEach(rail => rail.recolour());
        }
    }

    // ---------- Helpers ----------
    function token(element, name) {
        return getComputedStyle(element).getPropertyValue(name).trim();
    }

    // A dim room with two soft windows, turned into image-based light: what makes cloth look lit from around it, not from a lamp
    function softRoom(THREE, renderer) {
        const room = new THREE.Scene();
        room.add(new THREE.Mesh(new THREE.BoxGeometry(20, 20, 20),
            new THREE.MeshBasicMaterial({ color: new THREE.Color(0.32, 0.33, 0.35), side: THREE.BackSide })));
        const light = (w, h, x, y, z, strength) => {
            const panel = new THREE.Mesh(new THREE.PlaneGeometry(w, h),
                new THREE.MeshBasicMaterial({ color: new THREE.Color(strength, strength, strength), side: THREE.DoubleSide }));
            panel.position.set(x, y, z);
            panel.lookAt(0, 0, 0);
            room.add(panel);
        };
        light(9, 6, -7, 7, 6, 3.2);
        light(6, 6, 8, 2, 5, 1.2);
        const generator = new THREE.PMREMGenerator(renderer);
        const target = generator.fromScene(room, 0.06);
        generator.dispose();
        return target.texture;
    }

    // Oak grain: long streaks that meet at the ends, so the texture repeats along a board
    function grainTexture(THREE) {
        const canvas = document.createElement('canvas');
        canvas.width = 512;
        canvas.height = 128;
        const g = canvas.getContext('2d');
        g.fillStyle = 'white';
        g.fillRect(0, 0, 512, 128);
        let seed = 7;
        const random = () => (seed = seed * 16807 % 2147483647) / 2147483647;
        for (let i = 0; i < 80; i++) {
            const y = random() * 128;
            g.strokeStyle = `rgb(0 0 0 / ${0.02 + random() * 0.055})`;
            g.lineWidth = 0.6 + random() * 1.8;
            g.beginPath();
            g.moveTo(0, y);
            g.bezierCurveTo(170, y + (random() - 0.5) * 12, 340, y + (random() - 0.5) * 12, 512, y);
            g.stroke();
        }
        const texture = new THREE.CanvasTexture(canvas);
        texture.colorSpace = THREE.SRGBColorSpace;
        texture.wrapS = texture.wrapT = THREE.RepeatWrapping;
        texture.center.set(0.5, 0.5);
        texture.anisotropy = 4;
        return texture;
    }

    function shadowTexture(THREE) {
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = 128;
        const g = canvas.getContext('2d');
        const gradient = g.createRadialGradient(64, 64, 4, 64, 64, 64);
        gradient.addColorStop(0, 'rgb(0 0 0 / 0.7)');
        gradient.addColorStop(0.55, 'rgb(0 0 0 / 0.28)');
        gradient.addColorStop(1, 'rgb(0 0 0 / 0)');
        g.fillStyle = gradient;
        g.fillRect(0, 0, 128, 128);
        return new THREE.CanvasTexture(canvas);
    }

    function webglAvailable() {
        try {
            const canvas = document.createElement('canvas');
            return !!(canvas.getContext('webgl2') || canvas.getContext('webgl'));
        } catch {
            return false;
        }
    }

    // On a phone: after the first scroll, touch or key, once the page has loaded (PageSpeed never does any of these)
    function afterInteraction(fn) {
        const events = ['pointerdown', 'touchstart', 'click', 'scroll', 'wheel', 'keydown'];
        const go = () => {
            events.forEach(name => window.removeEventListener(name, go, true));
            afterLoad(fn);
        };
        events.forEach(name => window.addEventListener(name, go, { capture: true, passive: true }));
    }

    function afterLoad(fn) {
        const idle = window.requestIdleCallback || (cb => setTimeout(cb, 200));
        if (document.readyState === 'complete') idle(fn, { timeout: 2000 });
        else window.addEventListener('load', () => idle(fn, { timeout: 2000 }), { once: true });
    }

    function whenNear(element, fn) {
        if (!('IntersectionObserver' in window)) { fn(); return; }
        const observer = new IntersectionObserver(entries => {
            if (entries.some(entry => entry.isIntersecting)) { observer.disconnect(); fn(); }
        }, { rootMargin: '300px 0px' });
        observer.observe(element);
    }

    // Calls step(now) every frame while the element is on screen and the tab is visible
    function animateWhileVisible(element, step, onResume) {
        let visible = false;
        let frame = 0;
        const loop = now => { frame = requestAnimationFrame(loop); step(now); };
        const update = () => {
            const run = visible && !document.hidden;
            if (run && !frame) { onResume(); frame = requestAnimationFrame(loop); }
            else if (!run && frame) { cancelAnimationFrame(frame); frame = 0; }
        };
        new IntersectionObserver(([entry]) => { visible = entry.isIntersecting; update(); }).observe(element);
        document.addEventListener('visibilitychange', update);
    }
}, { when: '[data-fabric-scene]' });

// ---------- Shaders ----------
// The door's cloth hangs from the top: long folds, deeper further down, breathing slowly, with a lift under the pointer and up to
// four rings from taps. It's the standard material underneath, so it takes the room's light and the garments' shadows.
const CLOTH_VERTEX_HEAD = /* glsl */ `
uniform float uTime;
uniform vec2 uMouse;
uniform float uPress;
uniform float uAmp;
uniform float uTop;
uniform float uDrop;
uniform vec4 uRipples[4];
varying vec2 vXY;

float heightAt(vec2 p) {
    float fall = clamp((uTop - p.y) / uDrop, 0.0, 1.0);
    float wander = sin(p.y * 0.0065 + 0.6) * 1.3;
    float folds = sin(p.x * 0.019 + wander + uTime * 0.16) + 0.55 * sin(p.x * 0.043 + 1.7 - wander * 0.7 - uTime * 0.11);
    float h = uAmp * (0.3 + 0.9 * fall) * folds;
    vec2 d = p - uMouse;
    float r2 = dot(d, d);
    float dist = sqrt(r2);
    h += uPress * 16.0 * exp(-r2 / 11000.0);
    h += uPress * 2.5 * sin(dist * 0.045 - uTime * 4.5) * exp(-dist / 170.0);
    for (int i = 0; i < 4; i++) {
        vec4 r = uRipples[i];
        float age = uTime - r.z;
        if (age > 0.0 && age < 3.2) {
            float front = age * 240.0;
            float dd = distance(p, r.xy) - front;
            h += r.w * 7.0 * sin(dd * 0.055) * exp(-abs(dd) / 70.0) * (1.0 - age / 3.2);
        }
    }
    return h;
}
`;

const CLOTH_NORMAL = /* glsl */ `
float clothE = 3.0;
float clothX = heightAt(position.xy + vec2(clothE, 0.0)) - heightAt(position.xy - vec2(clothE, 0.0));
float clothY = heightAt(position.xy + vec2(0.0, clothE)) - heightAt(position.xy - vec2(0.0, clothE));
vec3 objectNormal = normalize(vec3(-clothX, -clothY, 2.0 * clothE));
`;

// CLOTH_GAIN: what the lights make of a flat stretch of cloth, cancelled, so it lands on the door's token
const CLOTH_FRAGMENT_HEAD = /* glsl */ `
#define CLOTH_GAIN 1.1
uniform vec3 uColA;
uniform vec3 uColB;
uniform vec3 uStitch;
uniform vec2 uSplit;
uniform vec2 uSize;
uniform float uSew;
varying vec2 vXY;
`;

// Plain weave in the door's colour
const CLOTH_COLOUR = /* glsl */ `
float clothSide = 0.0;
if (uSplit.y > 1.5) clothSide = step(vXY.y, uSplit.x);
else if (uSplit.y > 0.5) clothSide = step(uSplit.x, vXY.x);
vec2 weaveQ = vXY / 4.0;
vec2 weaveCell = floor(weaveQ);
vec2 weaveF = fract(weaveQ);
float weaveOver = mod(weaveCell.x + weaveCell.y, 2.0);
float weaveThread = mix(sin(weaveF.y * 3.14159), sin(weaveF.x * 3.14159), weaveOver);
diffuseColor.rgb = mix(uColA, uColB, clothSide) * (0.88 + 0.16 * weaveThread) * CLOTH_GAIN;
`;

// The seam between two doors folds in slightly and carries the running stitch, sewn in from the start of the seam
const CLOTH_SEAM = /* glsl */ `
if (uSplit.y > 0.5) {
    bool seamVertical = uSplit.y < 1.5;
    float seamAcross = seamVertical ? vXY.x - uSplit.x : vXY.y - uSplit.x;
    float seamAlong = seamVertical ? uSize.y * 0.5 - vXY.y : vXY.x + uSize.x * 0.5;
    float seamTotal = seamVertical ? uSize.y : uSize.x;
    gl_FragColor.rgb *= 1.0 - 0.3 * exp(-abs(seamAcross) / 5.0);
    float seamDash = step(mod(seamAlong, 20.0), 12.0);
    float seamLine = 1.0 - smoothstep(1.4, 2.4, abs(seamAcross));
    float seamSewn = step(seamAlong, uSew * seamTotal);
    gl_FragColor.rgb = mix(gl_FragColor.rgb, uStitch, seamLine * seamDash * seamSewn);
}
`;
