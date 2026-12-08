#!/usr/bin/env node
// Regenerate every embedded picture from the macOS artwork sources.
//
// The macOS app keeps its pictures in Sources/AgentBar/Sprites/*.swift in two forms:
//   - base64 PNG strings: the agent mascots' frames (CrabFrames, CodexFrames, ...)
//     and the single marks and logos (LogoAssets, MascotMarks, DevinMark, ...);
//   - text art, one character per pixel, coloured by a palette: Clawd's scenes
//     (ClawdSceneArt), Space Bugs (BreakGameArt) and Bug Hunt (HuntGameArt).
// This decodes the first and rasterises the second (one PNG pixel per character,
// '.' transparent) into src/AgentBar/Resources/art/<group>/<name>_<index>.png, plus
// art/manifest.json, which ArtCatalog reads and ArtExtractionTests checks.
// Binary data goes file -> file on disk; nothing is pasted through a terminal.
//
//   node scripts/extract-art.js <macOS repo>/Sources/AgentBar/Sprites
//
// Replaces scripts/extract-sprites.js (which wrote Resources/sprites/).
"use strict";
const fs = require("fs");
const path = require("path");
const zlib = require("zlib");

const SRC = process.argv[2];
if (!SRC) { console.error("usage: node extract-art.js <Sprites dir>"); process.exit(1); }
const OUT = path.join(__dirname, "..", "src", "AgentBar", "Resources", "art");
const read = (file) => fs.readFileSync(path.join(SRC, file), "utf8");

// ---------------------------------------------------------------- PNG writer

const CRC = new Uint32Array(256).map((_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});
function crc32(buf) {
  let c = 0xffffffff;
  for (const b of buf) c = CRC[(c ^ b) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}
function chunk(type, data) {
  const len = Buffer.alloc(4); len.writeUInt32BE(data.length);
  const td = Buffer.concat([Buffer.from(type, "ascii"), data]);
  const crc = Buffer.alloc(4); crc.writeUInt32BE(crc32(td));
  return Buffer.concat([len, td, crc]);
}
/// RGBA8, non-interlaced, filter 0 on every row: the simplest PNG there is, so the
/// tests' small decoder can read it back pixel for pixel.
function encodePng(w, h, rgba) {
  const ihdr = Buffer.alloc(13);
  ihdr.writeUInt32BE(w, 0); ihdr.writeUInt32BE(h, 4);
  ihdr[8] = 8; ihdr[9] = 6; ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
  const raw = Buffer.alloc((w * 4 + 1) * h);
  for (let y = 0; y < h; y++) {
    raw[y * (w * 4 + 1)] = 0;
    rgba.copy(raw, y * (w * 4 + 1) + 1, y * w * 4, (y + 1) * w * 4);
  }
  return Buffer.concat([
    Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]),
    chunk("IHDR", ihdr), chunk("IDAT", zlib.deflateSync(raw, { level: 9 })), chunk("IEND", Buffer.alloc(0)),
  ]);
}

// ---------------------------------------------------------------- text art

/// One character per pixel; a mark missing from the palette (and '.') is clear.
function rasterize(art, palette) {
  const lines = art.split("\n");
  const h = lines.length;
  const w = Math.max(0, ...lines.map((l) => [...l].length));
  const px = Buffer.alloc(w * h * 4);
  lines.forEach((line, y) => [...line].forEach((ch, x) => {
    const rgb = palette[ch];
    if (rgb === undefined) return;
    const o = (y * w + x) * 4;
    px[o] = (rgb >> 16) & 0xff; px[o + 1] = (rgb >> 8) & 0xff; px[o + 2] = rgb & 0xff; px[o + 3] = 0xff;
  }));
  return encodePng(w, h, px);
}

/// The statement starting at `static let <name>`, up to the next `static` declaration.
function segment(src, name) {
  const start = src.search(new RegExp(`static (?:let|var) ${name}\\b`));
  if (start < 0) throw new Error(`no ${name}`);
  const rest = src.slice(start + 1);
  const end = rest.search(/\n\s*(?:static |\/\/\/|\/\/ MARK)/);
  return end < 0 ? rest : rest.slice(0, end);
}

function parsePalette(src, base = {}) {
  const seg = segment(src, "palette");
  const out = seg.includes("BreakGameArt.palette") ? { ...base } : {};
  for (const m of seg.matchAll(/"(.)":\s*0x([0-9a-fA-F]{6})/g)) out[m[1]] = parseInt(m[2], 16);
  return out;
}

