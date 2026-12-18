import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join } from 'node:path';

const dist = fileURLToPath(new URL('../dist/', import.meta.url));

/** HTML of a built page; path like 'en/guide/wiring' or '' (root). */
export const html = (path) => readFileSync(join(dist, path, 'index.html'), 'utf8');

/** True when a file exists under site/dist/. */
export const exists = (path) => existsSync(join(dist, path));
