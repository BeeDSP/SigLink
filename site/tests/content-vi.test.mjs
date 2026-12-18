import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';
import { html, exists } from './helpers.mjs';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));
const ZIP = (chip) => `https://github.com/BeeDSP/SigLink/releases/download/v0.4.0/SigLink-0.4.0-${chip}.zip`;

// Section headings (numbers included) copied from release/package/index.html.
const PAGES = {
  'start/requirements': ['Bạn cần gì'],
  'guide/prepare': ['1. Chuẩn bị', '2. Cài SigmaStudio 4.7'],
  'guide/wiring': ['3. Nối dây', '4. Cắm'],
  'guide/install': ['5. Chạy install.bat'],
  'guide/sigmastudio': ['6. Thêm ADAU1701 và SigLink vào project', '7. Backup EEPROM', '8. Tạo một mạch đơn giản: Input → Volume → Output',
    '9. Link Compile Download', '10. Write Program: ghi chương trình vào EEPROM'],
  'guide/reset-restore': ['Hai nút còn lại: Reset DSP', 'Reset DSP', 'Restore'],
  'guide/troubleshooting': ['Sự cố thường gặp'],
  'guide/uninstall': ['Gỡ cài đặt'],
};
const text = (s) => s.replace(/<[^>]+>/g, '').replace(/&amp;/g, '&').replace(/&#x3E;/g, '>');
const headings = (page) => [...html(page).matchAll(/<h[1-4][^>]*>([\s\S]*?)<\/h[1-4]>/g)].map((m) => text(m[1]).replace(/\s+/g, ' ').trim());

test('each page has its section headings', () => {
  for (const [page, wanted] of Object.entries(PAGES)) {
    const hs = headings(page);
    for (const w of wanted)
      assert.ok(hs.some((h) => h.includes(w)), `${page}: missing heading "${w}" in ${JSON.stringify(hs)}`);
  }
});

test('no placeholders or hardcoded versions leak into pages', () => {
  for (const page of Object.keys(PAGES)) {
    const h = html(page);
    assert.doesNotMatch(h, /\{(RELEASE|CHIP|BOARD|PLUGIN_VERSION|FIRMWARE_VERSION|FIRMWARE_FILE|ESPTOOL_VERSION)\}|\{\{[A-Z_]+\}\}/, page);
  }
});

test('wiring has both boards', () => {
  const h = html('guide/wiring');
  assert.match(h, /GPIO5\b/);
  assert.match(h, /GPIO35\b/);
});

test('prepare has board tabs, both downloads and the ?board= script', () => {
  const h = html('guide/prepare');
  assert.ok(h.includes(ZIP('esp32c3')) && h.includes(ZIP('esp32s2')));
  assert.match(h, /data-sync-key="board"/);
  assert.match(h, /role="tab"[^>]*>\s*ESP32-C3\s*</);
  assert.match(h, /role="tab"[^>]*>\s*ESP32-S2\s*</);
  assert.match(h, /starlight-synced-tabs__board/);
  assert.match(h, /URLSearchParams|searchParams/);
  assert.match(h, /esp32s2/);
});

test('firmware version comes from release data', () => {
  assert.match(html('guide/install'), /firmware 1\.4/);
  assert.match(html('guide/sigmastudio'), /SigLink fw 1\.4/);
});

test('every guide image exists in dist', () => {
  for (const page of Object.keys(PAGES))
    for (const m of html(page).matchAll(/<img[^>]*\ssrc="([^"]+)"/g)) {
      const src = m[1];
      if (/^https?:/.test(src)) continue;
      assert.ok(exists(src.replace(/^\//, '')), `${page}: image ${src}`);
    }
  assert.match(html('guide/sigmastudio'), /alt="Khối SigLink nối với ADAU1701 trong Hardware Configuration"/);
});

test('every internal link resolves (page and anchor)', () => {
  for (const page of Object.keys(PAGES))
    for (const m of html(page).matchAll(/<a\s[^>]*href="([^"]+)"/g)) {
      const href = m[1].replaceAll('&amp;', '&');
      if (!href.startsWith('/') || href.startsWith('//')) continue;
      const [pathq, hash] = href.split('#');
      const path = pathq.split('?')[0];
      const file = path.endsWith('/') ? join(dist, path, 'index.html') : join(dist, path);
      assert.ok(existsSync(file), `${page}: ${href} -> missing ${file}`);
      if (hash && file.endsWith('.html'))
        assert.ok(readFileSync(file, 'utf8').includes(`id="${decodeURIComponent(hash)}"`), `${page}: anchor ${href}`);
    }
});

test('every guide page has og:description', () => {
  for (const page of Object.keys(PAGES))
    assert.match(html(page), /<meta property="og:description" content="[^"]{20,}"/, page);
});

test('offline copy is no longer mentioned', () => {
  for (const page of Object.keys(PAGES))
    assert.doesNotMatch(html(page), /index\.en\.html|index\.html|bản offline/, page);
  assert.match(html('guide/install'), /Done\. Next: follow the guide from "Add ADAU1701 and SigLink": https:\/\/siglink\.pages\.dev\/en\/guide\/sigmastudio\//);
});
