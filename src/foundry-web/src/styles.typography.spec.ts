import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

// Capitals at small sizes are slow to read, so headings and labels use sentence case. Capitals
// stay on badges and monograms, listed below with the reason.
const srcDir = resolve(process.cwd(), 'src');

interface Allowed {
  readonly file: string;
  readonly reason: string;
}

const allowed: readonly Allowed[] = [
  { file: 'styles/_badge.scss', reason: 'badges' },
  { file: 'app/features/issue-page/pane-status/pane-status.scss', reason: "a check's conclusion" },
  { file: 'app/features/setup/setup-account-step/setup-account-step.scss', reason: 'provider badge' },
  { file: 'app/features/setup/setup-repos-step/setup-repos-step.scss', reason: 'provider badge' },
  { file: 'app/features/settings/accounts/account-form/account-form.scss', reason: 'provider and private badges' },
  { file: 'app/shared/components/account-chip/account-chip.scss', reason: 'monogram' },
  // Allowed only while the hidden History heading still has the rule.
  { file: 'app/features/issues/history-page/history-page.scss', reason: 'History heading, hidden by a later change' },
];

const scssFiles = (dir: string): string[] =>
  readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      return scssFiles(path);
    }
    return entry.name.endsWith('.scss') ? [path] : [];
  });

describe('typography', () => {
  it('uses text-transform: uppercase only in the allowed stylesheets', () => {
    const found = scssFiles(srcDir)
      .filter((path) => /text-transform\s*:\s*uppercase/.test(readFileSync(path, 'utf8')))
      .map((path) => relative(srcDir, path).split('\\').join('/'))
      .sort();
    const historyHasRule = found.includes('app/features/issues/history-page/history-page.scss');
    const expected = allowed
      .map((entry) => entry.file)
      .filter((file) => historyHasRule || !file.endsWith('history-page.scss'))
      .sort();

    expect(found).toEqual(expected);
  });
});
