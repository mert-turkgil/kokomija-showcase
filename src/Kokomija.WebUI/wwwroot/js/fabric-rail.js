// ============================================
// KOKOMIJA - the clothes rail (Three.js module, loaded by fabric-scene.js)
//
// Garments hanging on a rail with real cloth physics. Each one is a sheet of particles cut from its outline and joined by
// springs that resist stretching far more than folding, then pinned to a hanger a little narrower than its shoulders: gravity
// and that slack make the folds, nothing is modelled. The pointer pushes the cloth aside as a soft sphere, and the hangers
// swing on the rail.
//
// The sheet is the middle of the garment. What is drawn is a front and a back, each lifted off the sheet by the garment's
// thickness: they meet in a rounded edge where the garment is sewn shut (sides, shoulders, sleeves) and stay apart where it is
// open (hem, cuffs, neck, waist), so the lining shows there. A garment is fullest down its middle and over the hanger, so light
// falls off toward its sides the way it does on a body of cloth. The hanger is inside, as in a shop: only its hook and the bit
// in the neck or the waist are seen. Each garment is turned a little on its hook, which is what shows that it has a body. The owner's photo hangs
// beside them as a framed print.
//
// Everything is simulated in units of one garment width, so a door of any size only changes the group's scale, never the
// physics. Colours arrive as token names: this file holds none of its own.
// ============================================

const STEP = 1 / 60;
const GRAVITY = 7;
const DAMPING = 0.986;
const STRETCH = 0.92;      // how hard a spring pulls back when stretched
const SQUEEZE = 0.1;       // and when squeezed: low, so cloth buckles into folds
const BEND = 0.05;
const HANGER_NARROWS = 0.88;  // shoulders wider than the hanger: the slack that folds
const REST_ANGLE_LIMIT = 0.32;
const DRAPE = 0.055;       // how firmly cloth returns to the way it falls
const KEEP = 0.035;         // how firmly a garment keeps its cut sideways: a sleeve stays clear of the body
const FOLD_DEPTH = 0.085;  // deepest fold, at the hem, in garment widths
const EDGE_ROUND = 0.13;   // how far in from a sewn edge a garment stops being an edge
const BODY_ROUND = 0.42;   // and how far in it goes on filling out: the middle is the fullest
const HANGER_SINK = 0.05;  // the hanger under the shoulder line, in garment widths
const HANGER_COVER = 0.034; // the least depth the cloth keeps over the hanger
const SEAM_WIDTH = 0.075;  // the dip along a seam inside the outline (an armhole)
const SEAM_DIP = 0.68;     // how much of its depth a garment loses in a seam: what sets a sleeve off from the body
const POINTER = 0.36;      // how hard the pointer pushes cloth: a touch, like the nudge the framed photo gets
const YAW = 0.4;           // how far a garment is turned on its hook, in radians
const GAP = 0.62;          // garments on a rail, as a share of one's width: they overlap a little, as on a real rail
const ROOM = 1.14;         // the rail one garment takes
const FRAME_GAP = 0.16;    // between the framed photo and the nearest garment
const FRAME_TOP = 0.2;     // the photo's top edge, below the rail
const FRAME_SIZE = 0.98;   // its longer side
const CUP_DEPTH = 0.045;   // how far a bra's cup stands off the band, at its fullest

