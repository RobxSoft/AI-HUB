// Draws the AI Hub phone icons (public/icon-180.png, icon-512.png): the two overlapping circles of the desktop icon.
import zlib from "node:zlib";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const out = path.join(path.dirname(fileURLToPath(import.meta.url)), "..", "public");
const crcTable = Array.from({ length: 256 }, (_, n) => { let c = n; for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1; return c >>> 0; });
const crc = (buf) => { let c = 0xffffffff; for (const b of buf) c = crcTable[(c ^ b) & 0xff] ^ (c >>> 8); return (c ^ 0xffffffff) >>> 0; };
function chunk(type, data) {
    const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
    const td = Buffer.concat([Buffer.from(type), data]);
    const c = Buffer.alloc(4); c.writeUInt32BE(crc(td));
    return Buffer.concat([len, td, c]);
}
function png(size) {
    const S = 4, bg = [14, 16, 20];
    const circles = [
        { x: 0.385, y: 0.5, r: 0.25, c: [229, 147, 102], a: 1 },
        { x: 0.615, y: 0.5, r: 0.25, c: [86, 198, 149], a: 0.88 },
    ];
    const raw = Buffer.alloc((size * 3 + 1) * size);
    for (let y = 0; y < size; y++) {
        raw[y * (size * 3 + 1)] = 0;
        for (let x = 0; x < size; x++) {
            let acc = [0, 0, 0];
            for (let sy = 0; sy < S; sy++) for (let sx = 0; sx < S; sx++) {
                const u = (x + (sx + 0.5) / S) / size, v = (y + (sy + 0.5) / S) / size;
                let col = bg.slice();
                for (const k of circles) if ((u - k.x) ** 2 + (v - k.y) ** 2 <= k.r * k.r) col = col.map((ch, i) => ch * (1 - k.a) + k.c[i] * k.a);
                acc = acc.map((a, i) => a + col[i]);
            }
            const o = y * (size * 3 + 1) + 1 + x * 3;
            for (let i = 0; i < 3; i++) raw[o + i] = Math.round(acc[i] / (S * S));
        }
    }
    const ihdr = Buffer.alloc(13);
    ihdr.writeUInt32BE(size, 0); ihdr.writeUInt32BE(size, 4); ihdr[8] = 8; ihdr[9] = 2;
    return Buffer.concat([Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]), chunk("IHDR", ihdr), chunk("IDAT", zlib.deflateSync(raw)), chunk("IEND", Buffer.alloc(0))]);
}
for (const s of [180, 512]) fs.writeFileSync(path.join(out, `icon-${s}.png`), png(s));
console.log("icons written to", out);
