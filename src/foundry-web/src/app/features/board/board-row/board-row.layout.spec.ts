import { provideRouter } from '@angular/router';
import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { page } from 'vitest/browser';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { IssueSummary } from '../../issues/issue.model';
import { LifecycleStep } from '../../issues/lifecycle.model';
import { BoardRowComponent } from './board-row';

const STEPS: readonly LifecycleStep[] = [
  { step: 'detected', actor: 'code', status: 'done', phase: null },
  { step: 'triage', actor: 'claude', status: 'done', phase: null },
  { step: 'implement', actor: 'claude', status: 'current', phase: null },
  { step: 'publish', actor: 'code', status: 'upcoming', phase: null },
];

function issue(id: string, overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
    id,
    issueNumber: 1000,
    title: 'A title long enough to fill the title column of the row '.repeat(3),
    state: 'review',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/1',
    stage: 'review',
    needsAction: false,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    lifecycle: STEPS,
    ...overrides,
  };
}

@Component({
  selector: 'fd-board-row-layout-host',
  imports: [BoardRowComponent, LifecycleBarComponent],
  template: `<div style="padding: 12px">
    <fd-board-row id="needs" [issue]="needs">
      <span rowLead>PR ready</span>
      <fd-lifecycle-bar rowBar [lifecycle]="needs.lifecycle!" />
      <span rowMarker>waiting 2d</span>
      <span rowExplanation>Ready for your review</span>
      <button rowAction type="button" class="action">Open PR</button>
    </fd-board-row>
    <fd-board-row id="plain-needs" [issue]="plain">
      <span rowLead>PR ready</span>
      <fd-lifecycle-bar rowBar [lifecycle]="plain.lifecycle!" />
      <span rowMarker>waiting 2d</span>
    </fd-board-row>
    <fd-board-row id="pipeline" [issue]="pipeline">
      <span rowLead>#3</span>
      <fd-lifecycle-bar rowBar [lifecycle]="pipeline.lifecycle!" />
      <span rowMarker>Queued</span>
    </fd-board-row>
    <fd-board-row id="blocked" [issue]="blocked">
      <span rowLead>implement</span>
      <fd-lifecycle-bar rowBar [lifecycle]="blocked.lifecycle!" />
      <span rowMarker>Waiting on blockers</span>
    </fd-board-row>
    <fd-board-row id="conflict" [issue]="conflict">
      <span rowLead>PR ready</span>
      <fd-lifecycle-bar rowBar [lifecycle]="conflict.lifecycle!" />
      <span rowMarker>waiting 2d</span>
      <span rowExplanation>Ready for your review</span>
      <button rowAction type="button" class="action">Open PR</button>
    </fd-board-row>
  </div>`,
})
class HostComponent {
  readonly needs = issue('needs');
  readonly plain = issue('plain');
  readonly pipeline = issue('pipeline', { state: 'queued' });
  readonly blocked = issue('blocked', { waitsOnBlockers: true });
  readonly conflict = issue('conflict', {
    issueNumber: 123456,
    title: 'An extremely long issue title that keeps going well past any row width '.repeat(6),
    conflictWaitsFor: 654321,
  });
}

function render(): HTMLElement {
  TestBed.configureTestingModule({ providers: [provideRouter([])] });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.detectChanges();
  return fixture.nativeElement as HTMLElement;
}