// Outlines in units, front view, top up: M/L/Q paths. `pins` are the stretches held by the hanger. `details` are drawn onto the cloth.
// `open` lists the path steps whose edge is an opening (hem, cuff, neck, waist, leg); every other edge is sewn shut. `thick` is
// half the garment's depth. `hanger`: 'shoulders' lies under the shoulder line, 'waist' is the bar of a hanger, held inside
// a waistband, a cuff or a fold, or carrying straps. A `cup` detail stands off the front.
// The owner picks from these in Admin → Szafy na stronie głównej (WardrobeItems.Kinds lists the same names); a new one is a request
// to the developer from that page.
const GARMENTS = {
    tee: {
        scale: 0.86,
        hanger: 'shoulders',
        thick: 0.052,
        open: [1, 4, 6, 8],
        path: [['M', -0.33, -0.56], ['L', 0.33, -0.56], ['L', 0.34, 0.12], ['L', 0.54, -0.06], ['L', 0.66, 0.16], ['L', 0.2, 0.5],
            ['Q', 0, 0.36, -0.2, 0.5], ['L', -0.66, 0.16], ['L', -0.54, -0.06], ['L', -0.34, 0.12]],
        pins: [[0.2, 0.5, 0.5, 0.28], [-0.2, 0.5, -0.5, 0.28]],
        details: [
            { seam: [[0.34, 0.12], [0.42, 0.34]] },
            { seam: [[-0.34, 0.12], [-0.42, 0.34]] },
            { rib: [[0.2, 0.5], [0, 0.36], [-0.2, 0.5], [-0.25, 0.46], [0, 0.29], [0.25, 0.46]] },
            { hem: [[-0.33, -0.51], [0.33, -0.51]] },
            { hem: [[0.5, -0.03], [0.62, 0.17]] },
            { hem: [[-0.5, -0.03], [-0.62, 0.17]] },
        ],
    },
    hoodie: {
        scale: 0.8,
        hanger: 'shoulders',
        hood: true,
        thick: 0.076,
        open: [1, 5, 8, 11],
        // The sleeves hang apart from the body, joined to it only at the armhole: what is behind shows between them
        path: [['M', -0.4, -0.62], ['L', 0.4, -0.62], ['L', 0.4, 0.07], ['L', 0.46, 0.1], ['L', 0.63, -0.56], ['L', 0.81, -0.5], ['L', 0.53, 0.34],
            ['Q', 0.44, 0.45, 0.22, 0.47], ['Q', 0, 0.36, -0.22, 0.47], ['Q', -0.44, 0.45, -0.53, 0.34],
            ['L', -0.81, -0.5], ['L', -0.63, -0.56], ['L', -0.46, 0.1], ['L', -0.4, 0.07]],
        pins: [[0.22, 0.47, 0.48, 0.38], [-0.22, 0.47, -0.48, 0.38]],
        details: [
            { seam: [[0.43, 0.09], [0.47, 0.38]] },
            { seam: [[-0.43, 0.09], [-0.47, 0.38]] },
            { rib: [[-0.4, -0.62], [0.4, -0.62], [0.4, -0.53], [-0.4, -0.53]] },
            { rib: [[0.63, -0.56], [0.81, -0.5], [0.782, -0.414], [0.603, -0.474]] },
            { rib: [[-0.63, -0.56], [-0.81, -0.5], [-0.782, -0.414], [-0.603, -0.474]] },
            { pocket: [[-0.27, -0.53], [0.27, -0.53], [0.2, -0.2], [-0.2, -0.2]] },
            { cord: [[-0.08, 0.38], [-0.085, 0.14]] },
            { cord: [[0.08, 0.38], [0.085, 0.16]] },
        ],
    },
    briefs: {
        scale: 0.72,
        hanger: 'waist',
        thick: 0.04,
        open: [1, 3, 5],
        path: [['M', -0.5, 0.32], ['L', 0.5, 0.32], ['L', 0.47, 0.05], ['Q', 0.2, -0.05, 0.1, -0.42], ['L', -0.1, -0.42],
            ['Q', -0.2, -0.05, -0.47, 0.05]],
        pins: [[-0.5, 0.32, 0.5, 0.32]],
        details: [
            { rib: [[-0.5, 0.32], [0.5, 0.32], [0.495, 0.22], [-0.495, 0.22]] },
            { hem: [[-0.49, 0.235], [0.49, 0.235]] },
            { trim: [[0.47, 0.05], [0.346, -0.017], [0.243, -0.118], [0.161, -0.252], [0.1, -0.42]] },
            { trim: [[-0.47, 0.05], [-0.346, -0.017], [-0.243, -0.118], [-0.161, -0.252], [-0.1, -0.42]] },
            { seam: [[0.2, 0.22], [0.17, -0.06], [0.11, -0.27], [0.085, -0.4]] },
            { seam: [[-0.2, 0.22], [-0.17, -0.06], [-0.11, -0.27], [-0.085, -0.4]] },
            { hem: [[0.1, -0.3], [-0.1, -0.3]] },
            { hem: [[0.1, -0.38], [-0.1, -0.38]] },
        ],
    },
    // A pair joined at the cuffs, the way a shop hangs them, feet turned out; the bar holds both cuffs open
    socks: {
        scale: 0.62,
        hanger: 'waist',
        thick: 0.03,
        open: [1],
        path: [['M', -0.36, 0.32], ['L', 0.36, 0.32], ['L', 0.36, -0.2], ['Q', 0.4, -0.27, 0.52, -0.27], ['Q', 0.64, -0.27, 0.64, -0.36],
            ['Q', 0.64, -0.45, 0.5, -0.45], ['L', 0.18, -0.45], ['Q', 0.07, -0.45, 0.07, -0.33], ['L', 0.07, 0.12], ['Q', 0, 0.18, -0.07, 0.12],
            ['L', -0.07, -0.33], ['Q', -0.07, -0.45, -0.18, -0.45], ['L', -0.5, -0.45], ['Q', -0.64, -0.45, -0.64, -0.36],
            ['Q', -0.64, -0.27, -0.52, -0.27], ['Q', -0.4, -0.27, -0.36, -0.2]],
        pins: [[-0.36, 0.32, 0.36, 0.32]],
        details: [
            { rib: [[-0.36, 0.32], [0.36, 0.32], [0.36, 0.2], [-0.36, 0.2]] },
            { hem: [[-0.355, 0.205], [0.355, 0.205]] },
            // Heels and toes knitted thicker
            { rib: [[0.07, -0.3], [0.19, -0.32], [0.21, -0.45], [0.18, -0.45], [0.11, -0.44], [0.07, -0.36]] },
            { rib: [[-0.07, -0.3], [-0.19, -0.32], [-0.21, -0.45], [-0.18, -0.45], [-0.11, -0.44], [-0.07, -0.36]] },
            { rib: [[0.52, -0.27], [0.6, -0.29], [0.64, -0.36], [0.6, -0.43], [0.5, -0.45], [0.47, -0.36]] },
            { rib: [[-0.52, -0.27], [-0.6, -0.29], [-0.64, -0.36], [-0.6, -0.43], [-0.5, -0.45], [-0.47, -0.36]] },
        ],
    },
    // A bralette on the bar of a hanger by its wide straps (narrow ones would come apart in the coarser cloth of a phone)
    bra: {
        scale: 0.8,
        hanger: 'waist',
        thick: 0.04,
        open: [],
        path: [['M', -0.6, -0.36], ['L', 0.6, -0.36], ['L', 0.6, -0.2], ['Q', 0.5, -0.16, 0.46, 0.02], ['L', 0.5, 0.5], ['L', 0.37, 0.5],
            ['L', 0.33, 0.14], ['Q', 0.2, 0.2, 0.07, 0.04], ['Q', 0, -0.06, -0.07, 0.04], ['Q', -0.2, 0.2, -0.33, 0.14],
            ['L', -0.37, 0.5], ['L', -0.5, 0.5], ['L', -0.46, 0.02], ['Q', -0.5, -0.16, -0.6, -0.2]],
        pins: [[0.37, 0.5, 0.5, 0.5], [-0.37, 0.5, -0.5, 0.5]],
        details: [
            { rib: [[-0.6, -0.36], [0.6, -0.36], [0.6, -0.26], [-0.6, -0.26]] },
            { hem: [[-0.59, -0.335], [0.59, -0.335]] },
            { cup: [[0.08, 0.02], [0.2, 0.13], [0.33, 0.12], [0.43, -0.02], [0.44, -0.22], [0.08, -0.22]] },
            { cup: [[-0.08, 0.02], [-0.2, 0.13], [-0.33, 0.12], [-0.43, -0.02], [-0.44, -0.22], [-0.08, -0.22]] },
            { seam: [[0.22, 0.14], [0.25, -0.02], [0.24, -0.22]] },
            { seam: [[-0.22, 0.14], [-0.25, -0.02], [-0.24, -0.22]] },
        ],
    },
    // A hand towel folded over the bar, its two layers apart at the hem; a woven border near the hem
    towel: {
        scale: 0.72,
        hanger: 'waist',
        thick: 0.07,
        open: [1],
        path: [['M', -0.45, -0.68], ['L', 0.45, -0.68], ['L', 0.45, 0.32], ['L', -0.45, 0.32]],
        pins: [[-0.45, 0.32, 0.45, 0.32]],
        details: [
            { rib: [[-0.45, -0.55], [0.45, -0.55], [0.45, -0.46], [-0.45, -0.46]] },
            { rib: [[-0.45, -0.42], [0.45, -0.42], [0.45, -0.4], [-0.45, -0.4]] },
            { hem: [[-0.45, -0.64], [0.45, -0.64]] },
        ],
    },
};

// ---------- Outline ----------
// Each point also says which step of the path drew the edge that ends at it
function outline(path) {
    const points = [];
    let x = 0, y = 0;
    path.forEach(([op, ...v], step) => {
        if (op === 'Q') {
            const [cx, cy, ex, ey] = v;
            for (let i = 1; i <= 10; i++) {
                const t = i / 10, u = 1 - t;
                points.push([u * u * x + 2 * u * t * cx + t * t * ex, u * u * y + 2 * u * t * cy + t * t * ey, step]);
            }
            x = ex; y = ey;
        } else {
            [x, y] = v;
            points.push([x, y, step]);
        }
    });
    return points;
}

function inside(polygon, x, y) {
    let hit = false;
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        const xi = polygon[i][0], yi = polygon[i][1], xj = polygon[j][0], yj = polygon[j][1];
        if ((yi > y) !== (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) hit = !hit;
    }
    return hit;
}

function closestOnSegment(px, py, ax, ay, bx, by) {
    const dx = bx - ax, dy = by - ay;
    const t = Math.max(0, Math.min(1, ((px - ax) * dx + (py - ay) * dy) / (dx * dx + dy * dy || 1)));
    const x = ax + dx * t, y = ay + dy * t;
    return [x, y, (x - px) ** 2 + (y - py) ** 2];
}

function nearestEdge(polygon, x, y) {
    let best = [x, y, Infinity];
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        const c = closestOnSegment(x, y, polygon[j][0], polygon[j][1], polygon[i][0], polygon[i][1]);
        if (c[2] < best[2]) best = c;
    }
    return best;
}

