import test from 'node:test';
import assert from 'node:assert/strict';
import { html, exists } from './helpers.mjs';

test('every slug is built in every locale', () => {
  for (const lang of ['', 'en/', 'th/'])
    for (const slug of ['', 'start/requirements', 'guide/prepare', 'guide/wiring', 'guide/install',
                        'guide/sigmastudio', 'guide/reset-restore', 'guide/troubleshooting',
                        'guide/uninstall', 'guide/wine'])
      assert.ok(exists(`${lang}${slug}${slug ? '/' : ''}index.html`), lang + slug);
});
test('html lang per locale', () => {
  assert.match(html(''), /<html[^>]* lang="vi"/);
  assert.match(html('en'), /<html[^>]* lang="en"/);
  assert.match(html('th'), /<html[^>]* lang="th"/);
});
test('assets and search index', () => {
  for (const f of ['favicon.ico', 'og/og-vi.png', 'og/og-en.png', 'og/og-th.png', 'guide/hw-wired.png'])
    assert.ok(exists(f), f);
  assert.ok(exists('pagefind/pagefind.js'));
});
test('sidebar groups translated', () => {
  assert.match(html('guide/wiring'), /Hướng dẫn/);
  assert.match(html('en/guide/wiring'), /Guide/);
});
