// Builds the online feed (playlist.json + media + preview page) from the "banners" folder.
// Usage: node scripts/build-feed.mjs <bannersDir> <outDir>
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { fileURLToPath } from 'node:url';

const [, , srcDir = 'banners', outDir = '_site'] = process.argv;
const IMG = ['.jpg', '.jpeg', '.png', '.webp', '.gif', '.bmp'];
const VID = ['.mp4', '.webm', '.mkv', '.m4v', '.mov', '.3gp'];

fs.rmSync(outDir, { recursive: true, force: true });
fs.mkdirSync(path.join(outDir, 'media'), { recursive: true });

let settings = {};
const settingsFile = path.join(srcDir, 'settings.json');
if (fs.existsSync(settingsFile)) {
  try {
    settings = JSON.parse(fs.readFileSync(settingsFile, 'utf8').replace(/^﻿/, ''));
  } catch (e) {
    console.error('settings.json is not valid JSON:', e.message);
    process.exit(1);
  }
}

const files = fs.readdirSync(srcDir)
  .filter(f => !f.startsWith('_') && !f.startsWith('.'))
  .filter(f => [...IMG, ...VID].includes(path.extname(f).toLowerCase()))
  .sort((a, b) => a.localeCompare(b, undefined, { numeric: true }));

const items = [];
for (const f of files) {
  const full = path.join(srcDir, f);
  const ext = path.extname(f).toLowerCase();
  const base = f.slice(0, -ext.length);
  const buf = fs.readFileSync(full);
  const v = crypto.createHash('sha1').update(buf).digest('hex').slice(0, 10);
  fs.copyFileSync(full, path.join(outDir, 'media', f));

  const item = { type: VID.includes(ext) ? 'video' : 'image', file: 'media/' + encodeURIComponent(f), v };

  // Optional caption file with the same name: 01-implants.jpg -> 01-implants.txt
  const txt = path.join(srcDir, base + '.txt');
  if (fs.existsSync(txt)) {
    const lines = fs.readFileSync(txt, 'utf8').replace(/^﻿/, '').split(/\r?\n/);
    const body = [];
    for (const line of lines) {
      const m = line.match(/^\s*(title|duration|from|until)\s*[:=]\s*(.*)$/i);
      if (m) {
        const key = m[1].toLowerCase();
        const val = m[2].trim();
        if (key === 'duration') item.durationSeconds = parseInt(val, 10) || 0;
        else item[key] = val;
      } else {
        body.push(line);
      }
    }
    while (body.length && !body[0].trim()) body.shift();
    while (body.length && !body[body.length - 1].trim()) body.pop();
    if (!item.title && body.length) item.title = body.shift().trim();
    const text = body.join('\n').trim();
    if (text) item.text = text;
  }
  items.push(item);
}

const playlist = { generated: new Date().toISOString(), settings, items };
fs.writeFileSync(path.join(outDir, 'playlist.json'), JSON.stringify(playlist, null, 2));

// Browser preview page (open https://<user>.github.io/<repo>/ to check the banners)
const here = path.dirname(fileURLToPath(import.meta.url));
fs.copyFileSync(path.join(here, 'preview.html'), path.join(outDir, 'index.html'));

console.log(`Feed built: ${items.length} banner(s)`);
for (const i of items) console.log(` - ${decodeURIComponent(i.file)}  ${i.title ?? ''}`);