// ---------- Cloth ----------
// A grid clipped to the outline: nodes just outside are snapped onto it, so the edge is smooth, not a staircase.
function makeCloth(kind, cell) {
    const polygon = outline(kind.path);
    const xs = polygon.map(p => p[0]), ys = polygon.map(p => p[1]);
    const left = Math.min(...xs), right = Math.max(...xs), bottom = Math.min(...ys), top = Math.max(...ys);
    const cols = Math.ceil((right - left) / cell) + 1, rows = Math.ceil((top - bottom) / cell) + 1;
    const grid = new Int32Array(cols * rows).fill(-1);
    const rest = [];

    for (let row = 0; row < rows; row++) {
        for (let col = 0; col < cols; col++) {
            let x = left + col * cell, y = bottom + row * cell;
            if (!inside(polygon, x, y)) {
                const edge = nearestEdge(polygon, x, y);
                if (edge[2] > cell * cell * 0.7) continue;
                x = edge[0]; y = edge[1];
            }
            grid[row * cols + col] = rest.length / 2;
            rest.push(x, y);
        }
    }

    const at = (col, row) => (col < 0 || row < 0 || col >= cols || row >= rows ? -1 : grid[row * cols + col]);
    const middleIn = (a, b) => inside(polygon, (rest[a * 2] + rest[b * 2]) / 2, (rest[a * 2 + 1] + rest[b * 2 + 1]) / 2);

    const triangles = [];
    const triangle = (a, b, c) => {
        if (a < 0 || b < 0 || c < 0) return;
        const x = (rest[a * 2] + rest[b * 2] + rest[c * 2]) / 3, y = (rest[a * 2 + 1] + rest[b * 2 + 1] + rest[c * 2 + 1]) / 3;
        if (inside(polygon, x, y)) triangles.push(a, b, c);
    };
    for (let row = 0; row < rows - 1; row++) {
        for (let col = 0; col < cols - 1; col++) {
            const a = at(col, row), b = at(col + 1, row), c = at(col, row + 1), d = at(col + 1, row + 1);
            if (a >= 0 && d >= 0) { triangle(a, b, d); triangle(a, d, c); }
            else { triangle(a, b, c); triangle(b, d, c); }
        }
    }

    const links = [];
    const link = (a, b, type) => {
        if (a < 0 || b < 0 || !middleIn(a, b)) return;
        links.push(a, b, Math.hypot(rest[a * 2] - rest[b * 2], rest[a * 2 + 1] - rest[b * 2 + 1]), type);
    };
    for (let row = 0; row < rows; row++) {
        for (let col = 0; col < cols; col++) {
            const a = at(col, row);
            link(a, at(col + 1, row), 0);
            link(a, at(col, row + 1), 0);
            link(a, at(col + 1, row + 1), 0);
            link(at(col + 1, row), at(col, row + 1), 0);
            link(a, at(col + 2, row), 1);
            link(a, at(col, row + 2), 1);
        }
    }

    const pinned = new Uint8Array(rest.length / 2);
    kind.pins.forEach(([ax, ay, bx, by]) => {
        for (let i = 0; i < pinned.length; i++) {
            if (closestOnSegment(rest[i * 2], rest[i * 2 + 1], ax, ay, bx, by)[2] < cell * cell * 0.5) pinned[i] = 1;
        }
    });

    // Thickness: nothing at a sewn edge, rounding up quickly, then filling out slowly to the middle; a dip along the armhole
    // seams; fuller at the top, where the hanger is, than at the hem, where front and back fall together. Over the hanger the
    // cloth never gets thinner than the hanger is.
    const sewn = [];
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        if (!kind.open.includes(polygon[i][2])) sewn.push([polygon[j][0], polygon[j][1], polygon[i][0], polygon[i][1]]);
    }
    const seams = kind.details.filter(d => d.seam).flatMap(d => d.seam.slice(1).map((p, i) => [...d.seam[i], ...p]));
    const pocket = kind.details.find(d => d.pocket)?.pocket;
    const cups = kind.details.filter(d => d.cup).map(d => d.cup);
    const distance = (segments, x, y) => Math.sqrt(segments.reduce((best, s) => Math.min(best, closestOnSegment(x, y, s[0], s[1], s[2], s[3])[2]), Infinity));
    const round = d => { const u = 1 - Math.min(1, d); return Math.sqrt(1 - u * u); };
    const thick = new Float32Array(rest.length / 2);
    const puff = new Float32Array(rest.length / 2);
    const held = kind.pins.map(([ax, ay, bx, by]) => [ax, ay - HANGER_SINK, bx, by - HANGER_SINK]);
    for (let i = 0; i < thick.length; i++) {
        const x = rest[i * 2], y = rest[i * 2 + 1];
        const down = (top - y) / (top - bottom);
        const edge = distance(sewn, x, y);
        let t = kind.thick * (0.5 * round(edge / EDGE_ROUND) + 0.5 * round(edge / BODY_ROUND));
        if (seams.length) t *= 1 - SEAM_DIP + SEAM_DIP * round(distance(seams, x, y) / SEAM_WIDTH);
        t *= 1 - 0.4 * down;
        const over = 1 - Math.min(1, distance(held, x, y) / 0.09);
        if (over > 0) t = Math.max(t, HANGER_COVER * Math.min(1, over * 2.5) * round(edge / 0.03));
        thick[i] = t;
        // The pouch pocket stands off the front
        if (pocket && inside(pocket, x, y)) puff[i] = 0.016 * round(Math.sqrt(nearestEdge(pocket, x, y)[2]) / 0.05);
        // A bra's cups are full in their middle
        for (const cup of cups) {
            if (inside(cup, x, y)) puff[i] = Math.max(puff[i], CUP_DEPTH * round(Math.sqrt(nearestEdge(cup, x, y)[2]) / 0.12));
        }
    }

    return {
        rest: new Float32Array(rest), pinned, count: rest.length / 2, thick, puff,
        index: triangles,
        links: new Float32Array(links),
        bounds: { left, right, bottom, top },
    };
}

class Cloth {
    constructor(data, scale, x, y, seed, flat = 1) {
        Object.assign(this, data);
        // The drawn front and back: node i is the front, count + i the back. Where the garment has no depth (a sewn edge)
        // the back uses the front's point, so light rolls round the edge instead of breaking on it.
        const nodes = data.count;
        this.thick = data.thick.map(t => t * scale);
        this.puff = data.puff.map(t => t * scale);
        // Where a garment curves away toward a sewn edge it takes less light
        const fullest = data.thick.reduce((a, b) => Math.max(a, b), 1e-6);
        this.rim = data.thick.map(t => 0.74 + 0.26 * Math.sqrt(Math.min(1, t / fullest * 1.6)));
        this.shell = new Float32Array(nodes * 6);
        this.shellNormal = new Float32Array(nodes * 6);
        this.shellShade = new Float32Array(nodes * 6).fill(1);
        const back = i => (this.thick[i] < 1e-4 ? i : nodes + i);
        const shellIndex = [...data.index];
        for (let t = 0; t < data.index.length; t += 3) {
            const a = back(data.index[t]), b = back(data.index[t + 1]), c = back(data.index[t + 2]);
            if (a < nodes && b < nodes && c < nodes) continue;
            shellIndex.push(a, c, b);
        }
        this.shellIndex = shellIndex;
        this.frontCount = data.index.length;
        this.scale = scale;
        this.seed = seed;
        this.position = new Float32Array(this.count * 3);
        this.previous = new Float32Array(this.count * 3);
        this.normal = new Float32Array(this.count * 3);
        this.shade = new Float32Array(this.count * 3).fill(1);
        this.home = new Float32Array(this.count * 2);
        this.fall = new Float32Array(this.count);
        const lowest = data.bounds.bottom * scale, highest = data.bounds.top * scale;
        for (let i = 0; i < this.count; i++) {
            const rx = this.rest[i * 2] * scale, ry = this.rest[i * 2 + 1] * scale;
            // Folds that start at the shoulders and open toward the hem, each garment its own
            const down = (highest - ry) / (highest - lowest);
            const lean = rx * (1 - down * 0.45);
            this.fall[i] = FOLD_DEPTH * (0.12 + down * 0.88) * flat * (
                Math.sin(lean * 11 + seed) * 0.6 + Math.sin(lean * 23 + seed * 2.3 + down * 1.6) * 0.42 + Math.sin(lean * 5 - seed) * 0.35);
            // A hanger narrower than the shoulders; a ripple so the slack knows which way to fall
            this.home[i * 2] = this.pinned[i] ? rx * HANGER_NARROWS : rx;
            this.home[i * 2 + 1] = ry;
            this.position[i * 3] = x + rx;
            this.position[i * 3 + 1] = y + ry;
            this.position[i * 3 + 2] = this.fall[i];
        }
        this.links = this.links.slice();
        for (let i = 0; i < this.links.length; i += 4) this.links[i + 2] *= scale;
        this.previous.set(this.position);
    }