function left(el: HTMLElement, rowId: string, selector: string): number {
  return el.querySelector<HTMLElement>(`#${rowId} ${selector}`)!.getBoundingClientRect().left;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('board row grid', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each(['.board-row__repo', '.board-row__title', '.board-row__bar', '.board-row__marker'])(
    'puts %s at one x-position in Needs-you, Pipeline and Blocked rows',
    async (selector) => {
      // Arrange
      await page.viewport(1280, 800);

      // Act
      const el = render();

      // Assert
      const lefts = ['needs', 'pipeline', 'blocked'].map((id) => left(el, id, selector));
      expect(lefts.every((x) => Math.abs(x - lefts[0]) <= 1)).toBe(true);
    },
  );

  it('keeps line 1 the same height with or without line 2', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    const titleHeight = (id: string): number =>
      el.querySelector<HTMLElement>(`#${id} .board-row__title`)!.getBoundingClientRect().height;
    const top = (id: string): number =>
      el.querySelector<HTMLElement>(`#${id} .board-row__marker`)!.getBoundingClientRect().top -
      el.querySelector<HTMLElement>(`#${id} .board-row`)!.getBoundingClientRect().top;
    expect(titleHeight('needs')).toBe(titleHeight('plain-needs'));
    expect(top('needs')).toBe(top('plain-needs'));
  });

  it('adds no height to a row without line 2', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    const height = (id: string): number =>
      el.querySelector<HTMLElement>(`#${id} .board-row`)!.getBoundingClientRect().height;
    expect(height('needs')).toBeGreaterThan(height('plain-needs'));
    expect(height('plain-needs')).toBe(height('pipeline'));
  });

  it('puts the explanation under the title and the action under the marker', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    expect(left(el, 'needs', '.board-row__why')).toBeCloseTo(
      left(el, 'needs', '.board-row__title'),
      0,
    );
    const action = el.querySelector<HTMLElement>('#needs .action')!.getBoundingClientRect();
    const marker = el
      .querySelector<HTMLElement>('#needs .board-row__marker')!
      .getBoundingClientRect();
    expect(action.top).toBeGreaterThanOrEqual(marker.bottom);
  });

  it.each([320, 759])('does not overflow at %ipx with line 2', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render();

    // Assert
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
    const row = el.querySelector<HTMLElement>('#needs .board-row')!.getBoundingClientRect();
    const action = el.querySelector<HTMLElement>('#needs .action')!.getBoundingClientRect();
    expect(action.right).toBeLessThanOrEqual(row.right);
  });

  it.each([320, 759, 1280])('keeps the conflict badge inside a row with a very long title at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render();

    // Assert
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
    const row = el.querySelector<HTMLElement>('#conflict .board-row')!.getBoundingClientRect();
    const badge = el.querySelector<HTMLElement>('#conflict .board-row__conflict')!.getBoundingClientRect();
    const why = el.querySelector<HTMLElement>('#conflict .board-row__why')!.getBoundingClientRect();
    expect([
      badge.left >= row.left,
      badge.right <= row.right,
      badge.bottom <= row.bottom,
      badge.top >= why.bottom,
    ]).toEqual([true, true, true, true]);
  });

  it('gives each bar step the full height of line 1, touching its neighbours', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    const steps = Array.from(el.querySelectorAll<HTMLElement>('#plain-needs .bar__step')).map((s) =>
      s.getBoundingClientRect(),
    );
    expect(steps.every((r) => r.height >= 32)).toBe(true);
    expect(steps.slice(1).every((r, i) => Math.abs(r.left - steps[i].right) <= 0.5)).toBe(true);
  });

  it('keeps the drawn first and last segments at the bar link\'s edges', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    const link = el.querySelector<HTMLElement>('#plain-needs .board-row__bar-link')!.getBoundingClientRect();
    const segs = el.querySelectorAll<HTMLElement>('#plain-needs .bar__segment');
    expect(Math.abs(segs[0].getBoundingClientRect().left - link.left)).toBeLessThanOrEqual(0.5);
    expect(
      Math.abs(segs[segs.length - 1].getBoundingClientRect().right - link.right),
    ).toBeLessThanOrEqual(0.5);
  });

  it('keeps the drawn segments 3px apart and 6px or 10px tall', async () => {
    // Arrange
    await page.viewport(1280, 800);

    // Act
    const el = render();

    // Assert
    const segs = Array.from(el.querySelectorAll<HTMLElement>('#plain-needs .bar__segment')).map((s) =>
      s.getBoundingClientRect(),
    );
    expect(segs.slice(1).every((r, i) => Math.abs(r.left - segs[i].right - 3) <= 0.5)).toBe(true);
    expect(segs.map((r) => r.height)).toEqual([6, 6, 10, 6]);
  });
});

describe('board row repository track', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each([
    [1280, 160],
    [1000, 104],
  ])('makes the repository track wide enough at %ipx: %ipx', async (width, expected) => {
    // Arrange
    await page.viewport(width, 800);

    // Act
    const el = render();

    // Assert
    const repo = el.querySelector<HTMLElement>('#pipeline .board-row__repo')!;
    expect(repo.getBoundingClientRect().width).toBeCloseTo(expected, 0);
  });
});
