# SigLink site on Starlight Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Replace the hand-assembled HTML site of SigLink with an Astro Starlight site (guides + wiki, vi/en/th) built from Markdown in the repo, keeping URLs, language behaviour, link previews and downloads.

**Architecture:** New Node project `site/` (Astro + Starlight). Content = MDX per locale under `site/src/content/docs/` (root = vi, `en/`, `th/`). `release/build_site.py` keeps packaging (firmware, esptool, zips), writes `site/src/data/release.json`, runs the Astro build and writes `_redirects`. The Cloudflare Pages middleware moves to `site/functions/` and is generalized to any page.

**Tech Stack:** Astro 7.x, @astrojs/starlight 0.43.x (current stable at plan time: astro 7.5.2, starlight 0.43.3), @astrojs/react only if a task needs it (none does yet), node:test for tests, Python 3 for `build_site.py`, Cloudflare Pages + wrangler.

**Spec:** `docs/superpowers/specs/2026-12-18-site-starlight-design.md`

## Global Constraints

- Repo: `~/sigma-link-c3`. All paths below are relative to it.
- URLs: vi at `/`, en at `/en/`, th at `/th/`; English slugs identical in every locale. Page slugs exactly: `index` (landing), `start/requirements`, `guide/prepare`, `guide/wiring`, `guide/install`, `guide/sigmastudio`, `guide/reset-restore`, `guide/troubleshooting`, `guide/uninstall`, `wiki/wine`.
- Old URLs must keep working: `/`, `/en/`, `/th/`, `/esp32c3`, `/esp32s2`, `/esp32c3.html`, `/en/esp32c3`, `/th/esp32s2.html` (etc.), `/download/<zip>`, `/download/*`.
- Site URL `https://siglink.pages.dev`; GitHub `https://github.com/BeeDSP/SigLink`; Pages project `siglink`.
- Cookie `siglink_lang`; `?lang=vi|en|th` sets it. Bots (regex `BOTS` in the current middleware, unchanged) are never redirected by language.
- Link previews per language: `og:image` = `https://siglink.pages.dev/og/og-<lang>.png`, 1200×630, `og:locale` vi_VN / en_US / th_TH, `og:image:alt` = the current `OG_ALT[lang]` strings in `release/build_site.py`.
- Landing descriptions = current `DESC[lang]['']`; landing titles = current `T[lang]['title']` with `{rel}` filled.
- Footer on every page = current `T[lang]['footer']` license text, per language.
- Download buttons link to `https://github.com/BeeDSP/SigLink/releases/download/v<release>/SigLink-<release>-<chip>.zip` and show size in MB and SHA-256.
- Never commit: SigmaStudio DLLs, `site/node_modules/`, `site/dist/`, `site/.astro/`, `site/src/data/release.json`.
- Content is migrated, not rewritten: wording comes from `release/package/index.html` (vi), `release/i18n/en/index.html`, `release/i18n/th/index.html`, and the fragments in `release/boards/<chip>/` (vi) and `release/boards/<chip>/{en,th}/`. Placeholders (`{CHIP}`, `{{WIRING}}`...) become per-board tab content or "ESP32-C3 / ESP32-S2".
- Do not commit or push unless the controller says so; the controller handles git (see Execution notes).

## Review Focus

1. A Vietnamese link shared on Facebook/Zalo (bot UA, English Accept-Language) must return 200 with Vietnamese og tags, never a redirect.
2. `/en/` with an `siglink_lang=vi` cookie must go to `/`, and `/?lang=th` must set the cookie and go to `/th/`; query `board=` survives every language redirect.
3. Static files (`/_astro/*.css`, `/pagefind/*`, `/og/og-vi.png`, `/guide/hw-wired.png`, `/favicon.ico`, `/download/x.zip`, `/404`) pass through the middleware untouched even for non-bots with a cookie.
4. A Thai page whose translation is missing falls back to Vietnamese; `npm run check-i18n` must list it.
5. Running `build_site.py --packages-from` with the released v0.4.0 zips must leave their bytes unchanged (SHA-256 on the site equals the GitHub asset).

---

### Task 1: Scaffold the Starlight project