    step(hanger, wind, push, iterations, time) {
        const { position: p, previous: q, pinned, count, seed, fall, home } = this;
        const dt2 = STEP * STEP;
        for (let i = 0; i < count; i++) {
            const a = i * 3;
            if (pinned[i]) continue;
            const x = p[a], y = p[a + 1], z = p[a + 2];
            const breath = Math.sin(time * 0.9 + x * 2.2 + seed) + 0.5 * Math.sin(time * 1.7 - y * 3 + seed * 2);
            p[a] = x + (x - q[a]) * DAMPING + wind * 0.25 * breath * dt2 + (hanger.x + home[i * 2] - x) * KEEP;
            p[a + 1] = y + (y - q[a + 1]) * DAMPING - GRAVITY * dt2;
            p[a + 2] = z + (z - q[a + 2]) * DAMPING + wind * breath * dt2 + (fall[i] - z) * DRAPE;
            q[a] = x; q[a + 1] = y; q[a + 2] = z;
        }

        for (let n = 0; n < iterations; n++) {
            this.solve();
            this.hold(hanger);
        }

        if (push.strength > 0) {
            const r2 = push.radius * push.radius;
            for (let i = 0; i < count; i++) {
                if (pinned[i]) continue;
                const a = i * 3;
                const dx = p[a] - push.x, dy = p[a + 1] - push.y;
                const d2 = dx * dx + dy * dy;
                if (d2 < r2) p[a + 2] -= (1 - d2 / r2) * push.strength * STEP;
            }
        }

        // The back of the wardrobe is behind the rail: nothing goes through it
        for (let i = 0; i < count; i++) if (p[i * 3 + 2] < -0.2) p[i * 3 + 2] = -0.2;
    }

    solve() {
        const { position: p, links, pinned } = this;
        for (let l = 0; l < links.length; l += 4) {
            const a = links[l], b = links[l + 1];
            const ax = a * 3, bx = b * 3;
            const dx = p[bx] - p[ax], dy = p[bx + 1] - p[ax + 1], dz = p[bx + 2] - p[ax + 2];
            const d = Math.sqrt(dx * dx + dy * dy + dz * dz) || 1e-5;
            const rest = links[l + 2];
            const stiffness = links[l + 3] ? BEND : d > rest ? STRETCH : SQUEEZE;
            const k = (d - rest) / d * stiffness;
            const wa = pinned[a] ? 0 : pinned[b] ? 1 : 0.5;
            const wb = pinned[b] ? 0 : pinned[a] ? 1 : 0.5;
            p[ax] += dx * k * wa; p[ax + 1] += dy * k * wa; p[ax + 2] += dz * k * wa;
            p[bx] -= dx * k * wb; p[bx + 1] -= dy * k * wb; p[bx + 2] -= dz * k * wb;
        }
    }

    hold(hanger) {
        const { position: p, previous: q, pinned, home, count } = this;
        const cos = Math.cos(hanger.angle), sin = Math.sin(hanger.angle);
        for (let i = 0; i < count; i++) {
            if (!pinned[i]) continue;
            const a = i * 3;
            const x = home[i * 2], y = home[i * 2 + 1] - hanger.pivot;
            p[a] = q[a] = hanger.x + cos * x - sin * y;
            p[a + 1] = q[a + 1] = sin * x + cos * y;
            p[a + 2] = q[a + 2] = 0;
        }
    }

    // Vertex normals, and a little darkness down in the folds where light doesn't reach
    surface() {
        const { position: p, normal: n, index, shade, count } = this;
        n.fill(0);
        for (let t = 0; t < index.length; t += 3) {
            const a = index[t] * 3, b = index[t + 1] * 3, c = index[t + 2] * 3;
            const ux = p[b] - p[a], uy = p[b + 1] - p[a + 1], uz = p[b + 2] - p[a + 2];
            const vx = p[c] - p[a], vy = p[c + 1] - p[a + 1], vz = p[c + 2] - p[a + 2];
            const x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            n[a] += x; n[a + 1] += y; n[a + 2] += z;
            n[b] += x; n[b + 1] += y; n[b + 2] += z;
            n[c] += x; n[c + 1] += y; n[c + 2] += z;
        }
        let mean = 0;
        for (let i = 0; i < count; i++) {
            const a = i * 3;
            const l = Math.hypot(n[a], n[a + 1], n[a + 2]) || 1;
            n[a] /= l; n[a + 1] /= l; n[a + 2] /= l;
            mean += p[a + 2];
        }
        mean /= count;
        for (let i = 0; i < count; i++) {
            const a = i * 3;
            const s = Math.max(0.7, Math.min(1.1, 1 + (p[a + 2] - mean) * 7));
            shade[a] = shade[a + 1] = shade[a + 2] = s;
        }
        this.wrap();
    }

    // The front and the back, lifted off the sheet along its normal, with their own normals
    wrap() {
        const { position: p, normal: n, shell: s, shellNormal: m, shellShade: tint, shade, shellIndex, thick, puff, rim, count } = this;
        for (let i = 0; i < count; i++) {
            const a = i * 3, b = (count + i) * 3;
            const front = thick[i] + puff[i], rear = thick[i];
            s[a] = p[a] + n[a] * front; s[a + 1] = p[a + 1] + n[a + 1] * front; s[a + 2] = p[a + 2] + n[a + 2] * front;
            s[b] = p[a] - n[a] * rear; s[b + 1] = p[a + 1] - n[a + 1] * rear; s[b + 2] = p[a + 2] - n[a + 2] * rear;
            tint[a] = tint[a + 1] = tint[a + 2] = tint[b] = tint[b + 1] = tint[b + 2] = shade[a] * rim[i];
        }
        m.fill(0);
        for (let t = 0; t < shellIndex.length; t += 3) {
            const a = shellIndex[t] * 3, b = shellIndex[t + 1] * 3, c = shellIndex[t + 2] * 3;
            const ux = s[b] - s[a], uy = s[b + 1] - s[a + 1], uz = s[b + 2] - s[a + 2];
            const vx = s[c] - s[a], vy = s[c + 1] - s[a + 1], vz = s[c + 2] - s[a + 2];
            const x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
            m[a] += x; m[a + 1] += y; m[a + 2] += z;
            m[b] += x; m[b + 1] += y; m[b + 2] += z;
            m[c] += x; m[c + 1] += y; m[c + 2] += z;
        }
        for (let a = 0; a < m.length; a += 3) {
            const l = Math.hypot(m[a], m[a + 1], m[a + 2]) || 1;
            m[a] /= l; m[a + 1] /= l; m[a + 2] /= l;
        }
    }
}

