import test from 'node:test';
import assert from 'node:assert/strict';
import { html, headings, assertInternalLinksResolve, assertImagesExist, exists } from './helpers.mjs';

const ZIP = (chip) => `https://github.com/BeeDSP/SigLink/releases/download/v0.4.0/SigLink-0.4.0-${chip}.zip`;
const SLUGS = ['start/requirements', 'guide/prepare', 'guide/wiring', 'guide/install', 'guide/sigmastudio',
  'guide/reset-restore', 'guide/troubleshooting', 'guide/uninstall'];

// Section headings (numbers included) migrated from the former English/Thai offline guide.
const LOCALES = {
  en: {
    headings: {
      'start/requirements': ['What you need'],
      'guide/prepare': ['1. Prepare', '2. Install SigmaStudio 4.7'],
      'guide/wiring': ['3. Wiring', '4. Plug'],
      'guide/install': ['5. Run install.bat'],
      'guide/sigmastudio': ['6. Add the ADAU1701 and SigLink to the project', '7. Back up the EEPROM',
        '8. Build a simple circuit: Input → Volume → Output', '9. Link Compile Download',
        '10. Write Program: write the program to the EEPROM'],
      'guide/reset-restore': ['The other two buttons: Reset DSP & Restore', 'Reset DSP', 'Restore'],
      'guide/troubleshooting': ['Troubleshooting'],
      'guide/uninstall': ['Uninstall'],
    },
    alt: 'SigLink block connected to ADAU1701 in Hardware Configuration',
    notice: 'This content is not available in your language yet.',
  },
  th: {
    headings: {
      'start/requirements': ['สิ่งที่ต้องมี'],
      'guide/prepare': ['1. เตรียมบอร์ด ESP32', '2. ติดตั้ง SigmaStudio 4.7'],
      'guide/wiring': ['3. ต่อสาย', '4. เสียบ ESP32-C3 / ESP32-S2 เข้าคอมพิวเตอร์'],
      'guide/install': ['5. รัน install.bat'],
      'guide/sigmastudio': ['6. เพิ่ม ADAU1701 และ SigLink ในโปรเจกต์', '7. สำรองข้อมูล EEPROM',
        '8. สร้างวงจรอย่างง่าย: Input → Volume → Output', '9. Link Compile Download',
        '10. Write Program: เขียนโปรแกรมลง EEPROM'],
      'guide/reset-restore': ['อีกสองปุ่ม: Reset DSP และ Restore', 'Reset DSP', 'Restore'],
      'guide/troubleshooting': ['การแก้ปัญหา'],
      'guide/uninstall': ['ถอนการติดตั้ง'],
    },
    alt: 'บล็อก SigLink เชื่อมกับ ADAU1701 ใน Hardware Configuration',
    notice: 'เนื้อหานี้ยังไม่มีในภาษาของคุณ',
  },
};

