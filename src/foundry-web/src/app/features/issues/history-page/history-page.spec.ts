import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { provideLocationMocks } from '@angular/common/testing';
import { provideRouter, Router } from '@angular/router';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { HistoryPageComponent } from './history-page';
import { IssueService } from '../issue.service';
import { IssueSignalRService } from '../../../core/services/issue-signalr.service';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { FakeHubTransport, provideFakeHubs } from '../../../core/testing/fake-hub-transport';
import { IssueSummary } from '../issue.model';

// Hub handlers register here, so a test can push an IssueUpdated event to every listener.
let hubHandlers: { method: string; handler: (summary: IssueSummary) => void }[] = [];

function pushHubEvent(method: string, summary: IssueSummary): void {
  hubHandlers.filter((h) => h.method === method).forEach((h) => h.handler(summary));
}

const mockIssueSignalRService = {
  on: (method: string, handler: (summary: IssueSummary) => void) => {
    hubHandlers.push({ method, handler });
  },
  onReconnected: () => {},
  connectionStatus: () => 'connected',
};

const completed: IssueSummary = {
  id: 'abc123',
  issueNumber: 42,
  title: 'Enable dark mode',
  state: 'completed',
  repositorySlug: 'owner/repo',
  providerType: 'github',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/owner/repo/issues/42',
  pullRequestUrl: 'https://github.com/owner/repo/pull/7',
  stage: 'done',
  needsAction: false,
  awaitsDispatch: false,
  waitsOnBlockers: false,
  runKind: null,
  repositoryId: 'repo-1',
  enteredStateAt: '2026-01-01T00:00:00Z',
  round: 1,
};

/** A workers hub whose current activity is empty, as the issue page's post-mortem section loads it. */
function workersHubWithNoActivity(): FakeHubTransport {
  const hub = new FakeHubTransport();
  hub.invokeResult = () => Promise.resolve({ workerActivities: [], agentActivities: [] });
  return hub;
}

function setup() {
  hubHandlers = [];
  TestBed.configureTestingModule({
    imports: [HistoryPageComponent],
    providers: [
      IssueService,
      provideHttpClient(),
      provideHttpClientTesting(),
      provideRouter([{ path: 'issues/:id', children: [] }]),
      provideLocationMocks(),
      { provide: IssueSignalRService, useValue: mockIssueSignalRService },
      WorkerSignalRService,
      provideFakeHubs({ workers: workersHubWithNoActivity() }),
      { provide: SettingsService, useValue: { settings: signal(null), loadSettings: () => Promise.resolve() } },
    ],
  });
  const fixture = TestBed.createComponent(HistoryPageComponent);
  const httpMock = TestBed.inject(HttpTestingController);
  document.body.appendChild(fixture.nativeElement);
  return { fixture, httpMock, el: fixture.nativeElement as HTMLElement };
}

function isResolvedPage(req: { url: string; params: { getAll(name: string): string[] | null; has(name: string): boolean } }): boolean {
  return req.url === '/api/issues' && (req.params.getAll('states') ?? []).includes('completed');
}

function expectResolvedPage(httpMock: HttpTestingController): TestRequest {
  return httpMock.expectOne((r) => isResolvedPage(r) && !r.params.has('cursor'));
}

async function render(fixture: { detectChanges: () => void; whenStable: () => Promise<unknown> }): Promise<void> {
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
}

/** Opens the page and answers its first resolved page with `items`. */
async function openWith(items: IssueSummary[], nextCursor: string | null = null) {
  const ctx = setup();
  ctx.fixture.detectChanges();
  expectResolvedPage(ctx.httpMock).flush({ items, nextCursor });
  await render(ctx.fixture);
  return ctx;
}

function announcer(el: HTMLElement): string {
  return el.querySelector('.history-page__announcer')?.textContent?.trim() ?? '';
}

