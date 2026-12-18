// Cloudflare Pages Functions middleware: language of the SigLink site.
//   Vietnamese pages: /, /esp32c3, /esp32s2   English: /en/, /en/esp32c3, ...   Thai: /th/, ...
// - ?lang=vi|en|th (the language links on every page): remember the choice in a cookie, go to
//   that language's version of the page.
// - A Vietnamese page without a remembered choice: the browser goes to the page in the language
//   it prefers most (Accept-Language), English if it lists none of ours. Not for bots (link
//   previews, search engines). English and Thai pages are never switched automatically (someone
//   sent that link on purpose), only by the cookie.
// Downloads, images and anything else pass through untouched.
// build_site.py copies this file to dist/functions/; deploy from dist/ (see README).

const PAGES = ['', 'esp32c3', 'esp32s2'];          // page names, '' = the board picker
const DEFAULT = 'vi';                               // at the site root, the others under /<lang>/
const LANGS = ['vi', 'en', 'th'];
const COOKIE = 'siglink_lang';
// Link-preview and search bots get the page of the URL as is (a shared Vietnamese link must
// preview in Vietnamese even though Facebook's / X's crawlers send English Accept-Language).
const BOTS = /bot|crawl|spider|slurp|facebookexternalhit|facebot|twitterbot|linkedinbot|slackbot|discordbot|telegrambot|whatsapp|zalo|skypeuripreview|embedly|preview/i;

function pageOf(path) {
  // -> { lang, page } for a guide/landing URL, null otherwise
  let lang = DEFAULT;
  let p = path;
  const m = p.match(/^\/([a-z]+)(?=\/|$)/);
  if (m && m[1] !== DEFAULT && LANGS.includes(m[1])) {
    lang = m[1];
    p = p.slice(m[0].length);
  }
  p = p.replace(/^\/+/, '').replace(/(\.html)?$/, '');
  if (p === 'index') p = '';
  return PAGES.includes(p) ? { lang, page: p } : null;
}

function urlFor(lang, page) {
  return (lang === DEFAULT ? '/' : `/${lang}/`) + page;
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
  const url = new URL(request.url);
  const at = pageOf(url.pathname);
  if (!at || (request.method !== 'GET' && request.method !== 'HEAD')) return context.next();

  const asked = url.searchParams.get('lang');
  if (LANGS.includes(asked)) {
    return redirect(urlFor(asked, at.page), asked);
  }

  const chosen = getCookie(request, COOKIE);
  if (chosen && chosen !== at.lang) return redirect(urlFor(chosen, at.page));
  const bot = BOTS.test(request.headers.get('User-Agent') || '');
  if (!chosen && !bot && at.lang === DEFAULT) {
    const want = preferredLang(request.headers.get('Accept-Language'));
    if (want !== DEFAULT) return redirect(urlFor(want, at.page));
  }

  const res = await context.next();
  const out = new Response(res.body, res);
  out.headers.append('Vary', 'Accept-Language, Cookie');
  return out;
}