**Files:**
- Create: `site/package.json`, `site/package-lock.json`, `site/astro.config.mjs`, `site/tsconfig.json`, `site/src/content.config.ts`, `site/src/styles/siglink.css`, `site/src/data/release.sample.json`, `site/src/data/release.ts`, `site/src/content/i18n/{vi,en,th}.json`, `site/tests/helpers.mjs`, `site/tests/scaffold.test.mjs`, placeholder MDX for every slug in vi/en/th (title + one line, replaced in Tasks 3-6)
- Move (git mv): `release/package/guide/*.png` → `site/public/guide/`; `release/og/og-{vi,en,th}.png` → `site/public/og/`
- Create: `site/public/favicon.ico` (copy of `plugin/SigLink/SigLink_16.ico`)
- Modify: `release/og/render.py` (output dir → `site/public/og/`), `.gitignore` (add `site/node_modules/`, `site/dist/`, `site/.astro/`, `site/src/data/release.json`)

**Interfaces:**
- Produces: `getRelease(): Release` in `site/src/data/release.ts` — returns `src/data/release.json` if present; otherwise `release.sample.json` when running `astro dev` or when the env var `SIGLINK_RELEASE_SAMPLE=1` is set; otherwise throws (a real build never ships sample data by accident). `Release = { release: string; sigmaStudioVersion: string; repo: string; boards: Board[] }`, `Board = { chip: 'esp32c3'|'esp32s2'; chipName: string; board: string; wiring: string; zipName: string; zipUrl: string; zipSize: number; zipSha256: string; pluginVersion: string; firmwareVersion: string }`.
- Produces: `site/tests/helpers.mjs` exporting `html(path: string): string` (reads `site/dist/<path>/index.html`, `path` like `'en/guide/wiring'` or `''`) and `exists(path: string): boolean` (file under `site/dist/`).
- Produces: npm scripts `dev`, `build` (`astro build`), `build:sample` (`SIGLINK_RELEASE_SAMPLE=1 astro build`, used by every task's test loop), `test` (`node --test tests/`, reads `site/dist`), `check-i18n` (Task 6).
- Produces: i18n custom keys (extend Starlight's i18n schema): `siglink.footer`, `siglink.download.button`, `siglink.download.size`, `siglink.download.sha256`, `siglink.download.versions` (filled in Task 2/3).

- [ ] **Step 1: Write the failing test** `site/tests/scaffold.test.mjs`
```js
test('every slug is built in every locale', () => {
  for (const lang of ['', 'en/', 'th/'])
    for (const slug of ['', 'start/requirements', 'guide/prepare', 'guide/wiring', 'guide/install',
                        'guide/sigmastudio', 'guide/reset-restore', 'guide/troubleshooting',
                        'guide/uninstall', 'wiki/wine'])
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
```
- [ ] **Step 2:** `cd site && npm run build:sample && npm test` → FAIL (no project yet; first create package.json so the command runs).
- [ ] **Step 3: Implement.** Starlight config: `site: 'https://siglink.pages.dev'`, `defaultLocale: 'root'`, locales `root: {label: 'Tiếng Việt', lang: 'vi'}`, `en: {label: 'English', lang: 'en'}`, `th: {label: 'ไทย', lang: 'th'}`; `title: 'SigLink'`; logo from the plugin icon; `social` GitHub link to the repo; `customCss: ['./src/styles/siglink.css']`; sidebar groups with translations — Bắt đầu/Get started/เริ่มต้น (`start`), Hướng dẫn/Guide/คู่มือ (`guide`, explicit order prepare, wiring, install, sigmastudio, reset-restore, troubleshooting, uninstall), Wiki (`wiki`, autogenerate). Theme CSS: Starlight accent variables from the current palette (`--accent: #1f6feb` light, `#5b9dff` dark), font stack `"Segoe UI", "Leelawadee UI", "Noto Sans Thai", system-ui, sans-serif`. `release.sample.json` = the v0.4.0 values: release `0.4.0`, SigmaStudio `4.7`, plugin `0.3.0`, firmware `1.4`; esp32c3 `SigLink-0.4.0-esp32c3.zip` 11056150 bytes `7315fc26c12a02010ee5a5653b396748ebd3b3b1427563dbfd7a705a7c330746`, board `ESP32-C3 SuperMini`; esp32s2 `SigLink-0.4.0-esp32s2.zip` 11080459 bytes `754674b41a36cd8a9f21d02740c321d5f0d7a0a24e1124bbcb449f23bb2373a0`, board `ESP32-S2 Mini`; `wiring` strings from `release/boards/<chip>/board.json`. Placeholder pages for every slug/locale.
- [ ] **Step 4:** `cd site && npm run build:sample && npm test` → PASS. Also `npm run dev` starts without error (stop it after checking).
- [ ] **Step 5: Commit** (if the controller allows): `site: scaffold Starlight project`.

### Task 2: Head, footer and language picker overrides

**Files:**
- Create: `site/src/components/Head.astro`, `site/src/components/Footer.astro`, `site/src/components/LanguageSelect.astro` (Starlight component overrides, registered in `astro.config.mjs` `components`), `site/tests/head.test.mjs`
- Modify: `site/src/content/i18n/{vi,en,th}.json` (`siglink.footer`, OG alt text if kept there)

**Interfaces:**
- Consumes: Task 1 helpers, i18n schema.
- Produces: every page carries og/twitter/canonical/hreflang tags; language picker navigates to `<same page in lang x>?lang=x`.

- [ ] **Step 1: Write the failing test** `site/tests/head.test.mjs`
```js
const L = { '': ['vi', 'vi_VN'], 'en': ['en', 'en_US'], 'th': ['th', 'th_TH'] };
for (const [p, [lang, loc]] of Object.entries(L)) for (const slug of ['', 'guide/wiring']) {
  const path = [p, slug].filter(Boolean).join('/');
  test(`meta ${path || '/'}`, () => {
    const h = html(path);
    const url = 'https://siglink.pages.dev/' + (path ? path + '/' : '');
    assert.match(h, new RegExp(`<meta property="og:image" content="https://siglink.pages.dev/og/og-${lang}.png"`));
    assert.match(h, /<meta property="og:image:width" content="1200"/);
    assert.match(h, /<meta property="og:image:height" content="630"/);
    assert.match(h, /<meta property="og:image:alt" content="[^"]+"/);
    assert.match(h, new RegExp(`<meta property="og:locale" content="${loc}"`));
    assert.match(h, /<meta name="twitter:card" content="summary_large_image"/);
    assert.match(h, new RegExp(`<link rel="canonical" href="${url}"`));
    assert.match(h, /hreflang="x-default" href="https:\/\/siglink.pages.dev\//);
    for (const x of ['vi', 'en', 'th']) assert.match(h, new RegExp(`hreflang="${x}"`));
    assert.match(h, /PolyForm Noncommercial/);
    const other = lang === 'en' ? 'vi' : 'en';   // the current language is not a link
    assert.match(h, new RegExp(`href="[^"]*\\?lang=${other}"`));
  });
}
```
(Attribute order in the regexes may be loosened by the implementer if Starlight emits attributes in another order; the set of tags and values is the requirement.)
- [ ] **Step 2:** `npm run build:sample && npm test` → FAIL.
- [ ] **Step 3: Implement.** Head override renders Starlight's default Head then adds the missing tags (only those Starlight does not already emit — no duplicates). x-default → the vi URL of the same page. Footer override keeps Starlight's default footer parts (pagination, edit link off) and adds `siglink.footer` (HTML allowed: the GitHub link). LanguageSelect: links (not a `<select>` relying on JS) to the same page in each locale with `?lang=<x>`, current language not a link — same behaviour as today's `lang_switch`.
- [ ] **Step 4:** `npm run build:sample && npm test` → PASS.
- [ ] **Step 5: Commit:** `site: link-preview tags, license footer, language links`.

### Task 3: Landing pages and download component

**Files:**
- Create: `site/src/components/Download.astro`, `site/src/components/BoardCards.astro`, `site/tests/landing.test.mjs`
- Modify: `site/src/content/docs/index.mdx`, `site/src/content/docs/en/index.mdx`, `site/src/content/docs/th/index.mdx` (`template: splash`, title = `T[lang]['title']` with rel, description = `DESC[lang]['']`, lead = `T[lang]['lead']`, one card per board linking to `guide/prepare/?board=<chip>` and showing `<Download chip=...>`); i18n `siglink.download.*`

**Interfaces:**
- Consumes: `getRelease()` (Task 1).
- Produces: `<Download chip="esp32c3" />` usable in any MDX page: button with zip URL, size `(<x.x> MB)` (same `mb()` rounding as `build_site.py`), SHA-256, plugin/firmware versions.

- [ ] **Step 1: Write the failing test**
```js
test('landing download buttons (sample = v0.4.0)', () => {
  for (const p of ['', 'en', 'th']) {
    const h = html(p);
    assert.match(h, /href="https:\/\/github.com\/BeeDSP\/SigLink\/releases\/download\/v0.4.0\/SigLink-0.4.0-esp32c3.zip"/);
    assert.match(h, /href="https:\/\/github.com\/BeeDSP\/SigLink\/releases\/download\/v0.4.0\/SigLink-0.4.0-esp32s2.zip"/);
    assert.match(h, /7315fc26c12a02010ee5a5653b396748ebd3b3b1427563dbfd7a705a7c330746/);
    assert.match(h, /754674b41a36cd8a9f21d02740c321d5f0d7a0a24e1124bbcb449f23bb2373a0/);
    assert.match(h, /guide\/prepare\/\?board=esp32s2/);
  }
  assert.match(html('en'), /<title>SigLink 0.4.0 – program the ADAU1701 from SigmaStudio over an ESP32/);
});
```
- [ ] **Step 2:** `npm run build:sample && npm test` → FAIL.
- [ ] **Step 3: Implement** per Files. Board card text = the current landing card (`summary` from `release/boards/<chip>/board.json` and its en/th translations).
- [ ] **Step 4:** `npm run build:sample && npm test` → PASS; eyeball `npm run dev` `/`, `/en/`, `/th/` once in light and dark.
- [ ] **Step 5: Commit:** `site: landing pages with download buttons`.

### Task 4: Vietnamese guide content

**Files:**
- Modify: `site/src/content/docs/start/requirements.mdx`, `site/src/content/docs/guide/{prepare,wiring,install,sigmastudio,reset-restore,troubleshooting,uninstall}.mdx`
- Create: `site/src/components/BoardTabs.astro` (wraps Starlight `<Tabs syncKey="board">` with ESP32-C3 / ESP32-S2 items, if a wrapper helps), `site/src/scripts/board-from-query.ts` (applies `?board=esp32c3|esp32s2` to the synced tabs on load), `site/tests/content-vi.test.mjs`

**Section → page map** (section ids from `release/package/index.html`): `need` → start/requirements; `esp32` (step 1, board section + download) and `sigmastudio` (2) → guide/prepare; `wiring` (3), `power` (4) → guide/wiring; `install` (5) → guide/install; `hwconfig` (6), `backup` (7), `schematic` (8), `download` (9), `write` (10) → guide/sigmastudio; `buttons` → guide/reset-restore; `trouble` → guide/troubleshooting; `uninstall` → guide/uninstall. Keep the step numbers in headings. Per-board fragments go into board tabs where they are used: `board-section` (prepare, with `<Download>`), `wiring` (wiring), `console-fw`, `install-notes` (install), `channel-note` (sigmastudio), `trouble-flash` (troubleshooting). Callout boxes (`.tip`, `.warn`, `.badge imp`) → Starlight `<Aside>` / `<Badge>`. Screenshots → `/guide/*.png` with the same alt text.

- [ ] **Step 1: Write the failing test** `content-vi.test.mjs`: for each page, assert the vi heading texts of its sections appear (copy the `<h2>` texts from `release/package/index.html`, numbers included, e.g. `Nối dây`, `Backup EEPROM`, `Link Compile Download`, `Sự cố thường gặp`, `Gỡ cài đặt`); assert `guide/wiring` contains both `GPIO5` (C3) and `GPIO35` (S2); assert `guide/prepare` contains both zip URLs; assert every `<img src>` on guide pages exists in `dist`.
- [ ] **Step 2:** `npm run build:sample && npm test` → FAIL.
- [ ] **Step 3: Implement** per the map. The `?board=` script must not break the page without JS (default tab = ESP32-C3).
- [ ] **Step 4:** `npm run build:sample && npm test` → PASS; in `npm run dev`, `/guide/prepare/?board=esp32s2` shows the S2 tab and the choice persists on `/guide/wiring/`.
- [ ] **Step 5: Commit:** `site: Vietnamese guide pages`.

### Task 5: English and Thai guide content

**Files:**
- Modify: `site/src/content/docs/{en,th}/start/requirements.mdx`, `site/src/content/docs/{en,th}/guide/*.mdx`
- Create: `site/tests/content-i18n.test.mjs`

**Interfaces:** Consumes Task 4's page split, components and tab labels (tab labels identical in every locale so the sync key matches: `ESP32-C3`, `ESP32-S2`).

- [ ] **Step 1: Write the failing test**: same structure as Task 4's test, with headings copied from `release/i18n/en/index.html` and `release/i18n/th/index.html`; plus: no page under `en/` or `th/` contains Starlight's "untranslated" notice (fallback marker) for these slugs.
- [ ] **Step 2:** `npm run build:sample && npm test` → FAIL.
- [ ] **Step 3: Implement**: translate structure 1:1 from Task 4, wording from the en/th templates and `release/boards/<chip>/{en,th}/` fragments. Thai keeps the note that the program and installer are in English (current `T['th']['extract']` meaning) where the install steps are.
- [ ] **Step 4:** `npm run build:sample && npm test` → PASS.
- [ ] **Step 5: Commit:** `site: English and Thai guide pages`.

### Task 6: Wine wiki page and translation check

**Files:**
- Modify: `site/src/content/docs/wiki/wine.mdx`, `site/src/content/docs/{en,th}/wiki/wine.mdx`
- Create: `site/scripts/check-i18n.mjs`, `site/tests/wiki.test.mjs`

**Interfaces:** `npm run check-i18n` → prints `missing <locale>: <slug>` for each root page lacking an en or th file, exits 0.

- [ ] **Step 1: Write the failing test**: `wiki/wine` exists in 3 locales, starts with a caution aside (vi "chưa được test trên phần cứng", en "untested on hardware", th equivalent), mentions `dotnet472`, `gdiplus`, `cu.usbmodem`, `HKLM\Software\Wine\Ports`, `addins.xml`; does NOT mention `dotnet build` or `SigmaStudioDir`. `check-i18n` run on a temp copy with one en file removed prints that slug.
- [ ] **Step 2:** `npm run build:sample && npm test` → FAIL.
- [ ] **Step 3: Implement** from `docs/04-wine.md` §1 (what the plugin does, user view), §3 (requirements, macOS notes), §4 (install), §5 (what to check / report). Not §2 (build). Link to `docs/04-wine.md` on GitHub for developers.
- [ ] **Step 4:** `npm run build:sample && npm test` → PASS.
- [ ] **Step 5: Commit:** `site: Wine wiki page, translation check`.

### Task 7: Generalized language middleware

**Files:**
- Move (git mv): `release/functions/_middleware.js` → `site/functions/_middleware.js`, then modify
- Create: `site/tests/middleware.test.mjs`

**Interfaces:** `onRequest(context)` unchanged signature (Cloudflare Pages Functions). Export `pageOf(path)` and `urlFor(lang, page, search)` for tests.

- [ ] **Step 1: Write the failing test** (Node 24 global `Request`/`Response`; `context = { request, next: async () => new Response('ok') }`):
```js
const ff = 'Mozilla/5.0 Firefox/130';
const go = (path, h = {}) => onRequest({ request: new Request('https://siglink.pages.dev' + path, { headers: { 'User-Agent': ff, ...h } }), next: async () => new Response('ok') });
test('page routes', async () => {
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'en-US,en' })).headers.get('Location'), '/en/guide/wiring/');
  assert.equal((await go('/guide/wiring/', { 'Accept-Language': 'vi,en' })).status, 200);
  assert.equal((await go('/en/', { Cookie: 'siglink_lang=vi' })).headers.get('Location'), '/');
  const r = await go('/?lang=th');
  assert.equal(r.headers.get('Location'), '/th/');
  assert.match(r.headers.get('Set-Cookie'), /siglink_lang=th/);
  assert.equal((await go('/guide/prepare/?board=esp32s2&lang=en')).headers.get('Location'), '/en/guide/prepare/?board=esp32s2');
  assert.equal((await go('/en/guide/prepare/?board=esp32s2', { Cookie: 'siglink_lang=th' })).headers.get('Location'), '/th/guide/prepare/?board=esp32s2');
});
test('bots never redirected by language', async () => {
  const r = await go('/', { 'User-Agent': 'facebookexternalhit/1.1', 'Accept-Language': 'en-US' });
  assert.equal(r.status, 200);
});
test('legacy guide URLs', async () => {
  for (const [from, to] of [['/esp32c3', '/guide/prepare/?board=esp32c3'], ['/esp32s2.html', '/guide/prepare/?board=esp32s2'],
                            ['/en/esp32c3', '/en/guide/prepare/?board=esp32c3'], ['/th/esp32s2.html', '/th/guide/prepare/?board=esp32s2']]) {
    const r = await go(from, { Cookie: 'siglink_lang=en' });
    assert.equal(r.status, 301, from);
    assert.equal(r.headers.get('Location'), to, from);
  }
});
test('static files pass through', async () => {
  for (const p of ['/_astro/x.css', '/pagefind/pagefind.js', '/og/og-vi.png', '/guide/hw-wired.png', '/favicon.ico',
                   '/download/SigLink-0.4.0-esp32c3.zip', '/404'])
    assert.equal((await go(p, { Cookie: 'siglink_lang=en', 'Accept-Language': 'en' })).status, 200, p);
});
test('index.html forms map to the page', () => {
  assert.deepEqual(pageOf('/en/index.html'), { lang: 'en', page: '' });
  assert.deepEqual(pageOf('/guide/wiring'), { lang: 'vi', page: 'guide/wiring' });
});
```
- [ ] **Step 2:** `npm test` → FAIL.
- [ ] **Step 3: Implement**: page route = GET/HEAD, path not under `/_astro/`, `/pagefind/`, `/og/`, `/download/`, not `/404`, and no file extension other than `.html`. `page` = path without lang prefix, without `.html`/`index`, without leading/trailing slashes; `urlFor` adds a trailing slash for non-empty pages and keeps the query minus `lang`. Legacy: page `esp32c3`/`esp32s2` → 301 to `urlFor(<lang of path>, 'guide/prepare', '?board=<chip>')` before any language logic. Language redirects stay 302 with `Cache-Control: private, no-store` and `Vary`. Update the header comment (deploy from `site/`).
- [ ] **Step 4:** `npm test` → PASS.
- [ ] **Step 5: Commit:** `site: language middleware for every page, legacy guide redirects`.

### Task 8: build_site.py, package and docs

**Files:**
- Modify: `release/build_site.py`, `release/package/README.txt`, `release/package/tools/siglink-setup.ps1` (line ~490 message), `README.md` (site section), `release/boards/<chip>/board.json` (drop `summary`, now in the site)
- Delete (git rm): `release/package/index.html`, `release/i18n/`, `release/boards/<chip>/*.html`, `release/boards/<chip>/{en,th}/`

**Interfaces:** Consumes the `Release` JSON shape (Task 1) — `build_site.py` writes exactly that to `site/src/data/release.json`.

- [ ] **Step 1: Implement** in `build_site.py`: remove HTML generation (`T`, `DESC`, `OG_*`, `LANG*`, `TEMPLATE`, `OFFLINE_NAME`, `WEB_DIR`, `UP`, `github_link`, `nav_top`, `lang_switch`, `board_fragments`, `download_block`, `landing`, `social_meta`, `web_page`, `page_url`, `FAVICON`, `fill` fragments part as needed) and the offline guide; zips no longer contain `index*.html` or `guide/`. After the zips: write `site/src/data/release.json`, run `npm ci` (when `site/node_modules` is missing) and `npm run build` in `site/` (fail the script on error), write `site/dist/_redirects` with the same `/download/*` lines as today. New flag `--skip-site` (packages only). Update the docstring and final deploy hint to `cd site && npx wrangler pages deploy dist --project-name siglink --branch main`. README.txt: replace the `index.en.html` / `index.html` lines and "full illustrated steps" with `https://siglink.pages.dev/en/` (and `/` for Vietnamese). setup.ps1: `'Done. Next: follow the guide from "Add ADAU1701 and SigLink": https://siglink.pages.dev/en/guide/sigmastudio/'`. README.md: site section describes `site/`, the content folders, adding a page, deploy.
- [ ] **Step 2: Verify end to end:**
```
gh release download v0.4.0 --repo BeeDSP/SigLink -D <scratch>/v040
python3 release/build_site.py --plugin-dll plugin/SigLink/bin/Release/SigLink.dll --skip-fw-build --packages-from <scratch>/v040
```
Expected: exits 0; `sha256sum dist/release-assets/*.zip` equals `<scratch>/v040/*.zip`; `site/dist/_redirects` has the 3 `/download/` lines; `cd site && npm test` PASS against this build (real release.json, same values as the sample); `unzip -l` of a freshly built zip (run once without `--packages-from` into a scratch copy, or inspect `dist/SigLink-0.4.0-esp32c3/`) shows no `index.html`, `index.en.html`, `guide/`.
- [ ] **Step 3:** `grep -rn "index.en.html\|release/i18n\|release/functions" --include=* . | grep -v node_modules | grep -v docs/superpowers` → no hits.
- [ ] **Step 4: Commit:** `release: build the site with Starlight, drop the offline guide`.

## Execution notes

- Git: the working tree on branch `esp32s2` has uncommitted work from earlier sessions (Thai site, Wine plugin change) that this plan builds on. The owner decides how that is committed and whether this plan runs on a new branch; implementers do not commit unless the controller says so.
- Deploying to Cloudflare and pushing to GitHub/gitea are not part of this plan; they need the owner's go-ahead.
