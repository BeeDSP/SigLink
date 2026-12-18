import { defineRouteMiddleware } from '@astrojs/starlight/route-data';
import { getRelease } from './data/release';

/** Fills "{rel}" in page titles (frontmatter cannot compute it) in the heading, <title> and og:title. */
export const onRequest = defineRouteMiddleware((context) => {
  const route = context.locals.starlightRoute;
  if (!route.entry.data.title.includes('{rel}')) return;
  const fill = (s: string) => s.replaceAll('{rel}', getRelease().release);
  route.entry.data.title = fill(route.entry.data.title);
  for (const h of route.head) {
    if (typeof h.content === 'string') h.content = fill(h.content);
    if (typeof h.attrs?.content === 'string') h.attrs.content = fill(h.attrs.content);
  }
});
