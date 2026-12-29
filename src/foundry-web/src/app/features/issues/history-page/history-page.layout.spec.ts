import { Component, input } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { provideLocationMocks } from '@angular/common/testing';
import { provideRouter } from '@angular/router';
import { HistoryPageComponent } from './history-page';
import { BoardRowComponent } from '../../board/board-row/board-row';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { IssueSummary } from '../issue.model';
import { LifecycleStep } from '../lifecycle.model';
import { IssueSignalRService } from '../../../core/services/issue-signalr.service';
import { provideFakeHubs } from '../../../core/testing/fake-hub-transport';
import { page } from 'vitest/browser';

@Component({
  selector: 'fd-history-page-layout-host',
  imports: [HistoryPageComponent],
  template: `<div class="host" [style.width.px]="width()"><fd-history-page /></div>`,
})
class HostComponent {
  readonly width = input.required<number>();
}

async function render(width: number): Promise<HTMLElement> {
  await page.viewport(width, 900);
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([]),
      provideLocationMocks(),
      {
        provide: IssueSignalRService,
        useValue: { on: () => {}, onReconnected: () => {}, connectionStatus: () => 'connected' },
      },
      provideFakeHubs(),
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  fixture.componentRef.setInput('width', width);
  await fixture.whenStable();
  return (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
}

const STEPS: readonly LifecycleStep[] = [
  { step: 'merge', actor: 'code', status: 'done', phase: null },
  { step: 'done', actor: 'code', status: 'done', phase: null },
  { step: 'postmortem', actor: 'claude', status: 'current', phase: 'failed' },
];

function summary(id: string, overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
    id,
    issueNumber: 1000,
    title: 'A title long enough to fill the title column of the row '.repeat(3),
    state: 'completed',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/1',
    stage: 'done',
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
  selector: 'fd-history-rows-layout-host',
  imports: [BoardRowComponent, LifecycleBarComponent],
  template: `<div style="padding: 12px; width: 1100px">
    @for (row of rows; track row.id) {
      <fd-board-row [id]="row.id" [issue]="row.issue">
        <span rowLead>Merged</span>
        <fd-lifecycle-bar rowBar [lifecycle]="row.issue.lifecycle!" />
        <span rowMarker>today 11:42</span>
        @if (row.id === 'history-b') {
          <span rowExplanation>Post-mortem failed: unknown</span>
        }
      </fd-board-row>
    }
  </div>`,
})
class RowsHostComponent {
  readonly rows = [
    { id: 'history-a', issue: summary('a') },
    { id: 'history-b', issue: summary('b') },
    { id: 'pipeline', issue: summary('c', { state: 'queued' }) },
  ];
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('history page layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => page.viewport(original.width, original.height));

  it.each([390, 1440])('aligns the header with the completed issues list at %ipx', async (width) => {
    // Arrange
    const host = await render(width);

    // Act
    const header = host.querySelector('.history-page__header')!.getBoundingClientRect();
    const resolved = host.querySelector('.history-page__resolved')!.getBoundingClientRect();

    // Assert
    expect(header.width).toBeGreaterThan(0);
    expect(header.left).toBeCloseTo(resolved.left, 0);
    expect(header.width).toBeCloseTo(resolved.width, 0);
    expect(resolved.top).toBeGreaterThan(header.bottom);
  });

  it.each(['#history-repository-filter', '#history-search', '#history-outcome-filter'])(
    'makes %s fill the row at 360px',
    async (selector) => {
      // Arrange
      const host = await render(360);

      // Act
      const filters = host.querySelector('.history-page__filters')!.getBoundingClientRect();
      const control = host.querySelector(selector)!.getBoundingClientRect();

      // Assert
      expect(filters.width).toBeGreaterThan(0);
      expect(control.left).toBeCloseTo(filters.left, 0);
      expect(control.width).toBeCloseTo(filters.width, 0);
    },
  );

  it('does not overflow horizontally at 360px', async () => {
    // Arrange
    const host = await render(360);

    // Act
    const page = host.querySelector<HTMLElement>('.history-page')!;

    // Assert
    expect(page.scrollWidth).toBeLessThanOrEqual(360);
    expect(host.scrollWidth).toBeLessThanOrEqual(360);
  });

  it('puts the controls side by side at 1440px', async () => {
    // Arrange
    const host = await render(1440);

    // Act
    const tops = ['#history-repository-filter', '#history-search', '#history-outcome-filter'].map(
      (selector) => host.querySelector(selector)!.getBoundingClientRect().top,
    );

    // Assert
    expect(tops.every((top) => Math.abs(top - tops[0]) <= 1)).toBe(true);
  });
});

describe('history rows beside a board row', () => {
  it.each(['.board-row__repo', '.board-row__title', '.board-row__bar', '.board-row__marker'])(
    'puts %s at the same x-position as a Pipeline row',
    async (selector) => {
      // Arrange
      TestBed.configureTestingModule({ providers: [provideRouter([])] });
      const fixture = TestBed.createComponent(RowsHostComponent);
      fixture.detectChanges();
      const el = fixture.nativeElement as HTMLElement;

      // Act
      const lefts = ['history-a', 'history-b', 'pipeline'].map(
        (id) => el.querySelector<HTMLElement>(`#${id} ${selector}`)!.getBoundingClientRect().left,
      );

      // Assert
      expect(lefts[0]).toBeGreaterThan(0);
      expect(lefts.every((x) => Math.abs(x - lefts[0]) <= 1)).toBe(true);
    },
  );
});
