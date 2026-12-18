import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));

/** HTML of a built page; path like 'en/guide/wiring' or '' (root). */
export const html = (path) => readFileSync(join(dist, path, 'index.html'), 'utf8');

/** True when a file exists under site/dist/. */
export const exists = (path) => existsSync(join(dist, path));

/** Plain text of an HTML fragment (tags dropped, common entities decoded). */
export const plain = (s) => s.replace(/<[^>]+>/g, '')
  .replace(/&amp;/g, '&').replace(/&#x26;/g, '&').replace(/&#x3E;/g, '>').replace(/&gt;/g, '>').replace(/&lt;/g, '<');

/** Text of every h1-h4 on a built page. */
export const headings = (page) =>
  [...html(page).matchAll(/<h[1-4][^>]*>([\s\S]*?)<\/h[1-4]>/g)].map((m) => plain(m[1]).replace(/\s+/g, ' ').trim());

/** Assert every <a href="/..."> on the page points to an existing dist page and (when given) anchor. */
export function assertInternalLinksResolve(assert, page) {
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
}

/** Assert every local <img src> on the page exists in dist. */
export function assertImagesExist(assert, page) {
  for (const m of html(page).matchAll(/<img[^>]*\ssrc="([^"]+)"/g)) {
    if (/^https?:/.test(m[1])) continue;
    assert.ok(exists(m[1].replace(/^\//, '')), `${page}: image ${m[1]}`);
  }
}