/// Every `"""` block in the file, filed under the closest label before it: a
/// `static let <name>`, a dictionary key `.<key>: [` that opens a list of blocks, or
/// a `case .<scene>:`. Swift strips the closing delimiter's indentation from each
/// line; so does this.
function textBlocks(src) {
  const blocks = new Map();
  let label = null;
  const re = /static (?:let|var) (\w+)|\.(\w+):\s*\[(?=\s*""")|case \.(\w+):|"""\n([\s\S]*?)\n([ \t]*)"""/g;
  for (const m of src.matchAll(re)) {
    if (m[1] || m[2] || m[3]) { label = m[1] || m[2] || m[3]; continue; }
    if (!label) throw new Error("text block with no label");
    const indent = m[5].length;
    const art = m[4].split("\n").map((l) => l.slice(indent)).join("\n");
    if (!blocks.has(label)) blocks.set(label, []);
    blocks.get(label).push(art);
  }
  return blocks;
}

// ---------------------------------------------------------------- output

fs.rmSync(OUT, { recursive: true, force: true });
const manifest = { groups: {}, base64Entries: 0, textArtEntries: 0, derivedEntries: 0, files: 0 };
function put(group, name, index, bytes, source) {
  const dir = path.join(OUT, group);
  fs.mkdirSync(dir, { recursive: true });
  fs.writeFileSync(path.join(dir, `${name}_${index}.png`), bytes);
  const g = (manifest.groups[group] ??= {});
  const e = (g[name] ??= { count: 0 });
  e.count++;
  manifest[`${source}Entries`]++;
  manifest.files++;
}
const b64 = (s) => Buffer.from(s, "base64");

// Mascot frames: every base64 string in the array, in order.
const B64 = /"([A-Za-z0-9+/=]{20,})"/g;
for (const a of [
  { id: "claude", file: "CrabFrames.swift", fps: 12.5, kind: "clawd" },
  { id: "codex", file: "CodexFrames.swift", fps: 11, kind: "markFrames" },
  { id: "copilot", file: "CopilotFrames.swift", fps: 11, kind: "frames" },
  { id: "antigravity", file: "AntigravityFrames.swift", fps: 11, kind: "markFrames" },
]) {
  const frames = [...read(a.file).matchAll(B64)].map((m) => m[1]);
  frames.forEach((s, i) => put("mascot", a.id, i, b64(s), "base64"));
  Object.assign(manifest.groups.mascot[a.id], { fps: a.fps, kind: a.kind });
  console.log(`mascot/${a.id}: ${frames.length} frames`);
}

// Single marks: `let <name>PNG = "<base64>"`, named without the PNG suffix.
for (const file of ["LogoAssets.swift", "MascotMarks.swift", "DevinMark.swift", "QwenOpenCodeMarks.swift"]) {
  for (const m of read(file).matchAll(/let\s+(\w+?)PNG\s*=\s*"([A-Za-z0-9+/=]+)"/g)) {
    put("mark", m[1], 0, b64(m[2]), "base64");
    console.log(`mark/${m[1]}`);
  }
}

// Clawd's scenes: case .<scene>: Reel(rhythm:, poses: [""" ... """]).
const clawdSrc = read("ClawdSceneArt.swift");
const clawdPalette = parsePalette(clawdSrc);
for (const [scene, poses] of textBlocks(clawdSrc)) {
  poses.forEach((p, i) => put("clawd-scene", scene, i, rasterize(p, clawdPalette), "textArt"));
  console.log(`clawd-scene/${scene}: ${poses.length} poses`);
}

// Space Bugs.
const breakSrc = read("BreakGameArt.swift");
const breakPalette = parsePalette(breakSrc);
for (const [name, arts] of textBlocks(breakSrc)) {
  arts.forEach((a, i) => put("break", name, i, rasterize(a, breakPalette), "textArt"));
  console.log(`break/${name}: ${arts.length}`);
}

// Bug Hunt: the fly template is coloured per kind (`bugColours`), like the game does.
const huntSrc = read("HuntGameArt.swift");
const huntPalette = parsePalette(huntSrc, breakPalette);
const huntBlocks = textBlocks(huntSrc);
const colours = {};
const colourSeg = segment(huntSrc, "bugColours");
for (const m of colourSeg.slice(colourSeg.indexOf("= [")).matchAll(/\.(\w+):\s*\[([^\]]*)\]/g)) {
  colours[m[1]] = Object.fromEntries([...m[2].matchAll(/"(.)":\s*"(.)"/g)].map((p) => [p[1], p[2]]));
}
for (const [name, arts] of huntBlocks) {
  if (name === "flyTemplate") {
    for (const [kind, map] of Object.entries(colours)) {
      arts.forEach((a, i) => put("hunt", `fly-${kind}`, i,
        rasterize([...a].map((c) => map[c] ?? c).join(""), huntPalette), "textArt"));
      console.log(`hunt/fly-${kind}: ${arts.length}`);
    }
    continue;
  }
  arts.forEach((a, i) => put("hunt", name, i, rasterize(a, huntPalette), "textArt"));
  console.log(`hunt/${name}: ${arts.length}`);
}
// The scoreboard's hit icon, red: HuntGameView draws `icon` with every 'w' as 'r'.
put("hunt", "iconRed", 0, rasterize(huntBlocks.get("icon")[0].replaceAll("w", "r"), huntPalette), "derived");

fs.writeFileSync(path.join(OUT, "manifest.json"), JSON.stringify(manifest, null, 2) + "\n");
console.log(`${manifest.files} PNGs: ${manifest.base64Entries} base64, ${manifest.textArtEntries} text art, ` +
  `${manifest.derivedEntries} derived`);
