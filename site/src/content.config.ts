import { defineCollection } from 'astro:content';
import { docsLoader, i18nLoader } from '@astrojs/starlight/loaders';
import { docsSchema, i18nSchema } from '@astrojs/starlight/schema';
import { z } from 'astro/zod';

export const collections = {
  docs: defineCollection({ loader: docsLoader(), schema: docsSchema() }),
  i18n: defineCollection({
    loader: i18nLoader(),
    schema: i18nSchema({
      extend: z.object({
        'siglink.footer': z.string().optional(),
        'siglink.download.button': z.string().optional(),
        'siglink.download.size': z.string().optional(),
        'siglink.download.sha256': z.string().optional(),
        'siglink.download.versions': z.string().optional(),
        'siglink.guide': z.string().optional(),
        'siglink.board.esp32c3.summary': z.string().optional(),
        'siglink.board.esp32s2.summary': z.string().optional(),
      }),
    }),
  }),
};
