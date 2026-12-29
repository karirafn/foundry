import { Component, input, signal } from '@angular/core';
import { ActivatedRoute, Router, convertToParamMap } from '@angular/router';
import { page } from 'vitest/browser';
import { BehaviorSubject, NEVER } from 'rxjs';
import { SettingsService } from '../../core/services/settings.service';
import { WorkerSignalRService } from '../../core/services/worker-signalr.service';
import { AuditStatusService } from '../../core/services/audit-status.service';
import { AuditScheduleService } from './audit-strip/audit-schedule.service';
import { SuggestionCountService } from './suggestion-count.service';
import { SuggestionsPageComponent } from './suggestions-page/suggestions-page';
import { AccountService } from '../settings/accounts/account.service';
import { RepositoryService } from '../settings/repositories/repository.service';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { SuggestionListComponent } from './suggestion-list/suggestion-list';
import { SuggestionSheetComponent } from './suggestion-sheet/suggestion-sheet';
import { SuggestionListItem } from './suggestion.model';
import { buildDetail, buildItem } from './testing/suggestion.fixture';
import {
  FakeSuggestionSignalR,
  provideFakeSuggestionSignalR,
} from './testing/fake-suggestion-signalr';

const LONG_WORD = 'Supercalifragilisticexpialidocious'.repeat(4);
const LONG_TITLE = `Cache the provider rate budget across every poll of every monitored repository ${LONG_WORD}`;
const LONG_TARGET = `acme-corporation-with-a-long-name/${'very-long-repository-name-'.repeat(3)}api`;
const LONG_REASON =
  'No sighting of this suggestion in the last ninety days of retrospectives and postmortems. '.repeat(
    3,
  );

const ITEMS: SuggestionListItem[] = [
  buildItem({
    id: 'a',
    title: LONG_TITLE,
    targetName: LONG_TARGET,
    sightings: 1,
    reRaised: true,
    state: 'stale',
    stateReason: LONG_REASON,
  }),
  buildItem({ id: 'b', title: 'Short', sightings: 12, state: 'closed_unmerged' }),
];

@Component({
  selector: 'fd-suggestion-list-layout-host',
  imports: [SuggestionListComponent],
  template: `<div class="host" [style.width.px]="width()">
    <fd-suggestion-list [items]="items" [showStateReason]="true" />
  </div>`,
})
class ListHostComponent {
  readonly width = input.required<number>();
  readonly items = ITEMS;
}

@Component({
  selector: 'fd-suggestion-sheet-layout-host',
  imports: [SuggestionSheetComponent],
  template: `<div
    class="host"
    [style.width.px]="width()"
    style="padding: 24px; background: var(--fd-bg-card)"
  >
    <fd-suggestion-sheet suggestionId="a" />
  </div>`,
})
class SheetHostComponent {
  readonly width = input.required<number>();
}

function within(child: DOMRect, parent: DOMRect): boolean {
  return (
    child.left >= parent.left - 0.5 &&
    child.right <= parent.right + 0.5 &&
    child.top >= parent.top - 0.5 &&
    child.bottom <= parent.bottom + 0.5
  );
}

