import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';

const BADGE_FILL_AS_TEXT = /(^|[;{\s])color\s*:\s*var\(--fd-state-failed\)/m;

function stylesheetsUnder(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      return stylesheetsUnder(path);
    }
    return /\.(scss|css)$/.test(entry.name) ? [path] : [];
  });
}

describe('error text colour', () => {
  it('never uses the badge fill --fd-state-failed as a text colour', () => {
    const offenders = stylesheetsUnder(resolve(process.cwd(), 'src')).flatMap((file) =>
      readFileSync(file, 'utf-8')
        .split('\n')
        .map((line, index) => ({ line, index }))
        .filter(({ line }) => BADGE_FILL_AS_TEXT.test(line))
        .map(({ index }) => `${file}:${index + 1}`),
    );

    expect(offenders).toEqual([]);
  });
});