describe('HistoryPageComponent', () => {
  afterEach(() => {
    const httpMock = TestBed.inject(HttpTestingController);
    // The page loads the configured repositories beside the issues; most tests have none.
    httpMock.match('/api/accounts').forEach((r) => r.flush([]));
    httpMock.verify();
    document.body.innerHTML = '';
  });

  describe('frame', () => {
    it('is a section labelled by the History heading', async () => {
      // Act
      const { el } = await openWith([]);

      // Assert
      const root = el.querySelector('section.history-page')!;
      expect(root.getAttribute('aria-labelledby')).toBe('history-heading');
      const h1 = el.querySelector('h1#history-heading')!;
      expect(h1.textContent?.trim()).toBe('History');
      expect(h1.getAttribute('tabindex')).toBe('-1');
      expect(el.querySelector('main')).toBeNull();
    });

    it('describes the page in a lead line', async () => {
      // Act
      const { el } = await openWith([]);

      // Assert
      expect(el.querySelector('.history-page__lead')?.textContent?.trim()).toBe(
        'Issues Foundry has completed, most recent first.',
      );
    });

    it('leaves the header without links, since the navbar links the Board', async () => {
      // Act
      const { el } = await openWith([]);

      // Assert
      const header = el.querySelector('.history-page__header');
      expect(header).not.toBeNull();
      expect(header?.querySelector('a')).toBeNull();
    });

    it('leaves run totals to the Statistics page and reads none', async () => {
      // Act
      const { el, httpMock } = await openWith([]);

      // Assert
      expect(el.querySelector('fd-run-stats-bar')).toBeNull();
      httpMock.expectNone((r) => r.url === '/api/workers/run-totals');
    });

    it('heads the resolved list with an h2 below the h1', async () => {
      // Act
      const { el } = await openWith([]);

      // Assert
      const region = el.querySelector('section.history-page__resolved')!;
      expect(region.getAttribute('aria-labelledby')).toBe('resolved-heading');
      const h2 = region.querySelector('h2#resolved-heading')!;
      expect(h2.textContent?.trim()).toBe('Completed issues');
      expect(h2.getAttribute('tabindex')).toBe('-1');
    });

    it('shows no active groups, group filter or dispatch controls', async () => {
      // Act
      const { el } = await openWith([completed]);

      // Assert
      expect(el.querySelector('fd-issue-group-filter')).toBeNull();
      expect(el.querySelector('fd-dispatch-controls')).toBeNull();
      expect(el.querySelector('[data-group]')).toBeNull();
      expect(el.querySelectorAll('h2').length).toBe(1);
    });

    it('does not load the active issues', async () => {
      // Act
      const { httpMock } = await openWith([]);

      // Assert
      httpMock.expectNone((r) => r.url === '/api/issues' && !r.params.has('states'));
      httpMock.expectNone('/api/issues/counts');
    });
  });

  describe('loading', () => {
    it('shows five row skeletons in a busy status region while the first page loads', () => {
      // Arrange
      const { fixture, httpMock, el } = setup();

      // Act
      fixture.detectChanges();

      // Assert
      const wrapper = el.querySelector('fd-skeleton [role="status"]')!;
      expect(wrapper.getAttribute('role')).toBe('status');
      expect(wrapper.getAttribute('aria-busy')).toBe('true');
      expect(wrapper.querySelector('.sr-only')?.textContent?.trim()).toBe('Loading resolved issues…');
      expect(wrapper.querySelectorAll('.skeleton__item').length).toBe(5);
      expect(announcer(el)).toBe('Loading resolved issues…');

      expectResolvedPage(httpMock).flush({ items: [], nextCursor: null });
    });

    it('removes the skeletons once the first page arrives', async () => {
      // Act
      const { el } = await openWith([completed]);

      // Assert
      expect(el.querySelector('fd-skeleton')).toBeNull();
    });
  });

  describe('populated', () => {
    it('renders one card per resolved issue, newest first as served', async () => {
      // Arrange
      const older: IssueSummary = { ...completed, id: 'older', issueNumber: 41, title: 'Older' };

      // Act
      const { el } = await openWith([completed, older]);

      // Assert
      const ids = Array.from(el.querySelectorAll('.history-page__item')).map((i) => i.getAttribute('data-issue-id'));
      expect(ids).toEqual(['abc123', 'older']);
      expect(el.querySelectorAll('fd-board-row').length).toBe(2);
    });

    it('announces how many resolved issues loaded', async () => {
      // Act
      const { el } = await openWith([completed]);

      // Assert
      expect(announcer(el)).toBe('Loaded 1 resolved issue');
    });

    it('puts an issue that completes while the page is open at the top', async () => {
      // Arrange
      const { fixture, el } = await openWith([completed]);

      // Act
      pushHubEvent('IssueUpdated', { ...completed, id: 'fresh', issueNumber: 50, title: 'Just finished' });
      await render(fixture);

      // Assert
      const ids = Array.from(el.querySelectorAll('.history-page__item')).map((i) => i.getAttribute('data-issue-id'));
      expect(ids).toEqual(['fresh', 'abc123']);
    });
  });

  describe('empty', () => {
    it('says no issue has resolved yet, and announces it', async () => {
      // Act
      const { el } = await openWith([]);

      // Assert
      expect(el.querySelector('fd-empty-state h2')?.textContent).toBe('No completed issues yet');
      expect(el.querySelector('fd-empty-state p')?.textContent).toBe('Issues appear here once Foundry finishes them.');
      expect(announcer(el)).toBe('No completed issues yet. Issues appear here once Foundry finishes them.');
      expect(el.querySelector('.history-page__grid')).toBeNull();
    });
  });

  describe('error', () => {
    async function failedFirstPage() {
      const ctx = setup();
      ctx.fixture.detectChanges();
      expectResolvedPage(ctx.httpMock).flush('boom', { status: 500, statusText: 'Server Error' });
      await render(ctx.fixture);
      return ctx;
    }

    it('shows an alert with a Retry button when the first page fails', async () => {
      // Arrange
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);

      // Act
      const { el } = await failedFirstPage();

      // Assert
      const alert = el.querySelector('[role="alert"]')!;
      expect(alert.textContent).toContain("Couldn't load history.");
      expect(alert.querySelector('button')?.textContent?.trim()).toBe('Retry');
      expect(el.querySelector('fd-empty-state')).toBeNull();
      expect(announcer(el)).toBe('');
      expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/issues?states=completed' }));
    });

    it('fetches the first page again and focuses the list heading on Retry', async () => {
      // Arrange
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { fixture, httpMock, el } = await failedFirstPage();

      // Act
      el.querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
      await render(fixture);

      // Assert
      expect(document.activeElement).toBe(el.querySelector('#resolved-heading'));
      expectResolvedPage(httpMock).flush({ items: [completed], nextCursor: null });
      await render(fixture);
      expect(el.querySelectorAll('fd-board-row').length).toBe(1);
      expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/issues?states=completed' }));
    });
  });

  describe('load more', () => {
    it('offers Load more while another page exists', async () => {
      // Act
      const { el } = await openWith([completed], 'cursor-1');

      // Assert
      expect(el.querySelector('.history-page__load-more')?.textContent?.trim()).toBe('Load more');
    });

    it('hides Load more on the last page', async () => {
      // Act
      const { el } = await openWith([completed], null);

      // Assert
      expect(el.querySelector('.history-page__load-more')).toBeNull();
    });

    it('disables the button while the next page loads, and announces the added issues', async () => {
      // Arrange
      const { fixture, httpMock, el } = await openWith([completed], 'cursor-1');

      // Act
      el.querySelector<HTMLButtonElement>('.history-page__load-more')!.click();
      await render(fixture);

      // Assert
      const button = el.querySelector<HTMLButtonElement>('.history-page__load-more')!;
      expect(button.disabled).toBe(true);
      expect(button.querySelector('.sr-only')?.textContent?.trim()).toBe('Loading more resolved issues…');

      httpMock
        .expectOne((r) => isResolvedPage(r) && r.params.get('cursor') === 'cursor-1')
        .flush({ items: [{ ...completed, id: 'p2a' }, { ...completed, id: 'p2b' }], nextCursor: null });
      await render(fixture);
      expect(el.querySelectorAll('fd-board-row').length).toBe(3);
      expect(announcer(el)).toBe('Loaded 2 more resolved issues (3 total)');
    });

    it('keeps the loaded cards and offers Retry when the next page fails, which focuses the list heading', async () => {
      // Arrange
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const { fixture, httpMock, el } = await openWith([completed], 'cursor-1');
      el.querySelector<HTMLButtonElement>('.history-page__load-more')!.click();
      httpMock
        .expectOne((r) => isResolvedPage(r) && r.params.get('cursor') === 'cursor-1')
        .flush('boom', { status: 500, statusText: 'Server Error' });
      await render(fixture);

      // Act
      const row = el.querySelector('.history-page__load-more-error [role="alert"]')!;
      expect(row.textContent).toContain("Couldn't load more issues.");
      expect(el.querySelectorAll('fd-board-row').length).toBe(1);
      row.querySelector<HTMLButtonElement>('button')!.click();
      await render(fixture);

      // Assert
      expect(document.activeElement).toBe(el.querySelector('#resolved-heading'));
      httpMock
        .expectOne((r) => isResolvedPage(r) && r.params.get('cursor') === 'cursor-1')
        .flush({ items: [], nextCursor: null });
      expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500, url: '/api/issues?states=completed&cursor=cursor-1' }));
    });
  });

  describe('repository filter', () => {
    const other: IssueSummary = { ...completed, id: 'other-1', repositoryId: 'repo-2', repositorySlug: 'acme/docs' };

    function select(el: HTMLElement): HTMLSelectElement {
      return el.querySelector<HTMLSelectElement>('select.history-page__select')!;
    }

    async function choose(ctx: Awaited<ReturnType<typeof openWith>>, id: string) {
      const s = select(ctx.el);
      s.value = id;
      s.dispatchEvent(new Event('change'));
      await render(ctx.fixture);
    }

    it('lists All repositories first, then the slugs of loaded rows alphabetically', async () => {
      const { el } = await openWith([completed, other]);

      expect(el.querySelector('label[for="history-repository-filter"]')?.textContent?.trim()).toBe('Repository');
      expect(Array.from(select(el).options).map((o) => o.textContent?.trim())).toEqual([
        'All repositories',
        'acme/docs',
        'owner/repo',
      ]);
      expect(select(el).selectedOptions[0].value).toBe('');
    });

    it('reloads from the first page with repositoryId and keeps it on Load more', async () => {
      const ctx = await openWith([completed, other], 'c1');

      await choose(ctx, 'repo-2');
      ctx.httpMock
        .expectOne((r) => isResolvedPage(r) && !r.params.has('cursor') && r.params.get('repositoryId') === 'repo-2')
        .flush({ items: [other], nextCursor: 'c2' });
      await render(ctx.fixture);
      ctx.el.querySelector<HTMLButtonElement>('.history-page__load-more')!.click();

      ctx.httpMock
        .expectOne((r) => r.params.get('cursor') === 'c2' && r.params.get('repositoryId') === 'repo-2')
        .flush({ items: [], nextCursor: null });
      expect(ctx.el.querySelectorAll('fd-board-row').length).toBe(1);
    });

    it('announces how many issues loaded after the filter changes', async () => {
      const ctx = await openWith([completed, other]);

      await choose(ctx, 'repo-2');
      ctx.httpMock.expectOne((r) => r.params.get('repositoryId') === 'repo-2').flush({ items: [other], nextCursor: null });
      await render(ctx.fixture);

      expect(announcer(ctx.el)).toBe('Loaded 1 resolved issue');
    });

    it('keeps the filter when the page is opened again', async () => {
      const ctx = await openWith([completed, other]);
      await choose(ctx, 'repo-2');
      ctx.httpMock.expectOne((r) => r.params.get('repositoryId') === 'repo-2').flush({ items: [other], nextCursor: null });
      await render(ctx.fixture);
      ctx.fixture.destroy();

      const again = TestBed.createComponent(HistoryPageComponent);
      document.body.appendChild(again.nativeElement);
      await render(again);

      expect(select(again.nativeElement).value).toBe('repo-2');
      expect(again.nativeElement.querySelectorAll('fd-board-row').length).toBe(1);
    });

    it('adds a live completion of the chosen repository and ignores another one', async () => {
      const ctx = await openWith([completed, other]);
      await choose(ctx, 'repo-2');
      ctx.httpMock.expectOne((r) => r.params.get('repositoryId') === 'repo-2').flush({ items: [other], nextCursor: null });
      await render(ctx.fixture);

      pushHubEvent('IssueUpdated', { ...completed, id: 'live-1' });
      pushHubEvent('IssueUpdated', { ...other, id: 'live-2' });
      await render(ctx.fixture);

      expect(Array.from(ctx.el.querySelectorAll('li[data-issue-id]')).map((e) => e.getAttribute('data-issue-id'))).toEqual([
        'live-2',
        'other-1',
      ]);
    });

    it('names the repository in the empty state and Show all repositories clears the filter', async () => {
      const ctx = await openWith([completed, other]);
      await choose(ctx, 'repo-2');
      ctx.httpMock.expectOne((r) => r.params.get('repositoryId') === 'repo-2').flush({ items: [], nextCursor: null });
      await render(ctx.fixture);

      expect(ctx.el.querySelector('.empty-state__title')?.textContent?.trim()).toBe('No completed issues in acme/docs');
      expect(announcer(ctx.el)).toBe('No completed issues in acme/docs');
      expect(select(ctx.el)).not.toBeNull();
      ctx.el.querySelector<HTMLButtonElement>('.history-page__show-all')!.click();

      ctx.httpMock.expectOne((r) => isResolvedPage(r) && !r.params.has('repositoryId')).flush({ items: [completed], nextCursor: null });
      await render(ctx.fixture);
      expect(select(ctx.el).value).toBe('');
    });

    it('adds the configured repositories, including one with no loaded rows', async () => {
      const ctx = setup();
      ctx.fixture.detectChanges();
      expectResolvedPage(ctx.httpMock).flush({ items: [completed], nextCursor: null });
      ctx.httpMock.expectOne('/api/accounts').flush([{ id: 'acc-1' }]);
      await ctx.fixture.whenStable();
      ctx.httpMock
        .expectOne((r) => r.url.includes('acc-1') && r.url.endsWith('/repositories'))
        .flush([{ id: 'repo-9', slug: 'acme/archive', position: 0 }]);
      await render(ctx.fixture);

      expect(Array.from(select(ctx.el).options).map((o) => o.textContent?.trim())).toEqual([
        'All repositories',
        'acme/archive',
        'owner/repo',
      ]);
    });

    it('offers the repositories of loaded rows and no error when the repository list fails', async () => {
      const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const ctx = setup();
      ctx.fixture.detectChanges();
      expectResolvedPage(ctx.httpMock).flush({ items: [completed], nextCursor: null });
      ctx.httpMock.expectOne('/api/accounts').flush('boom', { status: 500, statusText: 'Server Error' });
      await render(ctx.fixture);
      expect(consoleError).toHaveBeenCalled();

      expect(ctx.el.querySelector('[role="alert"]')).toBeNull();
      expect(Array.from(select(ctx.el).options).map((o) => o.textContent?.trim())).toEqual(['All repositories', 'owner/repo']);
    });
  });

  describe('search and outcome filters', () => {
    function search(el: HTMLElement): HTMLInputElement {
      return el.querySelector<HTMLInputElement>('input#history-search')!;
    }
    function outcome(el: HTMLElement): HTMLSelectElement {
      return el.querySelector<HTMLSelectElement>('select#history-outcome-filter')!;
    }
    function choose(control: HTMLSelectElement, value: string): void {
      control.value = value;
      control.dispatchEvent(new Event('change'));
    }
    function type(ctx: Awaited<ReturnType<typeof openWith>>, text: string): void {
      const input = search(ctx.el);
      input.value = text;
      input.dispatchEvent(new Event('input'));
    }
    function reloadWith(ctx: Awaited<ReturnType<typeof openWith>>, query: Record<string, string>, items: IssueSummary[], next: string | null = null) {
      ctx.httpMock
        .expectOne(
          (r) =>
            isResolvedPage(r) &&
            !r.params.has('cursor') &&
            Object.entries(query).every(([k, v]) => r.params.get(k) === v),
        )
        .flush({ items, nextCursor: next });
    }

    beforeEach(() => {
      vi.useFakeTimers();
    });
    afterEach(() => {
      vi.useRealTimers();
    });

    it('labels a Search field "Title or number" and an Outcome select with All, Merged and Closed', async () => {
      const { el } = await openWith([completed]);

      expect(el.querySelector('label[for="history-search"]')?.textContent?.trim()).toBe('Search');
      expect(search(el).placeholder).toBe('Title or number');
      expect(el.querySelector('label[for="history-outcome-filter"]')?.textContent?.trim()).toBe('Outcome');
      expect(Array.from(outcome(el).options).map((o) => o.textContent?.trim())).toEqual(['All', 'Merged', 'Closed']);
    });

    it('stops typing at the 200 characters the server accepts', async () => {
      const { el } = await openWith([completed]);

      expect(search(el).maxLength).toBe(200);
    });

    it('reloads 300 ms after the last keystroke, sending the trimmed text', async () => {
      const ctx = await openWith([completed]);

      type(ctx, 're');
      vi.advanceTimersByTime(299);
      type(ctx, ' retry ');
      vi.advanceTimersByTime(299);
      ctx.httpMock.expectNone((r) => r.params.has('search'));
      vi.advanceTimersByTime(1);

      reloadWith(ctx, { search: 'retry' }, [completed]);
    });

    it('reloads at once on Enter', async () => {
      const ctx = await openWith([completed]);

      type(ctx, '42');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));

      reloadWith(ctx, { search: '42' }, [completed]);
      vi.advanceTimersByTime(300);
      ctx.httpMock.expectNone((r) => isResolvedPage(r));
    });

    it('shows everything again when the field is cleared', async () => {
      const ctx = await openWith([completed]);
      type(ctx, 'retry');
      vi.advanceTimersByTime(300);
      reloadWith(ctx, { search: 'retry' }, []);

      type(ctx, '');
      vi.advanceTimersByTime(300);

      ctx.httpMock.expectOne((r) => isResolvedPage(r) && !r.params.has('search')).flush({ items: [completed], nextCursor: null });
    });

    it('sends merged for Merged and Closed and nothing for All', async () => {
      const ctx = await openWith([completed]);

      outcome(ctx.el).value = 'merged';
      outcome(ctx.el).dispatchEvent(new Event('change'));
      reloadWith(ctx, { merged: 'true' }, [completed]);
      outcome(ctx.el).value = 'closed';
      outcome(ctx.el).dispatchEvent(new Event('change'));
      reloadWith(ctx, { merged: 'false' }, [completed]);
      outcome(ctx.el).value = 'all';
      outcome(ctx.el).dispatchEvent(new Event('change'));

      ctx.httpMock.expectOne((r) => isResolvedPage(r) && !r.params.has('merged')).flush({ items: [completed], nextCursor: null });
    });

    it('combines the filters and keeps them on Load more and Retry', async () => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const ctx = await openWith([completed]);
      outcome(ctx.el).value = 'merged';
      outcome(ctx.el).dispatchEvent(new Event('change'));
      reloadWith(ctx, { merged: 'true' }, [completed]);
      type(ctx, 'dark');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      reloadWith(ctx, { merged: 'true', search: 'dark' }, [completed], 'c1');
      await render(ctx.fixture);

      ctx.el.querySelector<HTMLButtonElement>('.history-page__load-more')!.click();
      ctx.httpMock
        .expectOne((r) => r.params.get('cursor') === 'c1' && r.params.get('merged') === 'true' && r.params.get('search') === 'dark')
        .flush('boom', { status: 500, statusText: 'err' });
      await render(ctx.fixture);
      ctx.el.querySelector<HTMLButtonElement>('.history-page__load-more-error button')!.click();

      ctx.httpMock
        .expectOne((r) => r.params.get('cursor') === 'c1' && r.params.get('merged') === 'true' && r.params.get('search') === 'dark')
        .flush({ items: [], nextCursor: null });
    });

    it('combines the repository with search and outcome, and Retry of a failed first page keeps all three', async () => {
      vi.spyOn(console, 'error').mockImplementation(() => undefined);
      const ctx = await openWith([completed]);
      choose(ctx.el.querySelector<HTMLSelectElement>('select#history-repository-filter')!, 'repo-1');
      reloadWith(ctx, { repositoryId: 'repo-1' }, [completed]);
      choose(outcome(ctx.el), 'closed');
      reloadWith(ctx, { repositoryId: 'repo-1', merged: 'false' }, [completed]);
      type(ctx, 'dark');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      expectResolvedPage(ctx.httpMock).flush('boom', { status: 500, statusText: 'err' });
      await render(ctx.fixture);

      ctx.el.querySelector<HTMLButtonElement>('fd-load-error button')!.click();

      reloadWith(ctx, { repositoryId: 'repo-1', merged: 'false', search: 'dark' }, [completed]);
    });

    it('adds a live completion only when it matches every filter', async () => {
      const ctx = await openWith([completed]);
      outcome(ctx.el).value = 'merged';
      outcome(ctx.el).dispatchEvent(new Event('change'));
      reloadWith(ctx, { merged: 'true' }, [completed]);
      type(ctx, 'dark');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      reloadWith(ctx, { search: 'dark' }, [completed]);
      await render(ctx.fixture);

      pushHubEvent('IssueUpdated', { ...completed, id: 'hit', title: 'Dark DARK', pullRequestMerged: true });
      pushHubEvent('IssueUpdated', { ...completed, id: 'closed', title: 'dark', pullRequestMerged: false });
      pushHubEvent('IssueUpdated', { ...completed, id: 'off-topic', title: 'light', issueNumber: 5, pullRequestMerged: true });
      await render(ctx.fixture);

      expect(Array.from(ctx.el.querySelectorAll('li[data-issue-id]')).map((e) => e.getAttribute('data-issue-id'))).toEqual([
        'hit',
        'abc123',
      ]);
    });

    it('says No completed issues match, and Clear filters resets search, outcome and repository', async () => {
      const ctx = await openWith([completed]);
      const repository = ctx.el.querySelector<HTMLSelectElement>('select#history-repository-filter')!;
      choose(repository, 'repo-1');
      reloadWith(ctx, { repositoryId: 'repo-1' }, [completed]);
      choose(outcome(ctx.el), 'merged');
      reloadWith(ctx, { repositoryId: 'repo-1', merged: 'true' }, [completed]);
      type(ctx, 'zzz');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      reloadWith(ctx, { repositoryId: 'repo-1', merged: 'true', search: 'zzz' }, []);
      await render(ctx.fixture);

      expect(ctx.el.querySelector('.empty-state__title')?.textContent?.trim()).toBe('No completed issues match');
      expect(announcer(ctx.el)).toBe('No completed issues match');
      ctx.el.querySelector<HTMLButtonElement>('.history-page__show-all')!.click();

      ctx.httpMock
        .expectOne((r) => isResolvedPage(r) && !r.params.has('search') && !r.params.has('merged') && !r.params.has('repositoryId'))
        .flush({ items: [completed], nextCursor: null });
      await render(ctx.fixture);
      expect(search(ctx.el).value).toBe('');
      expect(outcome(ctx.el).value).toBe('all');
      expect(repository.value).toBe('');
    });

    it('keeps all filters when the page is opened again', async () => {
      const ctx = await openWith([completed]);
      outcome(ctx.el).value = 'closed';
      outcome(ctx.el).dispatchEvent(new Event('change'));
      reloadWith(ctx, { merged: 'false' }, [completed]);
      type(ctx, 'dark');
      search(ctx.el).dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter' }));
      reloadWith(ctx, { merged: 'false', search: 'dark' }, [completed]);
      await render(ctx.fixture);
      ctx.fixture.destroy();

      const again = TestBed.createComponent(HistoryPageComponent);
      document.body.appendChild(again.nativeElement);
      await render(again);

      expect(search(again.nativeElement).value).toBe('dark');
      expect(outcome(again.nativeElement).value).toBe('closed');
      expect(again.nativeElement.querySelectorAll('fd-board-row').length).toBe(1);
    });
  });

  describe('row', () => {
    const lifecycle = (post: 'skipped' | 'failed' | 'done') => [
      { step: 'merge', actor: 'code', status: 'done', phase: null },
      { step: 'done', actor: 'code', status: 'done', phase: null },
      { step: 'postmortem', actor: 'claude', status: post === 'done' ? 'done' : post === 'skipped' ? 'skipped' : 'current', phase: post === 'failed' ? 'failed' : null },
    ] as IssueSummary['lifecycle'];

    it('leads with Merged in the ready tone for a merged pull request', async () => {
      const { el } = await openWith([{ ...completed, pullRequestMerged: true, lifecycle: lifecycle('done') }]);
      const lead = el.querySelector('.history-page__lead-tag')!;
      expect(lead.textContent?.trim()).toBe('Merged');
      expect(lead.getAttribute('data-tone')).toBe('ready');
      expect(el.querySelector('fd-lifecycle-bar')).not.toBeNull();
      expect(el.querySelector('.board-row__why')?.textContent?.trim()).toBe('');
    });

    it.each([false, null])('leads with Closed in the neutral tone when pullRequestMerged is %s', async (merged) => {
      const { el } = await openWith([{ ...completed, pullRequestMerged: merged }]);
      const lead = el.querySelector('.history-page__lead-tag')!;
      expect(lead.textContent?.trim()).toBe('Closed');
      expect(lead.getAttribute('data-tone')).toBe('neutral');
    });

    it('shows line 2 only when the post-mortem failed', async () => {
      const { el } = await openWith([
        { ...completed, postmortemFailureCategory: 'infrastructure', lifecycle: lifecycle('failed') },
      ]);
      expect(el.querySelector('.history-page__failure')?.textContent).toContain('Post-mortem failed: ');
    });

    it('shows no line 2 for a skipped post-mortem', async () => {
      const { el } = await openWith([{ ...completed, lifecycle: lifecycle('skipped') }]);
      expect(el.querySelector('.history-page__failure')).toBeNull();
    });

    it('has no pull request or issue links', async () => {
      const { el } = await openWith([completed]);
      expect(el.querySelector('.history-page__item a[href*="github.com"]')).toBeNull();
    });
  });

  describe('rows', () => {
    it("links a resolved row to its issue's page, leading back to History", async () => {
      // Arrange
      const { fixture, el } = await openWith([completed]);
      const link = el.querySelector<HTMLAnchorElement>('[data-issue-id="abc123"] a.board-row__title')!;

      // Act
      link.click();
      await render(fixture);

      // Assert
      expect(link.getAttribute('href')).toBe('/issues/abc123');
      const router = TestBed.inject(Router);
      expect(router.url).toBe('/issues/abc123');
      expect(router.lastSuccessfulNavigation()?.extras.state).toEqual({ origin: 'history' });
      expect(el.querySelector('fd-side-sheet, [role="dialog"]')).toBeNull();
    });

    it('keeps the loaded pages when it opens again, so Back can restore its scroll', async () => {
      // Arrange
      const first = await openWith([completed]);
      first.fixture.destroy();

      // Act
      const again = TestBed.createComponent(HistoryPageComponent);
      again.detectChanges();
      await render(again);

      // Assert
      first.httpMock.expectNone((r) => isResolvedPage(r));
      expect((again.nativeElement as HTMLElement).querySelector('[data-issue-id="abc123"]')).not.toBeNull();
    });
  });
});
