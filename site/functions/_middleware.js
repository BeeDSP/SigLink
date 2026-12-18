// Cloudflare Pages Functions middleware: language of the SigLink site.
//   Vietnamese pages: /, /guide/wiring/, ...   English: /en/, /en/guide/wiring/, ...   Thai: /th/, ...
//   The page set is every page of the Starlight build; no list to maintain.
// - ?lang=vi|en|th (the language links on every page): remember the choice in a cookie, go to
//   that language's version of the page.
// - A Vietnamese page without a remembered choice: the browser goes to the page in the language
//   it prefers most (Accept-Language), English if it lists none of ours. Not for bots (link
//   previews, search engines). English and Thai pages are never switched automatically (someone
//   sent that link on purpose), only by the cookie.
// - Old single-page guides /esp32c3, /esp32s2 (also .html, /en/, /th/) -> 301 to the prepare
//   guide with that board selected.
// Downloads, images, assets, /404 and anything else with a file extension pass through untouched.
// Deployed from site/: `cd site && npx wrangler pages deploy dist ...` (functions/ next to dist/).

const LEGACY = ['esp32c3', 'esp32s2'];              // old per-board guide pages
const DEFAULT = 'vi';                               // at the site root, the others under /<lang>/
const LANGS = ['vi', 'en', 'th'];
const COOKIE = 'siglink_lang';
// Link-preview and search bots get the page of the URL as is (a shared Vietnamese link must
// preview in Vietnamese even though Facebook's / X's crawlers send English Accept-Language).
const BOTS = /bot|crawl|spider|slurp|facebookexternalhit|facebot|twitterbot|linkedinbot|slackbot|discordbot|telegrambot|whatsapp|zalo|skypeuripreview|embedly|preview/i;

const STATIC_DIRS = /^\/(_astro|pagefind|og|download)(\/|$)/;

export function pageOf(path) {
  // -> { lang, page } for a page URL, null for static files
  if (STATIC_DIRS.test(path) || /^\/404(\.html)?$/.test(path)) return null;
  const last = path.split('/').pop();
  if (last.includes('.') && !last.endsWith('.html')) return null;
  let lang = DEFAULT;
  let p = path;
  const m = p.match(/^\/([a-z]+)(?=\/|$)/);
  if (m && m[1] !== DEFAULT && LANGS.includes(m[1])) {
    lang = m[1];
    p = p.slice(m[0].length);
  }
  p = p.replace(/\.html$/, '').replace(/^\/+|\/+$/g, '').replace(/(^|\/)index$/, '');
  return { lang, page: p };
}

export function urlFor(lang, page, search = '') {
  return (lang === DEFAULT ? '/' : `/${lang}/`) + (page ? page + '/' : '') + search;
}

// Query string without ?lang=, other parameters in their original order.
function keepQuery(url) {
  const kept = url.search.slice(1).split('&').filter((x) => x && !/^lang(=|$)/.test(x));
  return kept.length ? '?' + kept.join('&') : '';
}

// The site language the browser prefers most (Accept-Language); English if it lists none of ours.
function preferredLang(header) {
  if (!header) return DEFAULT;                      // no header (bots, curl): keep the default
  let best = 'en';
  let bestScore = 0;
  header.split(',').forEach((part, i) => {
    const [tag, ...params] = part.trim().toLowerCase().split(';');
    const lang = tag.split('-')[0];
    if (!LANGS.includes(lang)) return;
    let q = 1;
    for (const prm of params) {
      const m = prm.trim().match(/^q=([0-9.]+)$/);
      if (m) q = parseFloat(m[1]);
    }
    const score = q - i * 1e-4;                     // ties: earlier wins
    if (q > 0 && score > bestScore) {
      best = lang;
      bestScore = score;
    }
  });
  return best;
}

function getCookie(request, name) {
  const c = request.headers.get('Cookie') || '';
  const m = c.match(new RegExp('(?:^|;\\s*)' + name + '=([a-z]+)'));
  return m && LANGS.includes(m[1]) ? m[1] : null;
}

function redirect(location, cookie) {
  const h = new Headers({ Location: location, 'Cache-Control': 'private, no-store', Vary: 'Accept-Language, Cookie' });
  if (cookie) h.append('Set-Cookie', `${COOKIE}=${cookie}; Path=/; Max-Age=31536000; SameSite=Lax; Secure`);
  return new Response(null, { status: 302, headers: h });
}

export async function onRequest(context) {
  const { request } = context;
  if (request.method !== 'GET' && request.method !== 'HEAD') return context.next();
  const url = new URL(request.url);
  const at = pageOf(url.pathname);
  if (!at) return context.next();

  if (LEGACY.includes(at.page)) {
    return new Response(null, { status: 301, headers: { Location: urlFor(at.lang, 'guide/prepare', `?board=${at.page}`) } });
  }

  const q = keepQuery(url);
  const asked = url.searchParams.get('lang');
  if (LANGS.includes(asked)) {
    return redirect(urlFor(asked, at.page, q), asked);
  }

  const chosen = getCookie(request, COOKIE);
  if (chosen && chosen !== at.lang) return redirect(urlFor(chosen, at.page, q));
  const bot = BOTS.test(request.headers.get('User-Agent') || '');
  if (!chosen && !bot && at.lang === DEFAULT) {
    const want = preferredLang(request.headers.get('Accept-Language'));
    if (want !== DEFAULT) return redirect(urlFor(want, at.page, q));
  }

  const res = await context.next();
  const out = new Response(res.body, res);
  out.headers.append('Vary', 'Accept-Language, Cookie');
  return out;
}
