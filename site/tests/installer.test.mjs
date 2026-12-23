import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { html, plain } from './helpers.mjs';

const ps1 = readFileSync(
  fileURLToPath(new URL('../../release/package/tools/siglink-setup.ps1', import.meta.url)), 'utf8');

// The last "Say '...' 'White'" lines of a successful run (the block after Install-Firmware).
const from = ps1.indexOf('if (-not $PluginOnly) {');
const block = ps1.slice(from, ps1.indexOf('} catch {', from));
const said = [...block.matchAll(/^\s*Say '(.*)' 'White'\s*$/gm)].map((m) => m[1].replace(/''/g, "'"));

test('installer: the final message has three lines', () => {
  assert.equal(said.length, 3);
  assert.match(said[0], /^Done\. Next: follow the guide from "Add ADAU1701 and SigLink": https:\/\/siglink\.pages\.dev\/en\/guide\/sigmastudio\/$/);
  assert.match(said[1], /^In SigmaStudio: /);
});

test('install page console sample shows every final installer line, in order', () => {
  for (const p of ['guide/install', 'en/guide/install', 'th/guide/install']) {
    const text = plain(html(p)).replace(/&quot;/g, '"').replace(/&#x22;/g, '"');
    let at = -1;
    for (const line of said) {
      const i = text.indexOf(line, at + 1);
      assert.ok(i > at, `${p}: missing or out of order: ${line}`);
      at = i;
    }
    assert.ok(text.indexOf('Press any key to continue', at) > at, p);
  }
});