// ---------- Textures ----------
// Knit: tiny stitches as a height field, turned into a normal map
function knitNormal(THREE) {
    const size = 64, cells = 8;
    const height = (x, y) => {
        const u = x / size * cells, v = y / size * cells;
        return Math.abs(Math.sin(u * Math.PI + (Math.floor(v) % 2) * Math.PI / 2)) * (0.55 + 0.45 * Math.sin(v * Math.PI) ** 2);
    };
    const data = new Uint8Array(size * size * 4);
    for (let y = 0; y < size; y++) {
        for (let x = 0; x < size; x++) {
            const dx = height((x + 1) % size, y) - height((x + size - 1) % size, y);
            const dy = height(x, (y + 1) % size) - height(x, (y + size - 1) % size);
            const l = Math.hypot(dx, dy, 0.9);
            const i = (y * size + x) * 4;
            data[i] = (-dx / l * 0.5 + 0.5) * 255;
            data[i + 1] = (-dy / l * 0.5 + 0.5) * 255;
            data[i + 2] = (0.9 / l * 0.5 + 0.5) * 255;
            data[i + 3] = 255;
        }
    }
    const texture = new THREE.DataTexture(data, size, size);
    texture.wrapS = texture.wrapT = THREE.RepeatWrapping;
    texture.magFilter = THREE.LinearFilter;
    texture.minFilter = THREE.LinearMipmapLinearFilter;
    texture.generateMipmaps = true;
    texture.needsUpdate = true;
    return texture;
}

// Seams and hems, drawn in the garment's own outline: multiplied by its colour
function detailTexture(THREE, kind, bounds) {
    const size = 512;
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = size;
    const g = canvas.getContext('2d');
    g.fillStyle = 'white';
    g.fillRect(0, 0, size, size);
    const w = bounds.right - bounds.left, h = bounds.top - bounds.bottom;
    const px = ([x, y]) => [(x - bounds.left) / w * size, (bounds.top - y) / h * size];
    const shape = points => {
        g.beginPath();
        points.forEach((p, i) => (i ? g.lineTo(...px(p)) : g.moveTo(...px(p))));
    };
    const stitched = (points, offset, fine = false) => {
        g.setLineDash(fine ? [6, 5] : [9, 6]);
        g.lineWidth = fine ? 1.6 : 2.5;
        g.strokeStyle = fine ? 'rgb(0 0 0 / 0.3)' : 'rgb(0 0 0 / 0.42)';
        shape(points.map(([x, y]) => [x, y + offset]));
        g.stroke();
        g.setLineDash([]);
    };

    kind.details.forEach(detail => {
        if (detail.rib) {
            shape(detail.rib);
            g.closePath();
            g.fillStyle = 'rgb(0 0 0 / 0.16)';
            g.fill();
            for (let i = 0; i < detail.rib.length; i++) {
                g.lineWidth = 2;
                g.strokeStyle = 'rgb(0 0 0 / 0.14)';
            }
            g.stroke();
        }
        if (detail.seam) {
            shape(detail.seam);
            g.lineCap = 'round';
            g.lineWidth = 16;
            g.strokeStyle = 'rgb(0 0 0 / 0.1)';
            g.stroke();
            g.lineWidth = 3;
            g.strokeStyle = 'rgb(0 0 0 / 0.4)';
            g.stroke();
            const [[ax, ay], [bx, by]] = [detail.seam[0], detail.seam[detail.seam.length - 1]];
            const l = Math.hypot(bx - ax, by - ay) || 1;
            // One row of topstitching, on the side toward the middle of the garment
            const side = 0.014 * (Math.sign(ax + bx) || 1) * Math.sign(by - ay || 1);
            stitched(detail.seam.map(([x, y]) => [x + (by - ay) / l * side, y]), -(bx - ax) / l * side, true);
        }
        if (detail.trim) {
            // Elastic along an opening: a band, and its stitching
            shape(detail.trim);
            g.lineCap = 'butt';
            g.lineWidth = 30;
            g.strokeStyle = 'rgb(0 0 0 / 0.17)';
            g.stroke();
            g.setLineDash([5, 5]);
            g.lineWidth = 2;
            g.strokeStyle = 'rgb(0 0 0 / 0.4)';
            g.translate(Math.sign(detail.trim[0][0]) * -11, -4);
            shape(detail.trim);
            g.stroke();
            g.setTransform(1, 0, 0, 1, 0, 0);
            g.setLineDash([]);
        }
        if (detail.hem) {
            stitched(detail.hem, 0);
            stitched(detail.hem, 0.018);
        }
        if (detail.cup) {
            shape(detail.cup);
            g.closePath();
            g.lineWidth = 2;
            g.strokeStyle = 'rgb(0 0 0 / 0.16)';
            g.stroke();
        }
        if (detail.pocket) {
            shape(detail.pocket);
            g.closePath();
            g.fillStyle = 'rgb(0 0 0 / 0.07)';
            g.fill();
            g.lineWidth = 3;
            g.strokeStyle = 'rgb(0 0 0 / 0.3)';
            g.stroke();
        }
        if (detail.cord) {
            shape(detail.cord);
            g.lineWidth = 7;
            g.lineCap = 'round';
            g.strokeStyle = 'rgb(255 255 255 / 0.9)';
            g.stroke();
            g.lineWidth = 2;
            g.strokeStyle = 'rgb(0 0 0 / 0.2)';
            g.stroke();
        }
    });

    const texture = new THREE.CanvasTexture(canvas);
    texture.colorSpace = THREE.SRGBColorSpace;
    texture.anisotropy = 4;
    return texture;
}

// The woven label inside the collar
function labelTexture(THREE, ink, paper) {
    const canvas = document.createElement('canvas');
    canvas.width = 256;
    canvas.height = 96;
    const g = canvas.getContext('2d');
    g.fillStyle = paper;
    g.fillRect(0, 0, 256, 96);
    g.fillStyle = ink;
    g.font = '600 34px Poppins, sans-serif';
    g.textAlign = 'center';
    g.textBaseline = 'middle';
    g.fillText('KOKOMIJA', 128, 50);
    const texture = new THREE.CanvasTexture(canvas);
    texture.colorSpace = THREE.SRGBColorSpace;
    return texture;
}

// ---------- The rail ----------
// The wood of the hangers, the photo's frame and the wardrobe (fabric-scene.js): one oak, mixed from the palette
export function oak(THREE, colour) {
    return new THREE.Color(colour('--kk-amber-400')).lerp(new THREE.Color(colour('--kk-navy-900')), 0.2).lerp(new THREE.Color(colour('--kk-linen')), 0.22);
}