function overflowing(host: HTMLElement): string[] {
  const box = host.getBoundingClientRect();
  return Array.from(host.querySelectorAll<HTMLElement>('*'))
    .filter((el) => el.closest('dialog') === null && el.getClientRects().length > 0)
    .filter((el) => {
      const r = el.getBoundingClientRect();
      return r.width > 0 && (r.left < box.left - 0.5 || r.right > box.right + 0.5);
    })
    .map((el) => el.className || el.tagName);
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('suggestion list layout', () => {
  async function render(width: number): Promise<HTMLElement> {
    const fixture = TestBed.createComponent(ListHostComponent);
    fixture.componentRef.setInput('width', width);
    await fixture.whenStable();
    return (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
  }

  it.each([360, 1280])('keeps long rows inside the list at %ipx', async (width) => {
    // Arrange
    const host = await render(width);

    // Act
    const rows = Array.from(host.querySelectorAll<HTMLElement>('.suggestion-row'));
    const parts = Array.from(
      host.querySelectorAll<HTMLElement>(
        '.suggestion-row__title, .suggestion-row__tag, .suggestion-row__target, .suggestion-row__reason',
      ),
    );

    // Assert
    expect(rows).toHaveLength(2);
    expect(host.scrollWidth).toBe(host.clientWidth);
    expect(overflowing(host)).toEqual([]);
    for (const part of parts) {
      const row = part.closest('.suggestion-row') as HTMLElement;
      expect(within(part.getBoundingClientRect(), row.getBoundingClientRect())).toBe(true);
    }
  });

  it.each([360, 1280])('gives every row a target of at least 44px at %ipx', async (width) => {
    // Act
    const host = await render(width);

    // Assert
    for (const row of Array.from(host.querySelectorAll<HTMLElement>('.suggestion-row'))) {
      expect(row.getBoundingClientRect().height).toBeGreaterThanOrEqual(44);
      expect(row.getBoundingClientRect().width).toBeCloseTo(host.getBoundingClientRect().width, 0);
    }
  });

  it('puts the tags beside a short title when the row is wide, and wraps a long title', async () => {
    // Act
    const host = await render(1280);
    const short = host.querySelector('[data-suggestion-id="b"]') as HTMLElement;
    const long = host.querySelector('[data-suggestion-id="a"]') as HTMLElement;

    // Assert
    const shortTitle = short.querySelector('.suggestion-row__title')!.getBoundingClientRect();
    const shortTags = short.querySelector('.suggestion-row__tags')!.getBoundingClientRect();
    expect(shortTags.top).toBeCloseTo(shortTitle.top, -1);
    expect(shortTags.left).toBeGreaterThan(shortTitle.left);
    expect(
      long.querySelector('.suggestion-row__title')!.getBoundingClientRect().height,
    ).toBeGreaterThan(30);
  });
});

describe('suggestion sheet layout', () => {
  async function render(width: number): Promise<HTMLElement> {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeSuggestionSignalR(new FakeSuggestionSignalR()),
      ],
    });
    const http = TestBed.inject(HttpTestingController);
    const fixture = TestBed.createComponent(SheetHostComponent);
    fixture.componentRef.setInput('width', width);
    fixture.detectChanges();
    http.expectOne('/api/suggestions/a').flush(
      buildDetail({
        id: 'a',
        title: LONG_TITLE,
        targetName: LONG_TARGET,
        stateReason: LONG_REASON,
        summary: `${LONG_REASON}\n${LONG_WORD}`,
        change: LONG_REASON,
        acceptanceCriteria: [LONG_REASON, LONG_WORD],
        files: [`src/${'deeply/nested/'.repeat(8)}RateBudgetCacheInvalidationPolicy.cs`],
        citedMetrics: [
          { label: LONG_WORD, definition: LONG_REASON, value: 123456789, denominator: 987654321 },
          {
            label: 'Median poll latency (s)',
            definition: 'Median seconds per poll',
            value: 1.5,
            denominator: null,
          },
        ],
        sightingHistory: [
          {
            recordedAt: '2026-11-01T10:00:00Z',
            role: 'retrospective',
            workerRunId: '0f8fad5b-d9cb-469f-a165-70867728950e',
            counted: true,
          },
          {
            recordedAt: '2026-11-08T10:00:00Z',
            role: 'postmortem',
            workerRunId: null,
            counted: false,
          },
        ],
        measurement: {
          outcome: 'insufficient_data',
          afterWindowStart: '2026-11-10T00:00:00Z',
          afterWindowEnd: null,
          entries: [
            {
              label: LONG_WORD,
              definition: LONG_REASON,
              decides: true,
              beforeValue: 123456,
              beforeDenominator: 654321,
              afterValue: null,
              afterDenominator: null,
            },
          ],
        },
      }),
    );
    http.expectOne('/api/suggestions/a/issue').flush({
      status: 'filed_without_trigger_label',
      issueNumber: 1234,
      issueUrl: 'https://github.com/acme/foundry/issues/1234',
      message: 'Add the foundry label to the issue so Foundry picks it up',
      reason: null,
    });
    await fixture.whenStable();
    return (fixture.nativeElement as HTMLElement).querySelector('.host') as HTMLElement;
  }

  it.each([360, 640])(
    'keeps long model text and figures inside the sheet at %ipx',
    async (width) => {
      // Act
      const host = await render(width);

      // Assert
      expect(host.scrollWidth).toBe(host.clientWidth);
      expect(overflowing(host)).toEqual([]);
      for (const metric of Array.from(
        host.querySelectorAll<HTMLElement>('.suggestion-sheet__metric'),
      )) {
        for (const figure of Array.from(
          metric.querySelectorAll<HTMLElement>('.suggestion-sheet__figure'),
        )) {
          expect(within(figure.getBoundingClientRect(), metric.getBoundingClientRect())).toBe(true);
        }
      }
    },
  );

  it.each([360, 640])(
    'leaves the close button corner clear of the title at %ipx',
    async (width) => {
      // Act
      const host = await render(width);

      // Assert
      const header = host.querySelector('.suggestion-sheet__header')!.getBoundingClientRect();
      const title = host.querySelector('.suggestion-sheet__title')!.getBoundingClientRect();
      expect(header.right - title.right).toBeGreaterThanOrEqual(44);
    },
  );

  it.each([360, 640])('gives the actions a target of at least 24px at %ipx', async (width) => {
    // Act
    const host = await render(width);

    // Assert
    const buttons = Array.from(
      host.querySelectorAll<HTMLElement>('.suggestion-sheet__actions button'),
    );
    expect(buttons.map((b) => b.textContent?.trim())).toEqual(['Create issue', 'Dismiss']);
    for (const button of buttons) {
      expect(button.getBoundingClientRect().height).toBeGreaterThanOrEqual(24);
    }
  });
});