for (const [lang, L] of Object.entries(LOCALES)) {
  const at = (slug) => `${lang}/${slug}`;
  const pages = SLUGS.map(at);

  test(`${lang}: each page has its section headings`, () => {
    for (const [slug, wanted] of Object.entries(L.headings)) {
      const hs = headings(at(slug));
      for (const w of wanted)
        assert.ok(hs.some((h) => h.includes(w)), `${at(slug)}: missing heading "${w}" in ${JSON.stringify(hs)}`);
    }
  });

  test(`${lang}: pages are in ${lang} (html lang) and not Starlight fallbacks`, () => {
    for (const page of pages) {
      const h = html(page);
      assert.match(h, new RegExp(`<html lang="${lang}"`), page);
      assert.ok(!h.includes(L.notice), `${page}: shows the untranslated-content notice`);
      assert.doesNotMatch(h, /sl-fallback|Chuẩn bị|Bạn cần gì/, `${page}: Vietnamese fallback content`);
    }
  });

  test(`${lang}: no placeholders or hardcoded versions leak into pages`, () => {
    for (const page of pages)
      assert.doesNotMatch(html(page), /\{(RELEASE|CHIP|BOARD|PLUGIN_VERSION|FIRMWARE_VERSION|FIRMWARE_FILE|ESPTOOL_VERSION)\}|\{\{[A-Z_]+\}\}|Placeholder\./, page);
  });

  test(`${lang}: wiring has both boards`, () => {
    const h = html(at('guide/wiring'));
    assert.match(h, /GPIO5\b/);
    assert.match(h, /GPIO35\b/);
    assert.match(h, new RegExp(`/guide/esp32c3-wiring\\.${lang}\\.svg`));
    assert.match(h, new RegExp(`/guide/esp32s2-wiring\\.${lang}\\.svg`));
  });

  test(`${lang}: prepare has board tabs, both downloads and the ?board= script`, () => {
    const h = html(at('guide/prepare'));
    assert.ok(h.includes(ZIP('esp32c3')) && h.includes(ZIP('esp32s2')));
    assert.match(h, /data-sync-key="board"/);
    assert.match(h, /role="tab"[^>]*>\s*ESP32-C3\s*</);
    assert.match(h, /role="tab"[^>]*>\s*ESP32-S2\s*</);
    assert.match(h, /starlight-synced-tabs__board/);
    assert.match(h, /URLSearchParams|searchParams/);
    assert.match(h, new RegExp(`/guide/esp32c3-pins\\.${lang}\\.svg`));
    assert.match(h, new RegExp(`/guide/esp32s2-pins\\.${lang}\\.svg`));
  });

  test(`${lang}: firmware version comes from release data`, () => {
    assert.match(html(at('guide/install')), /firmware 1\.4/);
    assert.match(html(at('guide/sigmastudio')), /SigLink fw 1\.4/);
  });

  test(`${lang}: every guide image exists in dist`, () => {
    for (const page of pages) assertImagesExist(assert, page);
    assert.ok(html(at('guide/sigmastudio')).includes(`alt="${L.alt}"`));
  });

  test(`${lang}: every internal link resolves (page and anchor) and stays in ${lang}`, () => {
    for (const page of pages) {
      assertInternalLinksResolve(assert, page);
      const main = html(page).match(/<main[\s\S]*<\/main>/)[0]; // the language switcher legitimately links to vi
      for (const m of main.matchAll(/<a\s[^>]*href="(\/(?:guide|start|wiki)\/[^"]*)"/g))
        assert.fail(`${page}: link ${m[1]} leaves ${lang}`);
    }
  });

  test(`${lang}: every guide page has og:description`, () => {
    for (const page of pages)
      assert.match(html(page), /<meta property="og:description" content="[^"]{20,}"/, page);
  });

  test(`${lang}: offline copy is not mentioned`, () => {
    for (const page of pages)
      assert.doesNotMatch(html(page), /index\.en\.html|index\.html|offline|ออฟไลน์/i, page);
    assert.match(html(at('guide/install')), /Done\. Next: follow the guide from "Add ADAU1701 and SigLink": https:\/\/siglink\.pages\.dev\/en\/guide\/sigmastudio\//);
  });
}

test('th: the installer and program are in English (note on the pages with the install steps)', () => {
  assert.match(html('th/guide/prepare'), /โปรแกรมและตัวติดตั้งแสดงข้อความเป็นภาษาอังกฤษ/);
  assert.match(html('th/guide/install'), /ตัวติดตั้งแสดงข้อความเป็นภาษาอังกฤษ/);
});

test('en/th diagrams exist and carry their language', () => {
  for (const lang of ['en', 'th'])
    for (const f of ['esp32c3-pins', 'esp32s2-pins', 'esp32c3-wiring', 'esp32s2-wiring'])
      assert.ok(exists(`guide/${f}.${lang}.svg`), `${f}.${lang}.svg`);
});
