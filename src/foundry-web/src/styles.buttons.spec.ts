import { readdirSync, readFileSync } from 'node:fs';
import { join, relative, resolve } from 'node:path';

// Hand-written button styles drifted into dozens of looks. A rule that makes something look
// clickable (cursor: pointer) and paints its own border or background must take its look from the
// action-button mixins; anything else is a control outside the button set and is listed below.
const appDir = resolve(process.cwd(), 'src/app');

interface Exception {
  readonly file: string;
  readonly selector: string;
  readonly reason: string;
}

interface Violation {
  readonly file: string;
  readonly selector: string;
}

const exceptions: readonly Exception[] = [
  { file: 'features/board/board-band/board-band.scss', selector: '.board-band__disclosure', reason: 'disclosure button' },
  { file: 'features/board/board-row/board-row.scss', selector: '.board-row__title', reason: 'a title link stretched over the row, so the whole row is the button' },
  { file: 'features/issue-page/pane-clarifications/pane-clarifications.scss', selector: '.pane-clarifications__more', reason: 'text-link disclosure that expands truncated text' },
  { file: 'features/issue-page/timeline/issue-timeline.scss', selector: '.timeline__round-head', reason: 'disclosure button' },
  { file: 'features/issue-page/timeline/timeline-run.scss', selector: '.timeline-run__head', reason: 'disclosure button' },
  { file: 'features/settings/worker-roles/_worker-roles.scss', selector: '@mixin role-disclosure > summary', reason: 'disclosure summary' },
  { file: 'features/settings/worker-roles/prompt-assembly.scss', selector: '.prompt-assembly &__toggle-all', reason: 'expands or collapses every disclosure in the list' },
  { file: 'features/suggestions/suggestion-list/suggestion-list.scss', selector: '.suggestion-row', reason: 'a card that is itself a button' },
  { file: 'features/suggestions/suggestions-page/suggestions-page.scss', selector: '.suggestions-page__view-button', reason: 'toggle group option' },
  { file: 'features/suggestions/suggestions-page/suggestions-page.scss', selector: '.suggestions-page__run-chip-remove', reason: 'removable chip' },
  { file: 'features/suggestions/transcript-link/transcript-link.scss', selector: '.transcript-link', reason: 'link-styled button inside running text' },
  { file: 'shared/components/account-chip/account-chip.scss', selector: '.account-chip', reason: 'chip that links to the account' },
  { file: 'shared/components/forge-overlay/forge-overlay.scss', selector: '.forge-overlay__retry-btn', reason: 'full-screen build overlay' },
  { file: 'shared/components/log-view/log-view.scss', selector: '.log-view &__toggle', reason: 'disclosure button' },
  { file: 'shared/components/toast-host/toast-host.scss', selector: '.toast', reason: 'a toast that is itself a button' },
  { file: 'shared/components/toast-host/toast-host.scss', selector: '.toast__dismiss', reason: 'dismiss control flush with the toast edge' },
  { file: 'shared/components/usage-widget/usage-widget.scss', selector: '.usage-widget__trigger', reason: 'popover trigger' },
  { file: 'features/issue-page/pane-status/pane-lifecycle/pane-lifecycle.scss', selector: '.pane-lifecycle__toggle', reason: 'disclosure button' },
  { file: 'features/settings/accounts/account-list/account-list.scss', selector: '.account-list &__more-btn', reason: 'link-styled disclosure that expands a list inline' },
];

interface Block {
  readonly selector: string;
  readonly statements: string[];
  readonly parent: Block | null;
}

const isPointerCursor = (statement: string): boolean => /^cursor\s*:\s*pointer$/.test(statement);
const paintsItself = (statement: string): boolean => /^(border|background)[\w-]*\s*:/.test(statement);
const usesActionButton = (statement: string): boolean => /^@include\s+action-button(\s*\(.*\))?$/.test(statement);

