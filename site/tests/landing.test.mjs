import { test } from 'node:test';
import assert from 'node:assert/strict';
import { html } from './helpers.mjs';

const base = 'https://github.com/BeeDSP/SigLink/releases/download/v0.4.0/SigLink-0.4.0-';
const DESC = {
  '': 'Nạp và tinh chỉnh ADAU1701 từ SigmaStudio qua một board ESP32-C3 hoặc ESP32-S2 cắm USB, thay cho mạch nạp USBi. Bộ cài miễn phí, hướng dẫn từng bước.',
  en: 'Program and tune an ADAU1701 from SigmaStudio through a USB ESP32-C3 or ESP32-S2 board, instead of a USBi programmer. Free installer, step-by-step guide.',
  th: 'โปรแกรมและปรับจูน ADAU1701 จาก SigmaStudio ผ่านบอร์ด ESP32-C3 หรือ ESP32-S2 ที่เสียบ USB แทนเครื่องโปรแกรม USBi ตัวติดตั้งฟรี พร้อมคู่มือทีละขั้นตอน',
};
const TITLE = {
  '': 'SigLink 0.4.0 – nạp ADAU1701 từ SigmaStudio qua ESP32',
  en: 'SigLink 0.4.0 – program the ADAU1701 from SigmaStudio over an ESP32',
  th: 'SigLink 0.4.0 – โปรแกรม ADAU1701 จาก SigmaStudio ผ่าน ESP32',
};

test('landing download buttons (sample = v0.4.0)', () => {
  for (const p of ['', 'en', 'th']) {
    const h = html(p);
    assert.ok(h.includes(`href="${base}esp32c3.zip"`), p);
    assert.ok(h.includes(`href="${base}esp32s2.zip"`), p);
    assert.match(h, /7315fc26c12a02010ee5a5653b396748ebd3b3b1427563dbfd7a705a7c330746/);
    assert.match(h, /754674b41a36cd8a9f21d02740c321d5f0d7a0a24e1124bbcb449f23bb2373a0/);
    assert.match(h, /\(11\.1 MB\)/);
    assert.match(h, /guide\/prepare\/\?board=esp32c3/);
    assert.match(h, /guide\/prepare\/\?board=esp32s2/);
    assert.match(h, /SigmaStudio 4\.7/);
    assert.doesNotMatch(h, /\{rel\}/);
  }
  assert.match(html('en'), /<title>SigLink 0.4.0 – program the ADAU1701 from SigmaStudio over an ESP32/);
});

test('landing titles, og:description, locale-aware guide links', () => {
  for (const [p, d] of Object.entries(DESC)) {
    const h = html(p);
    assert.ok(h.includes(`<title>${TITLE[p]} | SigLink</title>`), p);
    const esc = d.replaceAll('&', '&#38;').replaceAll('"', '&#34;');
    assert.ok(h.includes(`<meta property="og:description" content="${d}"`) || h.includes(`<meta property="og:description" content="${esc}"`), p);
  }
  assert.match(html('en'), /href="\/en\/guide\/prepare\/\?board=esp32c3"/);
  assert.match(html('th'), /href="\/th\/guide\/prepare\/\?board=esp32c3"/);
  assert.match(html(''), /href="\/guide\/prepare\/\?board=esp32c3"/);
  assert.match(html('en'), /Wires: GPIO5 SDA/);
});

test('board summaries in every locale', () => {
  assert.match(html(''), /Dây: GPIO5 SDA, GPIO6 SCL, GPIO7 WP, GPIO8 RST, G\./);
  assert.match(html(''), /Wemos\/Lolin S2 Mini: USB-C, 2×16 chân\./);
  assert.match(html('en'), /Wires: GPIO35 SDA/);
  assert.match(html('th'), /สายที่ต่อ: GPIO5 SDA, GPIO6 SCL, GPIO7 WP, GPIO8 RST, G/);
  assert.match(html('th'), /2×16 ขา สายที่ต่อ: GPIO35 SDA/);
});

test('landing: cross-platform section links to the Wine guide', () => {
  for (const [p, href] of [['', '/guide/wine/'], ['en', '/en/guide/wine/'], ['th', '/th/guide/wine/']]) {
    const h = html(p);
    assert.match(h, /<h2[^>]*>Windows, macOS (và|and|และ) Linux<\/h2>/, p);
    assert.ok(h.includes(`href="${href}"`), p);
  }
});
