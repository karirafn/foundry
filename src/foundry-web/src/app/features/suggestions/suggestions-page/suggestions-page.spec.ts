import { WritableSignal, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { ActivatedRoute, Router, convertToParamMap, ParamMap } from '@angular/router';
import { BehaviorSubject, NEVER } from 'rxjs';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { AuditStatusService } from '../../../core/services/audit-status.service';
import { AuditScheduleService } from '../audit-strip/audit-schedule.service';
import { SuggestionCountService } from '../suggestion-count.service';
import { SuggestionsPageComponent } from './suggestions-page';
import { AccountService } from '../../settings/accounts/account.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { SuggestionListItem, SuggestionPage } from '../suggestion.model';
import { buildDetail, buildItem, buildVersion } from '../testing/suggestion.fixture';
import {
  FakeSuggestionSignalR,
  provideFakeSuggestionSignalR,
} from '../testing/fake-suggestion-signalr';

const FIRST = buildItem({ id: 'a', title: 'First by rank', benefit: 2 });
const SECOND = buildItem({
  id: 'b',
  title: 'Second by rank',
  benefit: 5,
  targetRepositoryId: 'repo-1',
  targetName: 'acme/api',
});

function setup(
  pendingCount: WritableSignal<number | null> = signal(2),
  initialQuery: Record<string, string> = {},
) {
  const hub = new FakeSuggestionSignalR();
  const queryParams = new BehaviorSubject<ParamMap>(convertToParamMap(initialQuery));
  const navigate = vi.fn(() => Promise.resolve(true));
  TestBed.configureTestingModule({
    imports: [SuggestionsPageComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeSuggestionSignalR(hub),
      { provide: ActivatedRoute, useValue: { queryParamMap: queryParams } },
      { provide: Router, useValue: { navigate } },
      { provide: SuggestionCountService, useValue: { pendingCount } },
      // The audit strip's sources; its behaviour is covered by its own spec.
      { provide: AuditScheduleService, useValue: { runNow: () => NEVER } },
      { provide: AuditStatusService, useValue: { schedule: signal(null), lastAudit: signal(null) } },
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
  const http = TestBed.inject(HttpTestingController);
  return { fixture, http, hub, pendingCount, queryParams, navigate, el: fixture.nativeElement as HTMLElement };
}

function expectList(http: HttpTestingController): TestRequest {
  return http.expectOne((r) => r.url === '/api/suggestions');
}

async function loaded(
  items: SuggestionListItem[] = [FIRST, SECOND],
  nextCursor: string | null = null,
) {
  const ctx = setup();
  ctx.fixture.detectChanges();
  expectList(ctx.http).flush({ items, nextCursor, total: items.length } satisfies SuggestionPage);
  await ctx.fixture.whenStable();
  return ctx;
}

async function foldDone(fixture: { detectChanges(): void; whenStable(): Promise<unknown> }) {
  await new Promise((resolve) => setTimeout(resolve, 260));
  fixture.detectChanges();
  await fixture.whenStable();
}

function titles(el: HTMLElement): string[] {
  return Array.from(el.querySelectorAll('.suggestion-row__title')).map((t) => t.textContent ?? '');
}

function announcer(el: HTMLElement): string {
  return el.querySelector('.suggestions-page__announcer')?.textContent ?? '';
}

function viewButton(el: HTMLElement, name: string): HTMLButtonElement {
  return Array.from(el.querySelectorAll<HTMLButtonElement>('.suggestions-page__view-button')).find(
    (b) => b.textContent?.includes(name),
  )!;
}

async function showAll(
  ctx: Awaited<ReturnType<typeof loaded>>,
  items: SuggestionListItem[] = [FIRST, SECOND],
): Promise<void> {
  viewButton(ctx.el, 'All').click();
  expectList(ctx.http).flush({ items, nextCursor: null, total: items.length });
  await ctx.fixture.whenStable();
}

function select(el: HTMLElement, id: string, value: string): void {
  const control = el.querySelector<HTMLSelectElement>(`#${id}`)!;
  control.value = value;
  control.dispatchEvent(new Event('change'));
}

describe('SuggestionsPageComponent', () => {
  afterEach(() => TestBed.inject(HttpTestingController).verify());

  it('shows skeletons while the first page loads', async () => {
    // Arrange
    const { fixture, http, el } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    expect(el.querySelector('.suggestions-page__skeletons[aria-busy="true"]')).not.toBeNull();
    expectList(http).flush({ items: [FIRST], nextCursor: null, total: 1 });
  });

  it('shows the rows in the order the server ranked them', async () => {
    // Act
    const { el } = await loaded([SECOND, FIRST]);

    // Assert
    expect(titles(el)).toEqual(['Second by rank', 'First by rank']);
    expect(announcer(el)).toBe('Loaded 2 suggestions');
  });

  it('asks for the open suggestions on the first request', async () => {
    // Arrange
    const { fixture, http } = setup();

    // Act
    fixture.detectChanges();

    // Assert
    const req = expectList(http);
    expect(req.request.params.getAll('state')).toEqual(['open']);
    req.flush({ items: [FIRST], nextCursor: null, total: 1 });
  });

  it('marks Pending pressed with the global count, and All not pressed', async () => {
    // Act
    const { el } = await loaded();

    // Assert
    const group = el.querySelector('.suggestions-page__view')!;
    expect(group.getAttribute('role')).toBe('group');
    expect(group.getAttribute('aria-label')).toBe('Show');
    expect(viewButton(el, 'Pending').getAttribute('aria-pressed')).toBe('true');
    expect(viewButton(el, 'All').getAttribute('aria-pressed')).toBe('false');
    expect(viewButton(el, 'Pending').querySelector('.suggestions-page__pill')?.textContent).toBe(
      '2',
    );
  });

  it('hides the count pill while the count is null and shows 0', async () => {
    // Arrange
    const ctx = await loaded();

    // Act
    ctx.pendingCount.set(null);
    ctx.fixture.detectChanges();
    const hidden = ctx.el.querySelector('.suggestions-page__pill');
    ctx.pendingCount.set(0);
    ctx.fixture.detectChanges();

    // Assert
    expect(hidden).toBeNull();
    expect(ctx.el.querySelector('.suggestions-page__pill')?.textContent).toBe('0');
  });

  it('does not render the State select under Pending', async () => {
    // Act
    const { el } = await loaded();

    // Assert
    expect(el.querySelector('#suggestion-state-filter')).toBeNull();
  });

  it('shows the State select without open under All, and presses All', async () => {
    // Arrange
    const ctx = await loaded();

    // Act
    await showAll(ctx);

    // Assert
    const values = Array.from(
      ctx.el.querySelectorAll<HTMLOptionElement>('#suggestion-state-filter option'),
    ).map((o) => o.value);
    expect(values).toEqual([
      'all',
      'vetting',
      'issue_created',
      'merged',
      'measured',
      'dismissed',
      'closed_unmerged',
      'withdrawn_stale',
    ]);
    expect(viewButton(ctx.el, 'All').getAttribute('aria-pressed')).toBe('true');
    expect(viewButton(ctx.el, 'Pending').getAttribute('aria-pressed')).toBe('false');
  });

  it('sends no state under All, and defaults the select back to all each time All is entered', async () => {
    // Arrange
    const ctx = await loaded();
    viewButton(ctx.el, 'All').click();
    const all = expectList(ctx.http);
    all.flush({ items: [], nextCursor: null, total: 0 });
    await ctx.fixture.whenStable();
    select(ctx.el, 'suggestion-state-filter', 'merged');
    expectList(ctx.http).flush({ items: [], nextCursor: null, total: 0 });
    viewButton(ctx.el, 'Pending').click();
    expectList(ctx.http).flush({ items: [FIRST], nextCursor: null, total: 1 });

    // Act
    await ctx.fixture.whenStable();
    await showAll(ctx);

    // Assert
    expect(all.request.params.has('state')).toBe(false);
    expect(ctx.el.querySelector<HTMLSelectElement>('#suggestion-state-filter')!.value).toBe('all');
  });

  it('shows the pending-empty first line alone until the all-states total arrives', async () => {
    // Act
    const { http, el } = await loaded([]);

    // Assert
    const total = http.expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'));
    expect(total.request.params.get('limit')).toBe('1');
    expect(el.querySelector('.suggestions-page__empty-title')?.textContent).toBe(
      'Nothing waiting on you.',
    );
    expect(el.querySelector('.suggestions-page__empty-detail')).toBeNull();
    expect(announcer(el)).toBe('Nothing waiting on you.');
    total.flush({ items: [], nextCursor: null, total: 0 });
  });

  it('points to All when pending is empty but other suggestions exist, and Show all switches', async () => {
    // Arrange
    const ctx = await loaded([]);
    ctx.http
      .expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'))
      .flush({ items: [FIRST], nextCursor: null, total: 3 });
    await ctx.fixture.whenStable();

    // Act
    const detail = ctx.el.querySelector('.suggestions-page__empty-detail')?.textContent;
    ctx.el.querySelector<HTMLButtonElement>('.suggestions-page__empty button')!.click();
    expectList(ctx.http).flush({ items: [FIRST], nextCursor: null, total: 3 });
    await ctx.fixture.whenStable();

    // Assert
    expect(detail).toBe('3 suggestions are under All');
    expect(viewButton(ctx.el, 'All').getAttribute('aria-pressed')).toBe('true');
    expect(titles(ctx.el)).toEqual(['First by rank']);
  });

  it('names the target in the pointer to All', async () => {
    // Arrange
    const ctx = await loaded();
    select(ctx.el, 'suggestion-target-filter', 'repo-1');
    expectList(ctx.http).flush({ items: [], nextCursor: null, total: 0 });

    // Act
    const total = ctx.http.expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'));
    total.flush({ items: [SECOND], nextCursor: null, total: 1 });
    await ctx.fixture.whenStable();

    // Assert
    expect(total.request.params.get('target')).toBe('repo-1');
    expect(ctx.el.querySelector('.suggestions-page__empty-detail')?.textContent).toBe(
      '1 suggestion for acme/api is under All',
    );
  });

  it("shows today's copy when nothing exists at all", async () => {
    // Act
    const { http, fixture, el } = await loaded([]);
    http
      .expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'))
      .flush({ items: [], nextCursor: null, total: 0 });
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.suggestions-page__empty-detail')?.textContent).toBe(
      'No suggestions yet. The improvement roles raise them as they review finished work.',
    );
    expect(el.querySelector('.suggestions-page__empty button')).toBeNull();
  });

  it('shows the target copy when nothing exists for the target', async () => {
    // Arrange
    const ctx = await loaded();
    select(ctx.el, 'suggestion-target-filter', 'foundry');
    expectList(ctx.http).flush({ items: [], nextCursor: null, total: 0 });

    // Act
    ctx.http
      .expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'))
      .flush({ items: [], nextCursor: null, total: 0 });
    await ctx.fixture.whenStable();

    // Assert
    expect(ctx.el.querySelector('.suggestions-page__empty-detail')?.textContent).toBe(
      'No suggestions for Foundry yet.',
    );
  });

  it('shows no pointer when the all-states total fails', async () => {
    // Act
    const { http, fixture, el } = await loaded([]);
    http
      .expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'))
      .flush({}, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.suggestions-page__empty-title')).not.toBeNull();
    expect(el.querySelector('.suggestions-page__empty-detail')).toBeNull();
    expect(el.querySelector('.suggestions-page__empty button')).toBeNull();
  });

  it('refetches the all-states total on an update and on a reconnect while pending is empty', async () => {
    // Arrange
    const { http, hub, fixture, el } = await loaded([]);
    const isTotal = (r: { url: string; params: { has(k: string): boolean } }): boolean =>
      r.url === '/api/suggestions' && !r.params.has('state');
    http.expectOne(isTotal).flush({ items: [], nextCursor: null, total: 1 });

    // Act
    hub.updated.next({ ...FIRST, state: 'merged' });
    http.expectOne(isTotal).flush({ items: [], nextCursor: null, total: 2 });
    hub.reconnected.next();
    http
      .expectOne((r) => r.url === '/api/suggestions' && r.params.has('state'))
      .flush({ items: [], nextCursor: null, total: 0 });
    http.expectOne(isTotal).flush({ items: [], nextCursor: null, total: 4 });
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.suggestions-page__empty-detail')?.textContent).toBe(
      '4 suggestions are under All',
    );
  });

  it('shows the pending-empty view and fetches the all-states total when the last pending row is dismissed live', async () => {
    // Arrange
    const { http, hub, fixture, el } = await loaded([FIRST]);

    // Act
    hub.updated.next({ ...FIRST, state: 'dismissed' });
    await foldDone(fixture);
    http
      .expectOne((r) => r.url === '/api/suggestions' && !r.params.has('state'))
      .flush({ items: [], nextCursor: null, total: 1 });
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.suggestions-page__empty-title')?.textContent).toBe(
      'Nothing waiting on you.',
    );
    expect(el.querySelector('.suggestions-page__empty-detail')?.textContent).toBe(
      '1 suggestion is under All',
    );
  });

  it('reads the result line from the list total under a target filter, per view', async () => {
    // Arrange
    const ctx = await loaded();

    // Act
    select(ctx.el, 'suggestion-target-filter', 'repo-1');
    expectList(ctx.http).flush({ items: [SECOND], nextCursor: null, total: 3 });
    await ctx.fixture.whenStable();
    const pending = ctx.el.querySelector('.suggestions-page__result')!.textContent;
    viewButton(ctx.el, 'All').click();
    expectList(ctx.http).flush({ items: [SECOND], nextCursor: null, total: 1 });
    await ctx.fixture.whenStable();

    // Assert
    expect(ctx.el.querySelector('.suggestions-page__result')?.getAttribute('role')).toBe('status');
    expect(pending).toBe('3 pending for acme/api');
    expect(ctx.el.querySelector('.suggestions-page__result')?.textContent).toBe(
      '1 suggestion for acme/api',
    );
  });

  it('shows no result line without a target filter, and counts down when a row leaves live', async () => {
    // Arrange
    const ctx = await loaded();
    const without = ctx.el.querySelector('.suggestions-page__result');
    select(ctx.el, 'suggestion-target-filter', 'repo-1');
    expectList(ctx.http).flush({ items: [SECOND, FIRST], nextCursor: null, total: 2 });
    await ctx.fixture.whenStable();

    // Act
    ctx.hub.updated.next({ ...SECOND, state: 'dismissed' });
    await ctx.fixture.whenStable();

    // Assert
    expect(without).toBeNull();
    expect(ctx.el.querySelector('.suggestions-page__result')?.textContent).toBe(
      '1 pending for acme/api',
    );
  });

  it('shows an error with a retry that reloads', async () => {
    // Arrange
    const { fixture, http, el } = setup();
    fixture.detectChanges();
    expectList(http).flush({}, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    // Act
    el.querySelector<HTMLButtonElement>('.suggestions-page__error button')!.click();
    expectList(http).flush({ items: [FIRST], nextCursor: null, total: 1 });
    await fixture.whenStable();

    // Assert
    expect(titles(el)).toEqual(['First by rank']);
  });

  it('sends one state for a state filter, and both withdrawn and stale for that view', async () => {
    // Arrange
    const ctx = await loaded();
    await showAll(ctx);
    const { fixture, http, el } = ctx;

    // Act
    select(el, 'suggestion-state-filter', 'dismissed');
    const dismissed = expectList(http);
    dismissed.flush({ items: [], nextCursor: null, total: 0 });
    select(el, 'suggestion-state-filter', 'withdrawn_stale');
    const withdrawn = expectList(http);
    withdrawn.flush({
      items: [buildItem({ state: 'stale', stateReason: 'Not seen for 90 days' })],
      nextCursor: null,
      total: 1,
    });
    await fixture.whenStable();

    // Assert
    expect(dismissed.request.params.getAll('state')).toEqual(['dismissed']);
    expect(withdrawn.request.params.getAll('state')).toEqual(['withdrawn', 'stale']);
    expect(el.querySelector('.suggestion-row__reason')?.textContent?.trim()).toBe(
      'Not seen for 90 days',
    );
  });

  describe('vetting', () => {
    const VETTING = buildItem({ id: 'v', title: 'Under vetting', state: 'vetting' });

    async function showVetting(items: SuggestionListItem[] = [VETTING]) {
      const ctx = await loaded();
      await showAll(ctx);
      select(ctx.el, 'suggestion-state-filter', 'vetting');
      const req = expectList(ctx.http);
      req.flush({ items, nextCursor: null, total: items.length });
      await ctx.fixture.whenStable();
      return { ...ctx, req };
    }

    it('lists vetting suggestions under the Vetting filter with a Vetting chip', async () => {
      // Act
      const { el, req } = await showVetting();

      // Assert
      expect(req.request.params.getAll('state')).toEqual(['vetting']);
      expect(titles(el)).toEqual(['Under vetting']);
      expect(el.querySelector('.suggestion-row__tag--state')?.textContent?.trim()).toBe('Vetting');
    });

    it('shows a rework pushed live without a reload', async () => {
      // Arrange
      const { fixture, hub, el, http } = await showVetting();

      // Act
      hub.updated.next({
        ...VETTING,
        title: 'Reworked title',
        versions: [
          buildVersion({ round: 0, title: 'Under vetting' }),
          buildVersion({ round: 1, title: 'Reworked title', vetterReason: 'Narrower', vettingRunId: 'vet-1' }),
        ],
      });
      await fixture.whenStable();

      // Assert
      http.expectNone((r) => r.url === '/api/suggestions');
      expect(titles(el)).toEqual(['Reworked title']);
      expect(el.querySelector('.suggestion-row__tag--reworked')?.textContent?.trim()).toBe('Reworked 1×');
    });

    it('drops a suggestion a verdict opens from the Vetting filter', async () => {
      // Arrange
      const { fixture, hub, el } = await showVetting();

      // Act
      hub.updated.next({ ...VETTING, state: 'open' });
      await fixture.whenStable();
      await foldDone(fixture);

      // Assert
      expect(titles(el)).toEqual([]);
    });

    it('updates the row with the suggestion a retry returns', async () => {
      // Arrange
      const { fixture, http, el } = await showVetting([
        { ...VETTING, vettingFailure: 'crash: exit 1' },
      ]);

      // Act
      el.querySelector<HTMLButtonElement>('.suggestion-vetting__failure button')!.click();
      http.expectOne('/api/suggestions/v/vetting/retry').flush({ ...VETTING, vettingFailure: null });
      await fixture.whenStable();

      // Assert
      expect(el.querySelector('.suggestion-vetting__failure')).toBeNull();
      expect(titles(el)).toEqual(['Under vetting']);
    });
  });

  it('offers All, Foundry and each monitored repository as targets', async () => {
    // Arrange
    const { fixture, http, el } = await loaded();
    const options = Array.from(el.querySelectorAll('#suggestion-target-filter option')).map((o) =>
      o.textContent?.trim(),
    );

    // Act
    select(el, 'suggestion-target-filter', 'repo-1');
    const req = expectList(http);
    req.flush({ items: [SECOND], nextCursor: null, total: 1 });
    await fixture.whenStable();

    // Assert
    expect(options).toEqual(['All', 'Foundry', 'acme/api']);
    expect(req.request.params.get('target')).toBe('repo-1');
    expect(req.request.params.getAll('state')).toEqual(['open']);
  });

  it('shows the audit status strip above the filters', async () => {
    // Act
    const { el } = await loaded();

    // Assert
    const strip = el.querySelector('fd-audit-strip')!;
    const filters = el.querySelector('.suggestions-page__filters')!;
    expect(strip.compareDocumentPosition(filters) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(strip.querySelector('section')?.getAttribute('aria-labelledby')).toBe(
      'audit-strip-heading',
    );
  });

  it('labels both filters', async () => {
    // Act
    const ctx = await loaded();
    await showAll(ctx);
    const { el } = ctx;

    // Assert
    expect(el.querySelector('label[for="suggestion-state-filter"]')?.textContent?.trim()).toBe(
      'State',
    );
    expect(el.querySelector('label[for="suggestion-target-filter"]')?.textContent?.trim()).toBe(
      'Target',
    );
  });

  it('loads more with the cursor and appends the rows', async () => {
    // Arrange
    const { fixture, http, el } = await loaded([FIRST], 'next-1');

    // Act
    el.querySelector<HTMLButtonElement>('.suggestions-page__load-more')!.click();
    const req = expectList(http);
    req.flush({ items: [SECOND], nextCursor: null, total: 2 });
    await fixture.whenStable();

    // Assert
    expect(req.request.params.get('cursor')).toBe('next-1');
    expect(titles(el)).toEqual(['First by rank', 'Second by rank']);
    expect(el.querySelector('.suggestions-page__load-more')).toBeNull();
    expect(announcer(el)).toBe('Loaded 1 more suggestion (2 total)');
  });

  it('replaces an updated row in place and announces its new state', async () => {
    // Arrange
    const ctx = await loaded();
    await showAll(ctx);
    const { fixture, hub, el } = ctx;

    // Act
    hub.updated.next({ ...FIRST, state: 'issue_created' });
    await fixture.whenStable();

    // Assert
    expect(titles(el)).toEqual(['First by rank', 'Second by rank']);
    expect(el.querySelector('[data-suggestion-id="a"]')?.textContent).toContain('Issue created');
    expect(announcer(el)).toBe('Suggestion "First by rank" is now issue created');
  });

  it('removes an updated row that leaves open under Pending', async () => {
    // Arrange
    const { fixture, hub, el } = await loaded();

    // Act
    hub.updated.next({ ...FIRST, state: 'dismissed' });
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('[data-suggestion-id="a"]')?.classList).toContain('fd-board-collapse');
    await foldDone(fixture);
    expect(titles(el)).toEqual(['Second by rank']);
    expect(announcer(el)).toBe('Suggestion "First by rank" is now dismissed');
  });

  it('refetches the loaded range when a new matching suggestion arrives', async () => {
    // Arrange
    const { fixture, http, hub, el } = await loaded();
    const third = buildItem({ id: 'c', title: 'Newly raised' });

    // Act
    hub.updated.next(third);
    const req = expectList(http);
    req.flush({ items: [third, FIRST, SECOND], nextCursor: null, total: 3 });
    await fixture.whenStable();

    // Assert
    expect(req.request.params.get('limit')).toBe('50');
    expect(req.request.params.has('cursor')).toBe(false);
    expect(titles(el)).toEqual(['Newly raised', 'First by rank', 'Second by rank']);
  });

  it('drops the arrival mark once the row has entered, so the row can later fold away', async () => {
    // Arrange
    const { fixture, http, hub, el } = await loaded();
    const third = buildItem({ id: 'c', title: 'Newly raised' });
    hub.updated.next(third);
    expectList(http).flush({ items: [third, FIRST, SECOND], nextCursor: null, total: 3 });
    await fixture.whenStable();
    const row = () => el.querySelector('[data-suggestion-id="c"]');
    expect(row()?.classList).toContain('suggestion-list__item--arrived');
    await new Promise((resolve) => setTimeout(resolve, 300));
    fixture.detectChanges();
    await fixture.whenStable();
    expect(row()?.classList).not.toContain('suggestion-list__item--arrived');

    // Act
    hub.updated.next({ ...third, state: 'dismissed' });
    await fixture.whenStable();

    // Assert
    expect(row()?.classList).toContain('fd-board-collapse');
    await foldDone(fixture);
    expect(titles(el)).toEqual(['First by rank', 'Second by rank']);
  });

  it('ignores a new suggestion that does not match the filters', async () => {
    // Arrange
    const { fixture, http, hub, el } = await loaded();
    select(el, 'suggestion-target-filter', 'foundry');
    expectList(http).flush({ items: [FIRST], nextCursor: null, total: 1 });
    await fixture.whenStable();

    // Act
    hub.updated.next(buildItem({ id: 'c', targetRepositoryId: 'repo-1' }));

    // Assert
    http.expectNone((r) => r.url === '/api/suggestions');
  });

  it('refetches the list after the hub reconnects', async () => {
    // Arrange
    const { http, hub } = await loaded();

    // Act
    hub.reconnected.next();

    // Assert
    expectList(http).flush({ items: [FIRST], nextCursor: null, total: 1 });
  });

  it('says the list may be stale while the hub is disconnected', async () => {
    // Arrange
    const { fixture, hub, el } = await loaded();

    // Act
    hub.connectionStatus.set('reconnecting');
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('.suggestions-page__stale')?.textContent).toContain(
      'may be out of date',
    );
  });

  it('opens the sheet from a row and returns focus to that row when Escape closes it', async () => {
    // Arrange
    const { fixture, http, el } = await loaded();
    const row = el.querySelector<HTMLButtonElement>('[data-suggestion-id="b"] button')!;
    row.focus();

    // Act
    row.click();
    await fixture.whenStable();
    http.expectOne('/api/suggestions/b').flush(buildDetail({ id: 'b', title: 'Second by rank' }));
    http.expectOne('/api/suggestions/b/issue').flush({}, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    const sheet = el.querySelector('[role="dialog"]') as HTMLElement;
    const headingFocused = document.activeElement?.id === 'suggestion-sheet-title';
    sheet.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape', bubbles: true }));
    await fixture.whenStable();

    // Assert
    expect(sheet.getAttribute('aria-labelledby')).toBe('suggestion-sheet-title');
    expect(headingFocused).toBe(true);
    expect(document.activeElement).toBe(row);
  });

  it('updates the row when the sheet dismisses its suggestion', async () => {
    // Arrange
    const ctx = await loaded();
    await showAll(ctx);
    const { fixture, http, el } = ctx;
    el.querySelector<HTMLButtonElement>('[data-suggestion-id="a"] button')!.click();
    await fixture.whenStable();
    http.expectOne('/api/suggestions/a').flush(buildDetail({ id: 'a', title: 'First by rank' }));
    http.expectOne('/api/suggestions/a/issue').flush({}, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();
    const dismiss = Array.from(
      el.querySelectorAll<HTMLButtonElement>('.suggestion-sheet__actions button'),
    ).find((b) => b.textContent?.trim() === 'Dismiss')!;
    dismiss.click();
    await fixture.whenStable();
    const dialog = el.querySelector('fd-dismiss-dialog dialog')!;
    const reason = dialog.querySelector('textarea')!;
    reason.value = 'Duplicate';
    reason.dispatchEvent(new Event('input'));

    // Act
    dialog.querySelector('form')!.dispatchEvent(new Event('submit'));
    http
      .expectOne('/api/suggestions/a/dismiss')
      .flush({ ...FIRST, state: 'dismissed', stateReason: 'Duplicate' });
    http.expectOne('/api/suggestions/a').flush(buildDetail({ id: 'a', state: 'dismissed' }));
    await fixture.whenStable();

    // Assert
    expect(el.querySelector('[data-suggestion-id="a"]')?.textContent).toContain('Dismissed');
    expect(announcer(el)).toBe('Suggestion "First by rank" is now dismissed');
  });

  describe('run filter', () => {
    const RUN = '0b9c2f3e-5d64-4f1c-9a53-3c2f8f1f7a10';

    async function withRun(query: Record<string, string> = { run: RUN, change: 'withdrawn' }) {
      const ctx = setup(signal(2), query);
      ctx.fixture.detectChanges();
      const req = expectList(ctx.http);
      req.flush({ items: [FIRST], nextCursor: null, total: 1 });
      await ctx.fixture.whenStable();
      return { ...ctx, req };
    }

    function chip(el: HTMLElement): string | undefined {
      return el.querySelector('.suggestions-page__run-chip-label')?.textContent?.trim();
    }

    it('sends run and change on the first request, forces All and shows the chip', async () => {
      // Act
      const { req, el } = await withRun();

      // Assert
      expect(req.request.params.get('run')).toBe(RUN);
      expect(req.request.params.get('change')).toBe('withdrawn');
      expect(req.request.params.has('state')).toBe(false);
      expect(viewButton(el, 'All').getAttribute('aria-pressed')).toBe('true');
      expect(chip(el)).toBe('Withdrawn by one audit');
    });

    it.each([
      ['raised', 'Raised by one audit'],
      ['resighted', 'Re-sighted by one audit'],
      ['withdrawn', 'Withdrawn by one audit'],
    ])('words the chip for change %s', async (change, expected) => {
      // Act
      const { el } = await withRun({ run: RUN, change });

      // Assert
      expect(chip(el)).toBe(expected);
    });

    it('words the chip "Changed by one audit" without a change', async () => {
      // Act
      const { el, req } = await withRun({ run: RUN });

      // Assert
      expect(chip(el)).toBe('Changed by one audit');
      expect(req.request.params.has('change')).toBe(false);
    });

    it.each(['bogus', 'constructor'])(
      'passes an unknown change %s through to the server and words the chip generically',
      async (change) => {
        // Act
        const { el, req } = await withRun({ run: RUN, change });

        // Assert
        expect(req.request.params.get('change')).toBe(change);
        expect(chip(el)).toBe('Changed by one audit');
      },
    );

    it('ignores a change without a run', async () => {
      // Arrange
      const ctx = setup(signal(2), { change: 'raised' });
      ctx.fixture.detectChanges();

      // Act
      const req = expectList(ctx.http);

      // Assert
      expect(req.request.params.has('run')).toBe(false);
      expect(req.request.params.has('change')).toBe(false);
      expect(req.request.params.get('state')).toBe('open');
      req.flush({ items: [FIRST], nextCursor: null, total: 1 });
      expect(ctx.el.querySelector('.suggestions-page__run-chip')).toBeNull();
    });

    it('refetches the loaded range on every live update under a run filter', async () => {
      // Arrange
      const { http, hub, fixture } = await withRun();

      // Act
      hub.updated.next({ ...FIRST, title: 'Retitled' });
      const req = expectList(http);

      // Assert
      expect(req.request.params.get('run')).toBe(RUN);
      expect(req.request.params.get('limit')).toBe('50');
      req.flush({ items: [FIRST], nextCursor: null, total: 1 });
      await fixture.whenStable();
    });

    it('announces a state change of a shown row under a run filter', async () => {
      // Arrange
      const { http, hub, el, fixture } = await withRun();
      const dismissed = { ...FIRST, state: 'dismissed' as const };

      // Act
      hub.updated.next(dismissed);
      expectList(http).flush({ items: [dismissed], nextCursor: null, total: 1 });
      await fixture.whenStable();

      // Assert
      expect(announcer(el)).toBe('Suggestion "First by rank" is now dismissed');
    });

    it('reads the empty message with the chip still shown', async () => {
      // Arrange
      const ctx = setup(signal(2), { run: RUN });
      ctx.fixture.detectChanges();

      // Act
      expectList(ctx.http).flush({ items: [], nextCursor: null, total: 0 });
      await ctx.fixture.whenStable();

      // Assert
      expect(ctx.el.querySelector('.suggestions-page__empty-title')?.textContent).toBe(
        "No suggestions match this audit's changes.",
      );
      expect(chip(ctx.el)).toBe('Changed by one audit');
    });

    it('clears the run from the URL and reloads when the chip is removed', async () => {
      // Arrange
      const { http, el, navigate, fixture } = await withRun();

      // Act
      el.querySelector<HTMLButtonElement>('.suggestions-page__run-chip-remove')!.click();
      const req = expectList(http);

      // Assert
      expect(navigate).toHaveBeenCalledWith([], expect.objectContaining({
        queryParams: { run: null, change: null },
      }));
      expect(req.request.params.has('run')).toBe(false);
      req.flush({ items: [FIRST], nextCursor: null, total: 1 });
      await fixture.whenStable();
      expect(el.querySelector('.suggestions-page__run-chip')).toBeNull();
    });

    it('drops the filter and loads Pending when Pending is chosen', async () => {
      // Arrange
      const { http, el, navigate, fixture } = await withRun();

      // Act
      viewButton(el, 'Pending').click();
      const req = expectList(http);

      // Assert
      expect(navigate).toHaveBeenCalled();
      expect(req.request.params.has('run')).toBe(false);
      expect(req.request.params.get('state')).toBe('open');
      req.flush({ items: [FIRST], nextCursor: null, total: 1 });
      await fixture.whenStable();
      expect(el.querySelector('.suggestions-page__run-chip')).toBeNull();
    });
  });

  describe('reorder glide', () => {
    type Doc = { startViewTransition?: unknown };
    afterEach(() => {
      delete (document as Doc).startViewTransition;
      delete (window as { matchMedia?: unknown }).matchMedia;
    });

    function stubTransition() {
      const start = vi.fn((update: () => void) => {
        update();
        const done = Promise.resolve();
        return { ready: done, updateCallbackDone: done, finished: done };
      });
      (document as Doc).startViewTransition = start;
      return start;
    }

    async function reorder(ctx: Awaited<ReturnType<typeof loaded>>) {
      const third = buildItem({ id: 'c', title: 'Newly raised' });
      ctx.hub.updated.next(third);
      expectList(ctx.http).flush({ items: [third, FIRST, SECOND], nextCursor: null, total: 3 });
      await ctx.fixture.whenStable();
    }

    it('applies a refetch that changes the order inside a view transition', async () => {
      // Arrange
      const start = stubTransition();
      const ctx = await loaded();

      // Act
      await reorder(ctx);

      // Assert
      expect(start).toHaveBeenCalledOnce();
      expect(titles(ctx.el)).toEqual(['Newly raised', 'First by rank', 'Second by rank']);
    });

    it('sets the rows directly under reduced motion, and the new row enters', async () => {
      // Arrange
      const start = stubTransition();
      window.matchMedia = (() => ({ matches: true })) as unknown as typeof window.matchMedia;
      const ctx = await loaded();

      // Act
      await reorder(ctx);

      // Assert
      expect(start).not.toHaveBeenCalled();
      expect(titles(ctx.el)).toEqual(['Newly raised', 'First by rank', 'Second by rank']);
      expect(
        ctx.el.querySelector('[data-suggestion-id="c"]')?.classList.contains('suggestion-list__item--arrived'),
      ).toBe(true);
    });

    function reducedMotion(): void {
      window.matchMedia = (() => ({ matches: true })) as unknown as typeof window.matchMedia;
    }

    function movedRows(el: HTMLElement): string[] {
      return Array.from(el.querySelectorAll<HTMLElement>('.fd-board-moved')).map(
        (r) => r.dataset['suggestionId'] ?? '',
      );
    }

    async function swap(ctx: Awaited<ReturnType<typeof loaded>>) {
      ctx.hub.updated.next(buildItem({ id: 'c', title: 'Newly raised' }));
      expectList(ctx.http).flush({ items: [SECOND, FIRST], nextCursor: null, total: 2 });
      await ctx.fixture.whenStable();
    }

    it('fades in the rows that changed place when the reorder cannot glide', async () => {
      // Arrange
      stubTransition();
      reducedMotion();
      const ctx = await loaded();

      // Act
      await swap(ctx);

      // Assert
      expect(titles(ctx.el)).toEqual(['Second by rank', 'First by rank']);
      expect(movedRows(ctx.el).sort()).toEqual(['a', 'b']);
    });

    it('does not fade rows that only shifted below a new row', async () => {
      // Arrange
      stubTransition();
      reducedMotion();
      const ctx = await loaded();

      // Act
      await reorder(ctx);

      // Assert
      expect(movedRows(ctx.el)).toEqual([]);
    });

    it('drops the fade mark once the fade is done', async () => {
      // Arrange
      stubTransition();
      reducedMotion();
      const ctx = await loaded();
      await swap(ctx);

      // Act
      await foldDone(ctx.fixture);

      // Assert
      expect(movedRows(ctx.el)).toEqual([]);
    });

    it('marks no row as moved when the reorder glides', async () => {
      // Arrange
      stubTransition();
      const ctx = await loaded();

      // Act
      await swap(ctx);

      // Assert
      expect(movedRows(ctx.el)).toEqual([]);
    });

    it('names each row for the transition', async () => {
      // Act
      const { el } = await loaded();

      // Assert
      const row = el.querySelector<HTMLElement>('[data-suggestion-id="a"]')!;
      expect(row.style.viewTransitionName).toBe('fd-card-a');
    });
  });
});
