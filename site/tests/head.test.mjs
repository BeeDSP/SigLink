import { test } from 'node:test';
import assert from 'node:assert/strict';
import { html } from './helpers.mjs';

const L = { '': ['vi', 'vi_VN'], 'en': ['en', 'en_US'], 'th': ['th', 'th_TH'] };
const count = (h, re) => (h.match(re) || []).length;
for (const [p, [lang, loc]] of Object.entries(L)) for (const slug of ['', 'guide/wiring']) {
  const path = [p, slug].filter(Boolean).join('/');
  test(`meta ${path || '/'}`, () => {
    const h = html(path);
    const url = 'https://siglink.pages.dev/' + (path ? path + '/' : '');
    assert.match(h, new RegExp(`<meta property="og:image" content="https://siglink.pages.dev/og/og-${lang}.png"`));
    assert.match(h, /<meta property="og:image:width" content="1200"/);
    assert.match(h, /<meta property="og:image:height" content="630"/);
    assert.match(h, /<meta property="og:image:alt" content="[^"]+"/);
    assert.match(h, /<meta name="twitter:image:alt" content="[^"]+"/);
    assert.match(h, /<meta property="og:type" content="website"/);
    assert.match(h, new RegExp(`<meta property="og:locale" content="${loc}"`));
    assert.match(h, /<meta name="twitter:card" content="summary_large_image"/);
    assert.match(h, new RegExp(`<link rel="canonical" href="${url}"`));
    assert.match(h, /hreflang="x-default" href="https:\/\/siglink.pages.dev\//);
    for (const x of ['vi', 'en', 'th']) assert.match(h, new RegExp(`hreflang="${x}"`));
    for (const re of [/property="og:type"/g, /property="og:locale"/g, /property="og:url"/g, /name="twitter:card"/g,
      /rel="canonical"/g, /hreflang="x-default"/g, /property="og:image"/g, /property="og:title"/g])
      assert.equal(count(h, re), 1, String(re));
    assert.match(h, /PolyForm Noncommercial/);
    assert.match(h, /<a href="https:\/\/github.com\/BeeDSP\/SigLink">/);
    assert.doesNotMatch(h, /<starlight-lang-select/);   // the theme picker is still a select
    const other = lang === 'en' ? 'vi' : 'en';   // the current language is not a link
    assert.match(h, new RegExp(`href="[^"]*\\?lang=${other}"`));
    assert.doesNotMatch(h, new RegExp(`href="[^"]*\\?lang=${lang}"`));
  });
}
