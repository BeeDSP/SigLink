import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';

export default defineConfig({
  site: 'https://siglink.pages.dev',
  integrations: [
    starlight({
      title: 'SigLink',
      favicon: '/favicon.ico',
      defaultLocale: 'root',
      locales: {
        root: { label: 'Tiếng Việt', lang: 'vi' },
        en: { label: 'English', lang: 'en' },
        th: { label: 'ไทย', lang: 'th' },
      },
      social: [{ icon: 'github', label: 'GitHub', href: 'https://github.com/BeeDSP/SigLink' }],
      components: {
        Head: './src/components/Head.astro',
        Footer: './src/components/Footer.astro',
        LanguageSelect: './src/components/LanguageSelect.astro',
      },
      routeMiddleware: './src/routeData.ts',
      customCss: ['./src/styles/siglink.css'],
      sidebar: [
        {
          label: 'Bắt đầu',
          translations: { en: 'Get started', th: 'เริ่มต้น' },
          items: [{ slug: 'start/requirements' }],
        },
        {
          label: 'Hướng dẫn',
          translations: { en: 'Guide', th: 'คู่มือ' },
          items: [
            { slug: 'guide/prepare' },
            { slug: 'guide/wiring' },
            { slug: 'guide/install' },
            { slug: 'guide/sigmastudio' },
            { slug: 'guide/reset-restore' },
            { slug: 'guide/troubleshooting' },
            { slug: 'guide/uninstall' },
          ],
        },
        {
          label: 'Wiki',
          items: [{ autogenerate: { directory: 'wiki' } }],
        },
      ],
    }),
  ],
});
