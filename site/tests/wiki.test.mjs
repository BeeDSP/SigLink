import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, cpSync, rmSync, readdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { html, plain, exists, assertInternalLinksResolve } from './helpers.mjs';

const CAUTION = { '': /chưa được test trên phần cứng/, en: /untested on hardware/i, th: /ฮาร์ดแวร์/ };

for (const [lang, re] of Object.entries(CAUTION)) {
  const page = lang ? `${lang}/wiki/wine` : 'wiki/wine';
  test(`${page}: caution aside, key facts, no build instructions`, () => {
    assert.ok(exists(`${page}/index.html`), page);
    const h = html(page);
    const main = h.slice(h.indexOf('<main'));
    const text = plain(main);
    const firstAside = main.indexOf('starlight-aside');
    assert.ok(firstAside >= 0 && /starlight-aside--caution/.test(main.slice(firstAside - 40, firstAside + 80)), 'caution aside');
    assert.match(plain(main.slice(firstAside, firstAside + 900)), re);
    assert.ok(main.indexOf('<h2') > firstAside, 'aside precedes first heading');
    for (const s of ['dotnet472', 'gdiplus', 'cu.usbmodem', 'HKLM\\Software\\Wine\\Ports', 'addins.xml'])
      assert.ok(text.includes(s), `${page}: ${s}`);
    for (const s of ['dotnet build', 'SigmaStudioDir']) assert.ok(!text.includes(s), `${page}: must not mention ${s}`);
    assert.match(h, /<meta property="og:description" content="[^"]{20,}"/);
    assert.ok(h.includes('https://github.com/BeeDSP/SigLink/blob/main/docs/04-wine.md'));
    assertInternalLinksResolve(assert, page);
  });
}

test('check-i18n lists a root page missing its en file', () => {
  const root = fileURLToPath(new URL('../src/content/docs/', import.meta.url));
  const tmp = mkdtempSync(join(tmpdir(), 'i18n-'));
  try {
    cpSync(root, tmp, { recursive: true });
    const clean = execFileSync('node', ['scripts/check-i18n.mjs', tmp], { encoding: 'utf8' });
    assert.equal(clean.trim(), '');
    rmSync(join(tmp, 'en/wiki/wine.mdx'));
    const out = execFileSync('node', ['scripts/check-i18n.mjs', tmp], { encoding: 'utf8' });
    assert.match(out, /^missing en: wiki\/wine$/m);
    assert.ok(!/missing th/.test(out));
  } finally { rmSync(tmp, { recursive: true, force: true }); }
});
