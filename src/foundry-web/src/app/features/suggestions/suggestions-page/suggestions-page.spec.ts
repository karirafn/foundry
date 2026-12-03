import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { NEVER } from 'rxjs';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { AuditScheduleService } from '../audit-strip/audit-schedule.service';
import { SuggestionsPageComponent } from './suggestions-page';
import { AccountService } from '../../settings/accounts/account.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { SuggestionListItem, SuggestionPage } from '../suggestion.model';
import { buildDetail, buildItem } from '../testing/suggestion.fixture';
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

function setup() {
  const hub = new FakeSuggestionSignalR();
  TestBed.configureTestingModule({
    imports: [SuggestionsPageComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeSuggestionSignalR(hub),
      // The audit strip's sources; its behaviour is covered by its own spec.
      { provide: AuditScheduleService, useValue: { schedule: () => NEVER, runNow: () => NEVER } },
      { provide: SettingsService, useValue: { settings: signal({ selfImprovementEnabled: true }) } },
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
  return { fixture, http, hub, el: fixture.nativeElement as HTMLElement };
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

function titles(el: HTMLElement): string[] {
  return Array.from(el.querySelectorAll('.suggestion-row__title')).map((t) => t.textContent ?? '');
}

function announcer(el: HTMLElement): string {
  return el.querySelector('.suggestions-page__announcer')?.textContent ?? '';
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
    expectList(http).flush({ items: [], nextCursor: null });
  });

  it('shows the rows in the order the server ranked them', async () => {
    // Act
    const { el } = await loaded([SECOND, FIRST]);

    // Assert
    expect(titles(el)).toEqual(['Second by rank', 'First by rank']);
    expect(announcer(el)).toBe('Loaded 2 suggestions');
  });

  it('shows the empty message when there are no suggestions', async () => {
    // Act
    const { el } = await loaded([]);

    // Assert
    expect(el.querySelector('.suggestions-page__empty')?.textContent).toContain(
      'No suggestions yet',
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
    expectList(http).flush({ items: [FIRST], nextCursor: null });
    await fixture.whenStable();

    // Assert
    expect(titles(el)).toEqual(['First by rank']);
  });

  it('sends one state for a state filter, and both withdrawn and stale for that view', async () => {
    // Arrange
    const { fixture, http, el } = await loaded();

    // Act
    select(el, 'suggestion-state-filter', 'dismissed');
    const dismissed = expectList(http);
    dismissed.flush({ items: [], nextCursor: null });
    select(el, 'suggestion-state-filter', 'withdrawn_stale');
    const withdrawn = expectList(http);
    withdrawn.flush({
      items: [buildItem({ state: 'stale', stateReason: 'Not seen for 90 days' })],
      nextCursor: null,
    });
    await fixture.whenStable();

    // Assert
    expect(dismissed.request.params.getAll('state')).toEqual(['dismissed']);
    expect(withdrawn.request.params.getAll('state')).toEqual(['withdrawn', 'stale']);
    expect(el.querySelector('.suggestion-row__reason')?.textContent?.trim()).toBe('Not seen for 90 days');
  });

  it('offers All, Foundry and each monitored repository as targets', async () => {
    // Arrange
    const { fixture, http, el } = await loaded();
    const options = Array.from(el.querySelectorAll('#suggestion-target-filter option')).map(
      (o) => o.textContent?.trim(),
    );

    // Act
    select(el, 'suggestion-target-filter', 'repo-1');
    const req = expectList(http);
    req.flush({ items: [SECOND], nextCursor: null });
    await fixture.whenStable();

    // Assert
    expect(options).toEqual(['All', 'Foundry', 'acme/api']);
    expect(req.request.params.get('target')).toBe('repo-1');
    expect(req.request.params.has('state')).toBe(false);
  });

  it('shows the audit status strip above the filters', async () => {
    // Act
    const { el } = await loaded();

    // Assert
    const strip = el.querySelector('fd-audit-strip')!;
    const filters = el.querySelector('.suggestions-page__filters')!;
    expect(strip.compareDocumentPosition(filters) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(strip.querySelector('section')?.getAttribute('aria-labelledby')).toBe('audit-strip-heading');
  });

  it('labels both filters', async () => {
    // Act
    const { el } = await loaded();

    // Assert
    expect(el.querySelector('label[for="suggestion-state-filter"]')?.textContent?.trim()).toBe('State');
    expect(el.querySelector('label[for="suggestion-target-filter"]')?.textContent?.trim()).toBe('Target');
  });

  it('loads more with the cursor and appends the rows', async () => {
    // Arrange
    const { fixture, http, el } = await loaded([FIRST], 'next-1');

    // Act
    el.querySelector<HTMLButtonElement>('.suggestions-page__load-more')!.click();
    const req = expectList(http);
    req.flush({ items: [SECOND], nextCursor: null });
    await fixture.whenStable();

    // Assert
    expect(req.request.params.get('cursor')).toBe('next-1');
    expect(titles(el)).toEqual(['First by rank', 'Second by rank']);
    expect(el.querySelector('.suggestions-page__load-more')).toBeNull();
    expect(announcer(el)).toBe('Loaded 1 more suggestion (2 total)');
  });

  it('replaces an updated row in place and announces its new state', async () => {
    // Arrange
    const { fixture, hub, el } = await loaded();

    // Act
    hub.updated.next({ ...FIRST, state: 'issue_created' });
    await fixture.whenStable();

    // Assert
    expect(titles(el)).toEqual(['First by rank', 'Second by rank']);
    expect(el.querySelector('[data-suggestion-id="a"]')?.textContent).toContain('Issue created');
    expect(announcer(el)).toBe('Suggestion "First by rank" is now issue created');
  });

  it('removes an updated row that no longer matches the state filter', async () => {
    // Arrange
    const { fixture, http, hub, el } = await loaded();
    select(el, 'suggestion-state-filter', 'open');
    expectList(http).flush({ items: [FIRST, SECOND], nextCursor: null });
    await fixture.whenStable();

    // Act
    hub.updated.next({ ...FIRST, state: 'dismissed' });
    await fixture.whenStable();

    // Assert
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
    req.flush({ items: [third, FIRST, SECOND], nextCursor: null });
    await fixture.whenStable();

    // Assert
    expect(req.request.params.get('limit')).toBe('50');
    expect(req.request.params.has('cursor')).toBe(false);
    expect(titles(el)).toEqual(['Newly raised', 'First by rank', 'Second by rank']);
  });

  it('ignores a new suggestion that does not match the filters', async () => {
    // Arrange
    const { fixture, http, hub, el } = await loaded();
    select(el, 'suggestion-target-filter', 'foundry');
    expectList(http).flush({ items: [FIRST], nextCursor: null });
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
    expectList(http).flush({ items: [FIRST], nextCursor: null });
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
    const { fixture, http, el } = await loaded();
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
});
