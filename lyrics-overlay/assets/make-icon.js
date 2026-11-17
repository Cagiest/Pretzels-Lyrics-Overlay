// Draws the app icon (assets/icon.png, 256x256): the tray icon's orange disc with three white lyric lines,
// anti-aliased. Run: node assets/make-icon.js
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');

const size = 256, s = size / 32, ss = 4; // supersampling
const bars = [[10, 9, 23], [15, 9, 21], [20, 9, 17]].map(([t, l, r]) => [t * s, l * s, r * s, 3 * s]);
const inBar = (x, y) => bars.some(([t, l, r, h]) => {
    // rounded ends
    const rad = h / 2, cy = t + rad;
    if (y < t || y >= t + h) return false;
    if (x >= l + rad && x <= r - rad) return true;
    const cx = x < l + rad ? l + rad : r - rad;
    return Math.hypot(x - cx, y - cy) <= rad;
});
const raw = Buffer.alloc((size * 4 + 1) * size);
for (let y = 0; y < size; y++) {
    raw[y * (size * 4 + 1)] = 0;
    for (let x = 0; x < size; x++) {
        let disc = 0, white = 0;
        for (let j = 0; j < ss; j++) for (let i = 0; i < ss; i++) {
            const px = x + (i + 0.5) / ss, py = y + (j + 0.5) / ss;
            if (Math.hypot(px - size / 2, py - size / 2) <= size / 2 - 2) { disc++; if (inBar(px, py)) white++; }
        }
        const n = ss * ss, a = disc / n, w = disc ? white / disc : 0;
        const o = y * (size * 4 + 1) + 1 + x * 4;
        raw[o] = Math.round(255 * w + 255 * (1 - w));
        raw[o + 1] = Math.round(255 * w + 85 * (1 - w));
        raw[o + 2] = Math.round(255 * w + 0 * (1 - w));
        raw[o + 3] = Math.round(a * 255);
    }
}
const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (buf) => { let c = 0xffffffff; for (const b of buf) c = crcTable[(c ^ b) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (type, data) => {
    const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
    const td = Buffer.concat([Buffer.from(type), data]);
    const c = Buffer.alloc(4); c.writeUInt32BE(crc(td));
    return Buffer.concat([len, td, c]);
};
const ihdr = Buffer.alloc(13);
ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr[8] = 8; ihdr[9] = 6;
fs.writeFileSync(path.join(__dirname, 'icon.png'), Buffer.concat([
    Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0))
]));
console.log('assets/icon.png written');
