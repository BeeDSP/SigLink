// Lists root (vi) pages that lack an en/ or th/ counterpart. Always exits 0.
// Usage: node scripts/check-i18n.mjs [docsDir]   (or env DOCS_DIR)
import { readdirSync } from 'node:fs';
import { join, relative, extname } from 'node:path';
import { fileURLToPath } from 'node:url';

const LOCALES = ['en', 'th'];
const docs = process.argv[2] || process.env.DOCS_DIR
  || fileURLToPath(new URL('../src/content/docs/', import.meta.url));

const slugs = (dir, base = dir) => readdirSync(dir, { withFileTypes: true }).flatMap((e) => {
  const p = join(dir, e.name);
  if (e.isDirectory()) return slugs(p, base);
  return ['.md', '.mdx'].includes(extname(e.name)) ? [relative(base, p).slice(0, -extname(e.name).length)] : [];
});

const root = slugs(docs).filter((s) => !LOCALES.some((l) => s.startsWith(`${l}/`)));
for (const l of LOCALES) {
  const have = new Set(slugs(join(docs, l)));
  for (const s of root.sort()) if (!have.has(s)) console.log(`missing ${l}: ${s}`);
}
