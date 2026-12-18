import test from 'node:test';
import assert from 'node:assert/strict';
import { existsSync, readFileSync, writeFileSync, rmSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const site = fileURLToPath(new URL('..', import.meta.url));
const releaseJson = join(site, 'src', 'data', 'release.json');
const sample = JSON.parse(readFileSync(join(site, 'src', 'data', 'release.sample.json'), 'utf8'));

// build:sample must use the sample even when a (real) release.json is present.
test('SIGLINK_RELEASE_SAMPLE=1 ignores an existing release.json', () => {
  const backup = existsSync(releaseJson) ? readFileSync(releaseJson) : null;
  const out = mkdtempSync(join(tmpdir(), 'sample-build-'));
  try {
    writeFileSync(releaseJson, JSON.stringify({ ...sample, release: '9.9.9' }));
    execFileSync('npx', ['astro', 'build', '--outDir', out], {
      cwd: site, stdio: 'pipe', env: { ...process.env, SIGLINK_RELEASE_SAMPLE: '1' },
    });
    const landing = readFileSync(join(out, 'index.html'), 'utf8');
    assert.ok(landing.includes(sample.release), 'landing shows the sample release ' + sample.release);
    assert.ok(!landing.includes('9.9.9'), 'landing must not show release.json');
  } finally {
    if (backup) writeFileSync(releaseJson, backup); else rmSync(releaseJson, { force: true });
    rmSync(out, { recursive: true, force: true });
  }
});
