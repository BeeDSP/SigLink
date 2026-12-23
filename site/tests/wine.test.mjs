import test from 'node:test';
import assert from 'node:assert/strict';
import { mkdtempSync, cpSync, rmSync, readdirSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { html, plain, exists, assertInternalLinksResolve } from './helpers.mjs';

const NEEDS_RELEASE = { '': /SigLink 0\.5\.1 trở lên/, en: /SigLink 0\.5\.1 or newer/, th: /SigLink 0\.5\.1 ขึ้นไป/ };
const FIRMWARE = { '': /--firmware-only/, en: /--firmware-only/, th: /--firmware-only/ };
const CLOSE = { '': /đóng SigmaStudio/, en: /close SigmaStudio/, th: /ปิด SigmaStudio/ };

const CAUTION = { '': /chưa được test/, en: /not tested yet/, th: /ยังไม่ได้ทดสอบ/ };

for (const [lang, re] of Object.entries(CAUTION)) {
  const page = lang ? `${lang}/guide/wine` : 'guide/wine';
  test(`${page}: caution aside, key facts, no build instructions`, () => {
    assert.ok(exists(`${page}/index.html`), page);
    const h = html(page);
    const main = h.slice(h.indexOf('<main'));
    const text = plain(main);
    const firstAside = main.indexOf('starlight-aside');
    assert.ok(firstAside >= 0 && /starlight-aside--caution/.test(main.slice(firstAside - 40, firstAside + 80)), 'caution aside');
    const asideText = plain(main.slice(firstAside, main.indexOf('</aside>', firstAside)));
    assert.match(asideText, re);
    assert.match(asideText, NEEDS_RELEASE[lang], 'version requirement in the aside');
    assert.match(asideText, /plugin 0\.4\.1|ปลั๊กอิน 0\.4\.1/);
    assert.match(asideText, /install\.sh/, 'aside names install.sh');
    assert.match(text, FIRMWARE[lang], 'firmware note');
    assert.match(text, CLOSE[lang], 'close SigmaStudio before editing addins.xml');
    assert.ok(main.indexOf('<h2') > firstAside, 'aside precedes first heading');
    for (const s of ['dotnet472', 'gdiplus', 'cu.usbmodem', 'ttyACM', 'dialout', 'host ports:', 'addins.xml'])
      assert.ok(text.includes(s), `${page}: ${s}`);
    // one command installs plugin + firmware; no manual addins.xml path or install.bat on Wine
    assert.ok(text.includes('bash install.sh'), `${page}: bash install.sh`);
    assert.ok(text.includes('<addin') && text.includes('AppData/Local/SigLink/plugin') && text.includes('--plugin-only') && text.includes('--port'), `${page}: options`);
    for (const s of ['install.bat -FirmwareOnly', 'AppData/Roaming/Analog Devices/SigmaStudio 4.7/addins.xml', 'drive_c/SigLink/'])
      assert.ok(!text.includes(s), `${page}: must not mention ${s}`);
    // the plugin finds the board by itself now: no manual COM mapping, no build steps
    for (const s of ['dotnet build', 'SigmaStudioDir', 'Wine\\Ports', 'dosdevices', 'wineserver -k'])
      assert.ok(!text.includes(s), `${page}: must not mention ${s}`);
    assert.match(h, /<meta property="og:description" content="[^"]{20,}"/);
    assert.ok(h.includes('https://github.com/BeeDSP/SigLink/blob/main/docs/04-wine.md'));
    // macOS / Linux tabs, synced across the page
    assert.match(main, /data-sync-key="os"/);
    assert.ok(main.includes('>macOS<') && main.includes('>Linux<'), `${page}: os tabs`);
    assertInternalLinksResolve(assert, page);
  });
}

test('check-i18n lists a root page missing its en file', () => {
  const root = fileURLToPath(new URL('../src/content/docs/', import.meta.url));
  const tmp = mkdtempSync(join(tmpdir(), 'i18n-'));
  try {
    cpSync(root, tmp, { recursive: true });
    const before = execFileSync('node', ['scripts/check-i18n.mjs', tmp], { encoding: 'utf8' });
    rmSync(join(tmp, 'en/guide/wine.mdx'));
    const out = execFileSync('node', ['scripts/check-i18n.mjs', tmp], { encoding: 'utf8' });
    assert.match(out, /^missing en: guide\/wine$/m);
    assert.ok(!/missing th/.test(out));
    // delta only: pages already missing in the real tree must not matter
    const added = out.split('\n').filter((l) => l && !before.split('\n').includes(l));
    assert.deepEqual(added, ['missing en: guide/wine']);
    assert.deepEqual(before.split('\n').filter((l) => l && !out.split('\n').includes(l)), []);
  } finally { rmSync(tmp, { recursive: true, force: true }); }
});
