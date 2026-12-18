import test from 'node:test';
import assert from 'node:assert/strict';
import { onRequest, pageOf, urlFor } from '../functions/_middleware.js';

const ff = 'Mozilla/5.0 Firefox/130';
const go = (path, h = {}, method = 'GET') => onRequest({
  request: new Request('https://siglink.pages.dev' + path, { method, headers: { 'User-Agent': ff, ...h } }),
  next: async () => new Response('ok'),
});

test('page routes', async () => {
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'en-US,en' })).headers.get('Location'), '/en/guide/wiring/');
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'vi,en' })).status, 200);
  assert.equal((await go('/en/', { Cookie: 'siglink_lang=vi' })).headers.get('Location'), '/');
  const r = await go('/?lang=th');
  assert.equal(r.headers.get('Location'), '/th/');
  assert.match(r.headers.get('Set-Cookie'), /siglink_lang=th/);
  assert.match(r.headers.get('Set-Cookie'), /Path=\/; Max-Age=31536000; SameSite=Lax; Secure/);
  assert.equal(r.headers.get('Cache-Control'), 'private, no-store');
  assert.equal(r.headers.get('Vary'), 'Accept-Language, Cookie');
  assert.equal((await go('/guide/prepare/?board=esp32s2&lang=en')).headers.get('Location'), '/en/guide/prepare/?board=esp32s2');
  assert.equal((await go('/en/guide/prepare/?board=esp32s2', { Cookie: 'siglink_lang=th' })).headers.get('Location'), '/th/guide/prepare/?board=esp32s2');
});

test('query order kept, lang dropped', async () => {
  assert.equal((await go('/guide/prepare/?a=1&lang=en&board=esp32c3')).headers.get('Location'), '/en/guide/prepare/?a=1&board=esp32c3');
});

test('en/th pages only switch by cookie; vi pass-through adds Vary', async () => {
  assert.equal((await go('/en/guide/wiring/', { 'Accept-Language': 'th' })).status, 200);
  const r = await go('/guide/wiring/', { 'Accept-Language': 'vi' });
  assert.equal(r.headers.get('Vary'), 'Accept-Language, Cookie');
});

test('bots never redirected by language', async () => {
  const r = await go('/', { 'User-Agent': 'facebookexternalhit/1.1', 'Accept-Language': 'en-US' });
  assert.equal(r.status, 200);
});

test('non GET/HEAD passes; HEAD redirects', async () => {
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'en' }, 'POST')).status, 200);
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'en' }, 'HEAD')).status, 302);
});

test('legacy guide URLs', async () => {
  for (const [from, to] of [['/esp32c3', '/guide/prepare/?board=esp32c3'], ['/esp32s2.html', '/guide/prepare/?board=esp32s2'],
                            ['/esp32c3.html', '/guide/prepare/?board=esp32c3'],
                            ['/en/esp32c3', '/en/guide/prepare/?board=esp32c3'], ['/th/esp32s2.html', '/th/guide/prepare/?board=esp32s2']]) {
    const r = await go(from, { Cookie: 'siglink_lang=en' });
    assert.equal(r.status, 301, from);
    assert.equal(r.headers.get('Location'), to, from);
  }
  const bot = await go('/esp32c3', { 'User-Agent': 'Googlebot/2.1' });
  assert.equal(bot.status, 301);
});

test('static files pass through', async () => {
  for (const p of ['/_astro/x.css', '/pagefind/pagefind.js', '/og/og-vi.png', '/guide/hw-wired.png', '/favicon.ico',
                   '/download/SigLink-0.4.0-esp32c3.zip', '/404', '/404.html', '/download/x']) {
    const r = await go(p, { Cookie: 'siglink_lang=en', 'Accept-Language': 'en' });
    assert.equal(r.status, 200, p);
    assert.equal(r.headers.get('Vary'), null, p);
  }
});

test('index.html forms map to the page', () => {
  assert.deepEqual(pageOf('/en/index.html'), { lang: 'en', page: '' });
  assert.deepEqual(pageOf('/guide/wiring'), { lang: 'vi', page: 'guide/wiring' });
  assert.deepEqual(pageOf('/en'), { lang: 'en', page: '' });
  assert.deepEqual(pageOf('/'), { lang: 'vi', page: '' });
  assert.deepEqual(pageOf('/th/guide/wiring/index.html'), { lang: 'th', page: 'guide/wiring' });
  assert.equal(pageOf('/x.png'), null);
  assert.equal(pageOf('/_astro/a'), null);
  assert.equal(urlFor('en', 'guide/wiring', '?a=1'), '/en/guide/wiring/?a=1');
  assert.equal(urlFor('vi', '', ''), '/');
});

test('/en without slash redirects by cookie', async () => {
  assert.equal((await go('/en', { Cookie: 'siglink_lang=vi' })).headers.get('Location'), '/');
});
