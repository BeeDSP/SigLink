import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';

export type Board = {
  chip: 'esp32c3' | 'esp32s2';
  chipName: string;
  board: string;
  wiring: string;
  zipName: string;
  zipUrl: string;
  zipSize: number;
  zipSha256: string;
  pluginVersion: string;
  firmwareVersion: string;
};

export type Release = {
  release: string;
  sigmaStudioVersion: string;
  repo: string;
  boards: Board[];
};

// Bundled code has no stable import.meta.url, so resolve from the site root (astro runs there).
const file = (name: string) => join(process.cwd(), 'src', 'data', name);
const read = (name: string): Release => JSON.parse(readFileSync(file(name), 'utf8'));

/** SIGLINK_RELEASE_SAMPLE=1 forces the sample; else release.json; else the sample in `astro dev` only. */
export function getRelease(): Release {
  if (process.env.SIGLINK_RELEASE_SAMPLE === '1') return read('release.sample.json');
  if (existsSync(file('release.json'))) return read('release.json');
  if (import.meta.env.DEV) return read('release.sample.json');
  throw new Error('site/src/data/release.json is missing (run release/build_site.py); set SIGLINK_RELEASE_SAMPLE=1 for sample data');
}