describe('suggestions page layout', () => {
  const original = { width: window.innerWidth, height: window.innerHeight };
  afterEach(async () => {
    document.querySelectorAll('fd-suggestions-page').forEach((e) => e.remove());
    await page.viewport(original.width, original.height);
  });

  function setup() {
    TestBed.configureTestingModule({
      imports: [SuggestionsPageComponent],
      providers: [
        provideHttpClient(),
        provideHttpClientTesting(),
        provideFakeSuggestionSignalR(new FakeSuggestionSignalR()),
        {
          provide: ActivatedRoute,
          useValue: { queryParamMap: new BehaviorSubject(convertToParamMap({})) },
        },
        { provide: Router, useValue: { navigate: () => Promise.resolve(true) } },
        { provide: SuggestionCountService, useValue: { pendingCount: signal(2) } },
        { provide: AuditScheduleService, useValue: { runNow: () => NEVER } },
        {
          provide: AuditStatusService,
          useValue: { schedule: signal(null), lastAudit: signal(null) },
        },
        {
          provide: SettingsService,
          useValue: { settings: signal({ selfImprovementEnabled: true }) },
        },
        { provide: WorkerSignalRService, useValue: { roleRuns: signal([]) } },
        {
          provide: AccountService,
          useValue: {
            loadAccounts: () => Promise.resolve('loaded'),
            accounts: signal([{ id: 'acc-1' }]),
          },
        },
        {
          provide: RepositoryService,
          useValue: {
            loadAllRepositories: () => Promise.resolve('loaded'),
            repositories: signal([{ id: 'repo-1', slug: 'acme/api' }]),
          },
        },
      ],
    });
    const fixture = TestBed.createComponent(SuggestionsPageComponent);
    document.body.appendChild(fixture.nativeElement);
    fixture.detectChanges();
    const http = TestBed.inject(HttpTestingController);
    const el = fixture.nativeElement as HTMLElement;
    const list = () => http.expectOne((r) => r.url === '/api/suggestions');
    return { fixture, http, el, list };
  }

  const PARTS = [
    '.audit-strip',
    '.suggestions-page__filters',
    '.suggestion-list',
    'fd-skeleton.suggestions-page__skeletons',
    '.suggestions-page__load-more-row',
    '.suggestions-page__load-more-error .load-error',
  ];

  function box(el: HTMLElement, selector: string): DOMRect {
    const found = el.querySelector<HTMLElement>(selector);
    expect(found, selector).not.toBeNull();
    return found!.getBoundingClientRect();
  }

  function expectShared(el: HTMLElement, selectors: string[], width: number): void {
    const header = box(el, '.suggestions-page__header');
    const rem = parseFloat(getComputedStyle(document.documentElement).fontSize);
    const first = box(el, selectors[0]);
    for (const selector of selectors) {
      const r = box(el, selector);
      expect(Math.abs(r.left - first.left), `${selector} left`).toBeLessThanOrEqual(1);
      expect(Math.abs(r.right - first.right), `${selector} right`).toBeLessThanOrEqual(1);
      if (width >= 1440) {
        expect(Math.abs(r.width - 72 * rem), `${selector} width`).toBeLessThanOrEqual(1);
      } else {
        expect(Math.abs(r.left - header.left), `${selector} left`).toBeLessThanOrEqual(1);
        expect(Math.abs(r.right - header.right), `${selector} right`).toBeLessThanOrEqual(1);
      }
    }
  }

  it.each([1440, 390])('aligns the strip, filters and skeletons at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 900);

    // Act
    const { el, fixture } = setup();
    await fixture.whenStable();

    // Assert
    expectShared(el, PARTS.slice(0, 2).concat(PARTS[3]), width);
  });

  it.each([1440, 390])(
    'aligns the strip, filters, list and load-more row at %ipx',
    async (width) => {
      // Arrange
      await page.viewport(width, 900);
      const { el, fixture, list } = setup();

      // Act
      list().flush({
        items: [buildItem({ id: 'a' }), buildItem({ id: 'b' })],
        nextCursor: 'c',
        total: 3,
      });
      await fixture.whenStable();

      // Assert
      expectShared(el, PARTS.slice(0, 3).concat(PARTS[4]), width);
    },
  );

  it.each([1440, 390])('aligns a failed load-more with the list at %ipx', async (width) => {
    // Arrange
    await page.viewport(width, 900);
    const { el, fixture, list, http } = setup();
    list().flush({ items: [buildItem({ id: 'a' })], nextCursor: 'c', total: 3 });
    await fixture.whenStable();

    // Act
    el.querySelector<HTMLButtonElement>('.suggestions-page__load-more')!.click();
    http
      .expectOne((r) => r.url === '/api/suggestions')
      .flush('boom', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    // Assert
    expectShared(el, [PARTS[0], PARTS[2], PARTS[5]], width);
  });

  it('keeps the header outside the width cap at 1440px', async () => {
    // Arrange
    await page.viewport(1440, 900);
    const { el, fixture } = setup();

    // Act
    await fixture.whenStable();

    // Assert
    const header = box(el, '.suggestions-page__header');
    const content = box(el, '.suggestions-page__content');
    expect(header.width).toBeGreaterThan(content.width + 1);
  });

  it.each(['empty', 'error'] as const)(
    'renders a %s list inside the capped content',
    async (kind) => {
      // Arrange
      await page.viewport(1440, 900);
      const { el, fixture, list } = setup();

      // Act
      if (kind === 'empty') {
        list().flush({ items: [], nextCursor: null, total: 0 });
      } else {
        list().flush('boom', { status: 500, statusText: 'Server Error' });
      }
      await fixture.whenStable();

      // Assert
      const content = el.querySelector('.suggestions-page__content')!;
      const body = content.querySelector(kind === 'empty' ? 'fd-empty-state' : '.load-error');
      expect(body).not.toBeNull();
      expect(box(el, '.suggestions-page__content').width).toBeLessThanOrEqual(72 * 16 + 1);
    },
  );
});
