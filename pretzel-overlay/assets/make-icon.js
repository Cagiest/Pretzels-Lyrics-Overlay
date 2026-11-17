// Draws the app icon at every size Windows asks for: an orange disc with three white lyric lines.
// Writes assets/icon.png (256 px) and assets/icon.ico (16, 20, 24, 32, 40, 48, 64 as plain bitmaps, 256 as PNG).
// Run: node assets/make-icon.js
const fs = require('fs');
const path = require('path');
const zlib = require('zlib');

// RGBA pixels, top row first, anti-aliased by supersampling
const draw = (size) => {
    const s = size / 32, ss = 4;
    const bars = [[10, 9, 23], [15, 9, 21], [20, 9, 17]].map(([t, l, r]) => [t * s, l * s, r * s, 3 * s]);
    const inBar = (x, y) => bars.some(([t, l, r, h]) => {
        const rad = h / 2, cy = t + rad;
        if (y < t || y >= t + h) return false;
        if (x >= l + rad && x <= r - rad) return true;
        const cx = x < l + rad ? l + rad : r - rad;
        return Math.hypot(x - cx, y - cy) <= rad;
    });
    const px = Buffer.alloc(size * size * 4);
    for (let y = 0; y < size; y++) {
        for (let x = 0; x < size; x++) {
            let disc = 0, white = 0;
            for (let j = 0; j < ss; j++) for (let i = 0; i < ss; i++) {
                const fx = x + (i + 0.5) / ss, fy = y + (j + 0.5) / ss;
                if (Math.hypot(fx - size / 2, fy - size / 2) <= size / 2 - Math.max(0.5, size / 128)) { disc++; if (inBar(fx, fy)) white++; }
            }
            const a = disc / (ss * ss), w = disc ? white / disc : 0;
            const o = (y * size + x) * 4;
            px[o] = 255;
            px[o + 1] = Math.round(255 * w + 85 * (1 - w));
            px[o + 2] = Math.round(255 * w);
            px[o + 3] = Math.round(a * 255);
        }
    }
    return px;
};

const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (buf) => { let c = 0xffffffff; for (const b of buf) c = crcTable[(c ^ b) & 255] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
const chunk = (type, data) => {
    const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
    const td = Buffer.concat([Buffer.from(type), data]);
    const c = Buffer.alloc(4); c.writeUInt32BE(crc(td));
    return Buffer.concat([len, td, c]);
};
const png = (size) => {
    const px = draw(size);
    const raw = Buffer.alloc((size * 4 + 1) * size);
    for (let y = 0; y < size; y++) px.copy(raw, y * (size * 4 + 1) + 1, y * size * 4, (y + 1) * size * 4);
    const ihdr = Buffer.alloc(13);
    ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr[8] = 8; ihdr[9] = 6;
    return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk('IHDR', ihdr), chunk('IDAT', zlib.deflateSync(raw)), chunk('IEND', Buffer.alloc(0))]);
};
// a 32-bit bitmap entry (BGRA, bottom row first, then an all-clear AND mask)
const dib = (size) => {
    const px = draw(size);
    const header = Buffer.alloc(40);
    header.writeUInt32LE(40, 0); header.writeInt32LE(size, 4); header.writeInt32LE(size * 2, 8);
    header.writeUInt16LE(1, 12); header.writeUInt16LE(32, 14);
    const pixels = Buffer.alloc(size * size * 4);
    for (let y = 0; y < size; y++) for (let x = 0; x < size; x++) {
        const from = ((size - 1 - y) * size + x) * 4, to = (y * size + x) * 4;
        pixels[to] = px[from + 2]; pixels[to + 1] = px[from + 1]; pixels[to + 2] = px[from]; pixels[to + 3] = px[from + 3];
    }
    const maskRow = Math.ceil(size / 32) * 4;
    return Buffer.concat([header, pixels, Buffer.alloc(maskRow * size)]);
};

const sizes = [16, 20, 24, 32, 40, 48, 64, 256];
const images = sizes.map(n => (n === 256 ? png(256) : dib(n)));
const dir = Buffer.alloc(6 + 16 * sizes.length);
dir.writeUInt16LE(1, 2); dir.writeUInt16LE(sizes.length, 4);
let offset = dir.length;
sizes.forEach((n, i) => {
    const e = 6 + i * 16;
    dir[e] = n === 256 ? 0 : n; dir[e + 1] = n === 256 ? 0 : n;
    dir.writeUInt16LE(1, e + 4); dir.writeUInt16LE(32, e + 6);
    dir.writeUInt32LE(images[i].length, e + 8); dir.writeUInt32LE(offset, e + 12);
    offset += images[i].length;
});
fs.writeFileSync(path.join(__dirname, 'icon.ico'), Buffer.concat([dir, ...images]));
fs.writeFileSync(path.join(__dirname, 'icon.png'), png(256));
console.log('assets/icon.ico and assets/icon.png written');
