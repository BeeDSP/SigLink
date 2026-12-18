import { existsSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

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

const read = (name: string): Release =>
  JSON.parse(readFileSync(fileURLToPath(new URL(name, import.meta.url)), 'utf8'));

/** release.json if present; sample data only in `astro dev` or with SIGLINK_RELEASE_SAMPLE=1. */
export function getRelease(): Release {
  if (existsSync(fileURLToPath(new URL('./release.json', import.meta.url)))) return read('./release.json');
  if (import.meta.env.DEV || process.env.SIGLINK_RELEASE_SAMPLE === '1') return read('./release.sample.json');
  throw new Error('site/src/data/release.json is missing (run release/build_site.py); set SIGLINK_RELEASE_SAMPLE=1 for sample data');
}