// items: garments ({ kind, color }) and at most one { kind: 'photo' }. turn: which way the garments face, -1 to 1.
// shadow: a soft blob texture, for devices with no shadow map.
export function createRail(THREE, { items, tier, reduceMotion, colour, room, sway = 1, seed = 0, turn = 0, shadow = null }) {
    const group = new THREE.Group();
    const cell = tier.cell;
    const knit = knitNormal(THREE);
    // The room's soft light falls on what hangs here, not on the door's matte cloth, which it would veil in grey
    const lit = { envMap: room, envMapIntensity: 0.6 };
    const wood = new THREE.MeshStandardMaterial({ roughness: 0.55, metalness: 0, ...lit });
    const steel = new THREE.MeshStandardMaterial({ roughness: 0.32, metalness: 0.85, ...lit, envMapIntensity: 1.2 });
    const tube = (points, radius, material) => new THREE.Mesh(
        new THREE.TubeGeometry(new THREE.CatmullRomCurve3(points.map(p => new THREE.Vector3(...p))), 24, radius, 8), material);
    const hook = from => tube([[0, from, 0], [0, -0.09, 0], [0.018, -0.03, 0], [0.04, 0.02, 0], [0, 0.04, 0], [-0.03, 0.015, 0]], 0.0075, steel);

    const bar = new THREE.Mesh(new THREE.CylinderGeometry(0.014, 0.014, 1, 12), steel);
    bar.rotation.z = Math.PI / 2;
    bar.castShadow = tier.shadows;
    group.add(bar);
    // Where the rail meets the wardrobe's side
    const caps = [-1, 1].map(() => {
        const cap = new THREE.Mesh(new THREE.CylinderGeometry(0.036, 0.036, 0.016, 20), steel);
        cap.rotation.z = Math.PI / 2;
        cap.castShadow = tier.shadows;
        group.add(cap);
        return cap;
    });

    const pieces = items.filter(item => item.kind !== 'photo' && GARMENTS[item.kind]).map((item, n) => {
        const kind = GARMENTS[item.kind];
        const data = makeCloth(kind, cell / kind.scale);
        const top = data.bounds.top * kind.scale;
        // Rail at y = 0. The garment's top hangs under the hook.
        const hookDrop = kind.hanger === 'shoulders' ? 0.24 : 0.2;
        const offset = -hookDrop - top;
        const cloth = new Cloth(data, kind.scale, 0, offset, n * 1.7 + 0.4 + (seed ?? 0));
        for (let i = 0; i < cloth.count; i++) cloth.home[i * 2 + 1] += offset;

        const geometry = new THREE.BufferGeometry();
        geometry.setAttribute('position', new THREE.BufferAttribute(cloth.shell, 3).setUsage(THREE.DynamicDrawUsage));
        geometry.setAttribute('normal', new THREE.BufferAttribute(cloth.shellNormal, 3).setUsage(THREE.DynamicDrawUsage));
        geometry.setAttribute('color', new THREE.BufferAttribute(cloth.shellShade, 3).setUsage(THREE.DynamicDrawUsage));
        const w = data.bounds.right - data.bounds.left, h = data.bounds.top - data.bounds.bottom;
        const uv = new Float32Array(cloth.count * 4);
        for (let i = 0; i < cloth.count; i++) {
            uv[i * 2] = uv[(cloth.count + i) * 2] = (data.rest[i * 2] - data.bounds.left) / w;
            uv[i * 2 + 1] = uv[(cloth.count + i) * 2 + 1] = (data.rest[i * 2 + 1] - data.bounds.bottom) / h;
        }
        geometry.setAttribute('uv', new THREE.BufferAttribute(uv, 2));
        geometry.setIndex(cloth.shellIndex);
        // The seams and the pocket are drawn on the front only
        geometry.addGroup(0, cloth.frontCount, 0);
        geometry.addGroup(cloth.frontCount, cloth.shellIndex.length - cloth.frontCount, 1);

        const ribs = cloth.scale / cell;
        const weave = knit.clone();
        weave.repeat.set(ribs * 1.6, ribs * 1.6 * h / w);
        weave.needsUpdate = true;
        const fabric = map => new THREE.MeshPhysicalMaterial({
            map,
            normalMap: weave,
            normalScale: new THREE.Vector2(0.28, 0.28),
            roughness: 0.86,
            sheen: 0.7,
            sheenRoughness: 0.5,
            vertexColors: true,
            shadowSide: THREE.DoubleSide,
            ...lit,
        });
        const material = fabric(detailTexture(THREE, kind, data.bounds));
        const rear = fabric(null);
        // The inside of the same two surfaces: seen up a sleeve, under the hem and in the neck
        const lining = new THREE.MeshStandardMaterial({ roughness: 0.95, side: THREE.BackSide, vertexColors: true, ...lit, envMapIntensity: 0.25 });

        // Turned on its hook: everything of this garment lives in the pivot
        const pivot = new THREE.Group();
        group.add(pivot);
        const mesh = new THREE.Mesh(geometry, [material, rear]);
        mesh.frustumCulled = false;
        mesh.castShadow = tier.shadows;
        mesh.receiveShadow = tier.shadows;
        const inside = new THREE.Mesh(geometry, lining);
        inside.frustumCulled = false;
        inside.receiveShadow = tier.shadows;
        pivot.add(mesh, inside);

        // The hanger swings around its hook on the rail
        const hanger = new THREE.Group();
        const neck = top + offset;
        const depth = kind.thick * kind.scale;
        const parts = [];
        if (kind.hanger === 'shoulders') {
            // Inside the garment: under the shoulder line, between the front and the back
            const reach = 0.46 * HANGER_NARROWS * kind.scale;
            const drop = (kind.pins[0][1] - kind.pins[0][3]) * kind.scale;
            const sink = HANGER_SINK * kind.scale;
            const apex = neck - sink * 0.3;
            parts.push(tube([[-reach, neck - drop - sink, 0], [-reach * 0.5, neck - drop * 0.46 - sink, 0], [0, apex, 0],
                [reach * 0.5, neck - drop * 0.46 - sink, 0], [reach, neck - drop - sink, 0]], 0.012, wood));
            parts[0].scale.z = 0.8;
            parts.push(hook(apex));
        } else {
            // Inside the waistband, which it holds open: only the hook comes out of the garment. It spans what it holds (the
            // waistband, both cuffs, the straps), not the whole width (a sock's feet).
            const span = Math.max(...kind.pins.flatMap(([ax, , bx]) => [Math.abs(ax), Math.abs(bx)]));
            const reach = span * HANGER_NARROWS * kind.scale - 0.07;
            const barY = neck - HANGER_SINK * kind.scale;
            parts.push(tube([[-reach, barY, 0], [-reach * 0.5, barY, 0], [0, barY + 0.012, 0], [reach * 0.5, barY, 0], [reach, barY, 0]], 0.011, wood));
            parts[0].scale.z = 0.8;
            parts.push(hook(barY + 0.012));
        }
        parts.forEach(part => { part.castShadow = tier.shadows; hanger.add(part); });
        pivot.add(hanger);

        let inner = null;
        if (kind.hanger === 'shoulders') {
            // Inside the back of the collar, with the label: the back is cut as high as the front here, and this is the rest of it
            const collar = new THREE.Shape();
            const r = 0.2 * kind.scale;
            collar.moveTo(-r, 0);
            collar.quadraticCurveTo(0, -0.17 * kind.scale, r, 0);
            collar.quadraticCurveTo(0, 0.05 * kind.scale, -r, 0);
            inner = new THREE.Mesh(new THREE.ShapeGeometry(collar, 14), new THREE.MeshStandardMaterial({ roughness: 0.9, side: THREE.DoubleSide, ...lit }));
            inner.position.set(0, neck, -depth * 0.8);
            hanger.add(inner);
            const label = new THREE.Mesh(new THREE.PlaneGeometry(0.1, 0.038), new THREE.MeshStandardMaterial({ roughness: 0.8, ...lit }));
            label.position.set(0, neck - 0.04, -depth * 0.8 + 0.003);
            label.name = 'label';
            hanger.add(label);
            if (kind.hood) {
                // The hood lies behind the collar, full, the way it does on a hanger
                const back = new THREE.Mesh(new THREE.SphereGeometry(1, 24, 16),
                    new THREE.MeshPhysicalMaterial({ roughness: 0.88, sheen: 0.6, sheenRoughness: 0.5, normalMap: weave, normalScale: new THREE.Vector2(0.2, 0.2), ...lit }));
                back.scale.set(0.3 * kind.scale, 0.2 * kind.scale, 0.06);
                back.position.set(0, neck - 0.03, -depth - 0.045);
                back.castShadow = tier.shadows;
                back.name = 'hood';
                hanger.add(back);
            }
        }

        return {
            item, kind, cloth, mesh, inside, geometry, material, rear, lining, inner, hanger, pivot,
            state: { x: 0, angle: 0, velocity: 0, pivot: 0 },
            home: 0, from: 1, shown: true,
        };
    });

    // ---------- The owner's photo, framed, on two cords ----------
    const framed = items.some(item => item.kind === 'photo') ? frame() : null;

    function frame() {
        const holder = new THREE.Group();
        holder.visible = false;  // never an empty frame while the photo is on its way
        const picture = new THREE.Mesh(new THREE.PlaneGeometry(1, 1), new THREE.MeshBasicMaterial({ toneMapped: false }));
        const board = new THREE.Mesh(new THREE.BoxGeometry(1, 1, 1), wood);
        const rim = [0, 1, 2, 3].map(() => new THREE.Mesh(new THREE.BoxGeometry(1, 1, 1), wood));
        const cords = [-1, 1].map(() => new THREE.Mesh(new THREE.CylinderGeometry(0.004, 0.004, 1, 6), steel));
        const ring = new THREE.Mesh(new THREE.TorusGeometry(0.022, 0.006, 8, 20), steel);
        ring.position.y = -0.012;
        [board, ...rim, ...cords, ring].forEach(part => { part.castShadow = tier.shadows; });
        holder.add(picture, board, ...rim, ...cords, ring);
        group.add(holder);

        const piece = {
            holder, picture, width: FRAME_SIZE * 0.75, height: FRAME_SIZE, ratio: 0.75, loaded: false, failed: false,
            state: { x: 0, angle: 0, velocity: 0 }, home: 0, from: 1,
            // width / height of the print; anything outside 3:4 to 4:3 is cropped to it
            shape(ratio) {
                const r = Math.max(0.75, Math.min(4 / 3, ratio));
                const w = r < 1 ? FRAME_SIZE * r : FRAME_SIZE, h = r < 1 ? FRAME_SIZE : FRAME_SIZE / r;
                const edge = 0.034, cy = -FRAME_TOP - h / 2;
                piece.ratio = r; piece.width = w; piece.height = h;
                board.scale.set(w, h, 0.02);
                board.position.set(0, cy, 0);
                picture.scale.set(w - edge * 2, h - edge * 2, 1);
                picture.position.set(0, cy, 0.0115);
                rim[0].scale.set(w, edge, 0.046); rim[0].position.set(0, cy + h / 2 - edge / 2, 0.006);
                rim[1].scale.set(w, edge, 0.046); rim[1].position.set(0, cy - h / 2 + edge / 2, 0.006);
                rim[2].scale.set(edge, h - edge * 2, 0.046); rim[2].position.set(-w / 2 + edge / 2, cy, 0.006);
                rim[3].scale.set(edge, h - edge * 2, 0.046); rim[3].position.set(w / 2 - edge / 2, cy, 0.006);
                const reach = w * 0.36, length = Math.hypot(reach, FRAME_TOP);
                cords.forEach((cord, i) => {
                    const side = i ? 1 : -1;
                    cord.scale.y = length;
                    cord.position.set(side * reach / 2, -FRAME_TOP / 2, 0);
                    cord.rotation.z = side * Math.atan2(reach, FRAME_TOP);
                });
            },
        };
        piece.shape(0.75);
        return piece;
    }

    let patch = null;
    if (shadow) {
        // No shadow map on this device: one soft patch on the wall behind keeps the rail off it
        patch = new THREE.Mesh(new THREE.PlaneGeometry(1, 1),
            new THREE.MeshBasicMaterial({ map: shadow, transparent: true, depthWrite: false, opacity: 0.36 }));
        group.add(patch);
    }

    // Settle before anyone sees them: the first frame already hangs. warm() runs the steps a slice at a time and the scene
    // shows the canvas once every rail is settled, so settling is never one long task that freezes a phone.
    const still = { strength: 0, x: 0, y: 0, radius: 0 };
    const WARM_STEPS = 180;
    let warmed = 0;
    pieces.forEach(piece => piece.cloth.hold(piece.state));

    let scale = 1;
    let view = 1;
    let visible = false;
    let accumulator = 0;
    let simulated = 0;
    let entrance = reduceMotion ? 1 : 0;
    const push = { strength: 0, x: 0, y: 0, radius: 0.34 };
    let lastX = 0, lastY = 0;

    function sync() {
        pieces.forEach(piece => {
            if (!piece.shown) return;
            piece.cloth.surface();
            const { position, normal, color } = piece.geometry.attributes;
            position.needsUpdate = normal.needsUpdate = color.needsUpdate = true;
            // The cloth is simulated where it hangs on the rail; the pivot turns it there
            piece.pivot.position.x = piece.state.x;
            piece.pivot.rotation.y = turn * YAW + piece.state.angle * 0.6;
            piece.mesh.position.x = piece.inside.position.x = -piece.state.x;
            piece.hanger.rotation.z = piece.state.angle;
        });
        if (framed) {
            framed.holder.position.x = framed.state.x;
            framed.holder.rotation.z = framed.state.angle;
        }
    }

    // A damped pendulum, kicked by what passes
    function swingOf(s, wind, time, i, weight) {
        s.velocity += (-Math.sin(s.angle) * 14 + wind * 0.05 * weight * Math.sin(time * 0.8 + i)) * STEP;
        s.velocity *= 0.985;
        s.angle = Math.max(-REST_ANGLE_LIMIT, Math.min(REST_ANGLE_LIMIT, s.angle + s.velocity * STEP));
    }

    // Where something is on its way in: it glides along the rail from the side it came from
    function arriving(piece, i) {
        const start = (i + 1) * 0.11;
        const p = Math.max(0, Math.min(1, (entrance - start) / 0.7));
        return piece.home + (1 - p) ** 3 * piece.from * 1.2;
    }

    function simulate(wind, time) {
        pieces.forEach((piece, i) => {
            if (!piece.shown) return;
            const s = piece.state;
            swingOf(s, wind, time, i, 1);
            // A garment glides in whole, trailing just enough to sway: dragged by its hanger alone, it would bunch up
            const x = arriving(piece, i);
            const carried = (x - s.x) * 0.94;
            if (carried) {
                const c = piece.cloth;
                for (let n = 0; n < c.count; n++) { c.position[n * 3] += carried; c.previous[n * 3] += carried; }
            }
            s.x = x;
            piece.cloth.step(s, wind, push, tier.iterations, time);
        });
        if (framed) {
            swingOf(framed.state, wind, time, 5, 0.35);
            framed.state.x = arriving(framed, 0);
        }
    }

    // The rail the hanging things take, in units
    const run = (garments, withPhoto) => (garments - 1) * GAP + ROOM + (withPhoto ? framed.width + FRAME_GAP : 0);
    const hasPhoto = () => !!framed && !framed.failed;

    return {
        group,
        bar,
        items: pieces,
        // Up to `budget` more settling steps; true once the garments hang still
        warm(budget = 30) {
            const end = Math.min(WARM_STEPS, warmed + budget);
            for (; warmed < end; warmed++) pieces.forEach(piece => piece.cloth.step(piece.state, 0, still, tier.iterations, 0));
            return warmed >= WARM_STEPS;
        },
        garments: pieces.length,
        above: 0.13,   // what the hooks need over the rail
        below: 1.3,    // and the longest garment under it
        // How much rail this many garments (and the photo, if there is one) take
        need(garments) {
            return run(garments, hasPhoto());
        },
        // space: where the rail runs, in scene units at depth z: { left, right, y, size, garments, photoSide, from, z, view }.
        // left/right are the rail's ends; what hangs is centred between `inLeft` and `inRight` (default: the ends).
        place(space) {
            visible = !!space;
            group.visible = visible;
            if (!visible) return;
            scale = space.size;
            view = space.view ?? 1;
            const inLeft = space.inLeft ?? space.left, inRight = space.inRight ?? space.right;
            const centre = (inLeft + inRight) / 2;
            group.position.set(centre, space.y, space.z ?? 34);
            group.scale.setScalar(scale);
            bar.scale.y = (space.right - space.left) / scale;
            bar.position.x = ((space.left + space.right) / 2 - centre) / scale;
            caps[0].position.x = (space.left - centre) / scale + 0.008;
            caps[1].position.x = (space.right - centre) / scale - 0.008;
            caps[0].visible = !space.openLeft;
            caps[1].visible = !space.openRight;

            const shown = Math.max(1, Math.min(pieces.length, space.garments ?? pieces.length));
            const withPhoto = hasPhoto();
            const total = run(shown, withPhoto);
            const side = space.photoSide || 1;
            const photoRoom = withPhoto ? framed.width + FRAME_GAP : 0;
            const first = -total / 2 + (side < 0 ? photoRoom : 0) + ROOM / 2;
            const waiting = entrance < 1;

            pieces.forEach((piece, i) => {
                piece.shown = i < shown;
                piece.pivot.visible = piece.shown;
                if (!piece.shown) return;
                piece.home = first + i * GAP;
                piece.from = space.from ?? 1;
                // Moved with the rail: the cloth keeps its folds, and a garment still to come waits off to the side
                const x = piece.home + (waiting ? piece.from * 1.2 : 0);
                const c = piece.cloth;
                const shift = x - piece.state.x;
                piece.state.x = x;
                for (let n = 0; n < c.count; n++) { c.position[n * 3] += shift; c.previous[n * 3] += shift; }
                c.hold(piece.state);
            });
            if (framed) {
                framed.holder.visible = withPhoto && framed.loaded;
                framed.home = side * (total / 2 - framed.width / 2);
                framed.from = space.from ?? 1;
                framed.state.x = framed.home + (waiting ? framed.from * 1.2 : 0);
            }
            if (patch) {
                patch.position.set(0, -0.72, -(space.z ?? 34) / scale + 0.04);
                patch.scale.set(total * 1.1, 1.7, 1);
            }
            sync();
        },
        // pointer: scene pixels on the wall. strength 0..1: how much the pointer is on the cloth
        update(dt, time, pointer, press, breeze) {
            if (!visible) return;
            if (reduceMotion) { sync(); return; }

            entrance = Math.min(1, entrance + dt / 1.5);
            const x = (pointer.x * view - group.position.x) / scale, y = (pointer.y * view - group.position.y) / scale;
            const moved = Math.min(0.2, Math.hypot(x - lastX, y - lastY));
            lastX = x; lastY = y;
            push.x = x; push.y = y;
            push.strength = press * POINTER * Math.min(3.2, 0.5 + moved * 34);
            const nudge = state => {
                if (press > 0.1 && Math.abs(x - state.x) < 0.42 && y < 0 && y > -1.3) state.velocity += Math.sign(state.x - x) * moved * 0.35;
            };
            pieces.forEach(piece => nudge(piece.state));
            if (framed) nudge(framed.state);

            const wind = (1.1 + breeze * 3.4) * sway;
            accumulator = Math.min(accumulator + dt, STEP * 3);
            while (accumulator >= STEP) {
                simulated += STEP;
                simulate(wind, simulated);
                accumulator -= STEP;
            }
            sync();
        },
        // A nudge from the keyboard or a tap
        swing(amount) {
            pieces.forEach((piece, i) => { piece.state.velocity += amount * (i % 2 ? -1 : 1); });
            if (framed) framed.state.velocity += amount * 0.5;
        },
        // Settled and still, for reduced motion
        settle() {
            for (let i = 0; i < 120; i++) pieces.forEach(piece => { if (piece.shown) piece.cloth.step(piece.state, 0, still, tier.iterations, 0); });
            sync();
        },
        recolour() {
            const paper = colour('--kk-linen'), ink = colour('--kk-navy-900');
            wood.color.copy(oak(THREE, colour)).multiplyScalar(0.78);
            steel.color.set(colour('--kk-navy-300'));
            pieces.forEach(piece => {
                const base = new THREE.Color(colour(piece.item.color));
                [piece.material, piece.rear].forEach(material => {
                    material.color.copy(base);
                    material.sheenColor.copy(base).lerp(new THREE.Color('white'), 0.5);
                });
                piece.lining.color.copy(base).multiplyScalar(0.5);
                piece.hanger.traverse(part => {
                    if (part === piece.inner) part.material.color.copy(base).multiplyScalar(0.5);
                    if (part.name === 'hood') { part.material.color.copy(base).multiplyScalar(0.86); part.material.sheenColor.copy(base); }
                    if (part.name === 'label' && !part.material.map) {
                        part.material.map = labelTexture(THREE, ink, paper);
                        part.material.needsUpdate = true;
                    }
                });
            });
        },
        // The owner's photo in the frame, cropped like object-fit: cover. onReady: the frame now has the photo's shape, lay out again.
        photo(url, onReady, onFail) {
            if (!framed) return;
            new THREE.TextureLoader().load(url, texture => {
                texture.colorSpace = THREE.SRGBColorSpace;
                texture.anisotropy = 8;
                const imageRatio = texture.image.width / texture.image.height;
                framed.shape(imageRatio);
                if (imageRatio > framed.ratio) {
                    texture.repeat.set(framed.ratio / imageRatio, 1);
                    texture.offset.set((1 - texture.repeat.x) / 2, 0);
                } else {
                    texture.repeat.set(1, imageRatio / framed.ratio);
                    texture.offset.set(0, (1 - texture.repeat.y) / 2);
                }
                framed.picture.material.map = texture;
                framed.picture.material.needsUpdate = true;
                framed.loaded = true;
                if (!reduceMotion) framed.state.velocity += 0.5;
                onReady();
            }, undefined, () => { framed.failed = true; onFail(); });
        },
    };
}