const parseBlocks = (scss: string): Block[] => {
  const text = scss
    .replace(/\/\*[\s\S]*?\*\//g, '')
    // A `//` after a colon is a URL scheme, as in url(https://…), not a comment.
    .replace(/(^|[^:])\/\/.*$/gm, '$1')
    .replace(/#\{[^}]*\}/g, '');
  const blocks: Block[] = [];
  let current: Block = { selector: '', statements: [], parent: null };
  let buffer = '';
  const flush = (): void => {
    const statement = buffer.replace(/\s+/g, ' ').trim();
    if (statement !== '') {
      current.statements.push(statement);
    }
    buffer = '';
  };

  for (const char of text) {
    if (char === '{') {
      const block: Block = { selector: buffer.replace(/\s+/g, ' ').trim(), statements: [], parent: current };
      buffer = '';
      blocks.push(block);
      current = block;
    } else if (char === ';') {
      flush();
    } else if (char === '}') {
      flush();
      current = current.parent ?? current;
    } else {
      buffer += char;
    }
  }
  return blocks;
};

const selectorChain = (block: Block): string => {
  const parts: string[] = [];
  for (let b: Block | null = block; b !== null && b.selector !== ''; b = b.parent) {
    parts.unshift(b.selector);
  }
  return parts.join(' ');
};

const includesActionButton = (block: Block): boolean => {
  for (let b: Block | null = block; b !== null; b = b.parent) {
    if (b.statements.some(usesActionButton)) {
      return true;
    }
  }
  return false;
};

export const findViolations = (file: string, scss: string): Violation[] =>
  parseBlocks(scss)
    .filter(
      (block) =>
        block.statements.some(isPointerCursor) &&
        block.statements.some(paintsItself) &&
        !includesActionButton(block),
    )
    .map((block) => ({ file, selector: selectorChain(block) }));

const isException = (violation: Violation): boolean =>
  exceptions.some((e) => e.file === violation.file && e.selector === violation.selector);

const stylesheets: string[] = readdirSync(appDir, { recursive: true, encoding: 'utf8' })
  .filter((path) => path.endsWith('.scss'))
  .map((path) => join(appDir, path));

describe('component stylesheets', () => {
  it('finds the stylesheets to check', () => {
    expect(stylesheets.length).toBeGreaterThan(20);
  });

  it('catches a clickable rule with its own border that does not include action-button', () => {
    // Arrange
    const scss = `.card { &__go { cursor: pointer; border: 1px solid red; } &__ok { @include action-button; cursor: pointer; border: 0; } }`;

    // Act
    const violations = findViolations('card.scss', scss);

    // Assert
    expect(violations).toEqual([{ file: 'card.scss', selector: '.card &__go' }]);
  });

  it('catches a clickable rule whose previous declaration ends in a trailing comment', () => {
    // Arrange
    const scss = `.card {\n  &__go {\n    border: 1px solid red; // the card edge\n    cursor: pointer;\n    background: url('https://example.test/a.png');\n  }\n}`;

    // Act
    const violations = findViolations('card.scss', scss);

    // Assert
    expect(violations).toEqual([{ file: 'card.scss', selector: '.card &__go' }]);
  });

  it('accepts a rule inside a block that includes action-button', () => {
    // Arrange
    const scss = `.btn { @include action-button(nowrap); &:hover { cursor: pointer; background: red; } }`;

    // Act
    const violations = findViolations('btn.scss', scss);

    // Assert
    expect(violations).toEqual([]);
  });

  it('has a reason for every exception', () => {
    expect(exceptions.every((e) => e.reason.trim() !== '')).toBe(true);
  });

  it('has no hand-written button styles outside the exceptions', () => {
    // Act
    const violations = stylesheets
      .flatMap((path) => findViolations(relative(appDir, path).replaceAll('\\', '/'), readFileSync(path, 'utf8')))
      .filter((violation) => !isException(violation));

    // Assert
    expect(violations.map((v) => `${v.file}: ${v.selector}`)).toEqual([]);
  });
});
