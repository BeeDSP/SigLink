// Cloudflare Pages Functions middleware: language of the SigLink site.
//   Vietnamese pages: /, /esp32c3, /esp32s2   English pages: /en/, /en/esp32c3, /en/esp32s2
// - ?lang=vi|en (the language links on every page): remember the choice in a cookie, go to
//   that language's version of the page.
// - A Vietnamese page without a remembered choice: browsers that do not prefer Vietnamese
//   (Accept-Language) go to the English page. Not for bots (link previews, search engines). English pages are never switched automatically
//   (someone sent that link on purpose), only by the cookie.
// Downloads, images and anything else pass through untouched.
// build_site.py copies this file to dist/functions/; deploy from dist/ (see README).

const PAGES = ['', 'esp32c3', 'esp32s2'];          // page names, '' = the board picker
const COOKIE = 'siglink_lang';
// Link-preview and search bots get the page of the URL as is (a shared Vietnamese link must
// preview in Vietnamese even though Facebook's / X's crawlers send English Accept-Language).
const BOTS = /bot|crawl|spider|slurp|facebookexternalhit|facebot|twitterbot|linkedinbot|slackbot|discordbot|telegrambot|whatsapp|zalo|skypeuripreview|embedly|preview/i;

function pageOf(path) {
  // -> { lang, page } for a guide/landing URL, null otherwise
  let lang = 'vi';
  let p = path;
  if (p === '/en' || p.startsWith('/en/')) {
    lang = 'en';
    p = p.slice(3);
  }
  p = p.replace(/^\/+/, '').replace(/(\.html)?$/, '');
  if (p === 'index') p = '';
  return PAGES.includes(p) ? { lang, page: p } : null;
}

function urlFor(lang, page) {
  return (lang === 'en' ? '/en/' : '/') + page;
}

// Does the browser prefer Vietnamese over English (or have no preference)?
function prefersVietnamese(header) {
  if (!header) return true;                         // no header (bots, curl): keep the default
  let best = { vi: -1, en: -1, other: -1 };
  header.split(',').forEach((part, i) => {
    const [tag, ...params] = part.trim().toLowerCase().split(';');
    if (!tag) return;
    let q = 1;
    for (const prm of params) {
      const m = prm.trim().match(/^q=([0-9.]+)$/);
      if (m) q = parseFloat(m[1]);
    }
    const score = q - i * 1e-4;                     // ties: earlier wins
    const key = tag.split('-')[0] === 'vi' ? 'vi' : (tag.split('-')[0] === 'en' ? 'en' : 'other');
    if (q > 0 && score > best[key]) best[key] = score;
  });
  if (best.vi < 0) return false;
  return best.vi >= Math.max(best.en, best.other);
}

function getCookie(request, name) {
  const c = request.headers.get('Cookie') || '';
  const m = c.match(new RegExp('(?:^|;\\s*)' + name + '=(vi|en)'));
  return m ? m[1] : null;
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
  if (asked === 'vi' || asked === 'en') {
    return redirect(urlFor(asked, at.page), asked);
  }

  const chosen = getCookie(request, COOKIE);
  if (chosen && chosen !== at.lang) return redirect(urlFor(chosen, at.page));
  const bot = BOTS.test(request.headers.get('User-Agent') || '');
  if (!chosen && !bot && at.lang === 'vi' && !prefersVietnamese(request.headers.get('Accept-Language'))) {
    return redirect(urlFor('en', at.page));
  }

  const res = await context.next();
  const out = new Response(res.body, res);
  out.headers.append('Vary', 'Accept-Language, Cookie');
  return out;
}
