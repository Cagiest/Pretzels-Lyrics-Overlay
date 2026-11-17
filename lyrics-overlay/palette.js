// Up to three '#rrggbb' colours from a cover picture, for the aura: the same pick as the LiquidCloud userscript
// (groups of similar colours, ranked by how much of the cover they cover and how colourful they are).

const { nativeImage } = require('electron');

const rgbToHsl = (r, g, b) => {
    r /= 255; g /= 255; b /= 255;
    const max = Math.max(r, g, b), min = Math.min(r, g, b);
    const l = (max + min) / 2;
    if (max === min) return [0, 0, l];
    const d = max - min;
    const s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
    const h = max === r ? (g - b) / d + (g < b ? 6 : 0) : max === g ? (b - r) / d + 2 : (r - g) / d + 4;
    return [h * 60, s, l];
};

const hslToHex = (h, s, l) => {
    const k = (n) => (n + h / 30) % 12;
    const a = s * Math.min(l, 1 - l);
    const f = (n) => Math.round(255 * (l - a * Math.max(-1, Math.min(k(n) - 3, 9 - k(n), 1))));
    return '#' + [f(0), f(8), f(4)].map(v => v.toString(16).padStart(2, '0')).join('');
};

module.exports = function paletteFromDataUrl(dataUrl) {
    const image = nativeImage.createFromDataURL(dataUrl);
    if (image.isEmpty()) return [];
    const small = image.resize({ width: 32, height: 32, quality: 'good' });
    const raw = small.toBitmap(); // BGRA
    const pts = [];
    for (let i = 0; i < raw.length; i += 4) {
        const r = raw[i + 2], g = raw[i + 1], b = raw[i];
        const [, , l] = rgbToHsl(r, g, b);
        if (l > 0.06 && l < 0.97) pts.push([r, g, b]);
    }
    if (pts.length < 12) return ['#e6e6e6', '#9a9a9a', '#ffffff'];
    const dist = (a, b) => (a[0] - b[0]) ** 2 + (a[1] - b[1]) ** 2 + (a[2] - b[2]) ** 2;
    const sorted = pts.slice().sort((a, b) => (a[0] + a[1] + a[2]) - (b[0] + b[1] + b[2]));
    let groups = [0, 1, 2, 3, 4].map(k => ({ c: sorted[Math.floor((k + 0.5) * sorted.length / 5)].slice(), n: 0 }));
    for (let round = 0; round < 10; round++) {
        const sums = groups.map(() => [0, 0, 0, 0]);
        pts.forEach((p) => {
            let best = 0;
            groups.forEach((g, k) => { if (dist(p, g.c) < dist(p, groups[best].c)) best = k; });
            sums[best][0] += p[0]; sums[best][1] += p[1]; sums[best][2] += p[2]; sums[best][3]++;
        });
        groups = groups.map((g, k) => (sums[k][3] ? { c: sums[k].slice(0, 3).map(v => v / sums[k][3]), n: sums[k][3] } : { c: g.c, n: 0 }));
    }
    const ranked = groups.filter(g => g.n).map((g) => {
        const [h, s, l] = rgbToHsl(...g.c);
        return { h, s, l, c: g.c, score: g.n * (0.5 + s) * Math.min(1, l / 0.3) };
    }).sort((a, b) => b.score - a.score);
    const picked = [];
    for (const g of ranked) {
        if (picked.length === 3) break;
        if (g.score < ranked[0].score * 0.08) break;
        if (picked.some(p => dist(p.c, g.c) < 45 * 45)) continue;
        picked.push(g);
    }
    const cols = picked.map(g => [g.h, Math.min(0.9, g.s * 1.1), Math.min(0.74, Math.max(0.4, g.l * 1.15))]);
    while (cols.length < 3) { const [h, s, l] = cols[cols.length - 1]; cols.push([(h + 12) % 360, s, Math.min(0.8, l + 0.14)]); }
    return cols.map(([h, s, l]) => hslToHex(h, s, l));
};
