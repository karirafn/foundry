import { TestBed } from '@angular/core/testing';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { vi } from 'vitest';
import { App } from '../../app';
import { appConfig } from '../../app.config';
import { FakeBrowserLocation, provideFakeBrowserLocation } from '../testing/fake-browser-location';
import { MOCK_PROVIDERS } from './mock-providers.mock';
import { MOCK_ISSUE_WITH_ACTIONS_ID } from './mock-fixtures';

const text = (node: Element | null | undefined) => node?.textContent?.replace(/\s+/g, ' ').trim() ?? '';

/** Polls until `find` returns a node; the loading scenario never settles, so `whenStable` cannot be awaited. */
async function waitFor<T>(render: () => void, find: () => T | null): Promise<T> {
  for (let attempt = 0; attempt < 200; attempt++) {
    render();
    const found = find();
    if (found !== null) {
      return found;
    }
    await new Promise((resolve) => setTimeout(resolve, 5));
  }
  throw new Error('The expected element never rendered.');
}

/** Boots the app as `ng serve --configuration mock` does: the app's own providers, then the mock ones. */
async function serveMock(url: string) {
  const [path, query = ''] = url.split('?');
  TestBed.configureTestingModule({
    providers: [
      ...appConfig.providers,
      ...MOCK_PROVIDERS,
      provideFakeBrowserLocation(new FakeBrowserLocation(path, query === '' ? '' : `?${query}`)),
    ],
  });
  await TestBed.compileComponents();
  const fixture = TestBed.createComponent(App);
  document.body.appendChild(fixture.nativeElement);
  void TestBed.inject(Router).navigateByUrl(url);
  const host = fixture.nativeElement as HTMLElement;
  const render = () => fixture.detectChanges();
  return { host, render, find: <T>(locate: () => T | null) => waitFor(render, locate) };
}

describe('Mock mode', () => {
  afterEach(() => {
    TestBed.resetTestingModule();
    document.body.innerHTML = '';
  });

  it('renders the populated board with no backend', async () => {
    // Act
    const { host, find } = await serveMock('/');
    await find(() => (host.querySelectorAll('.board-row').length > 0 ? true : null));

    // Assert
    const titles = [...host.querySelectorAll('.board-row__title')].map((row) => text(row));
    expect(titles).toContain('Retry failed webhook deliveries with backoff');
    expect(titles).toContain('Show queue position on the issue page');
    expect(titles.length).toBeGreaterThanOrEqual(5);
  });

  it('shows the action buttons on the issue page of the issue with actions', async () => {
    // Act
    const { host, find } = await serveMock(`/issues/${MOCK_ISSUE_WITH_ACTIONS_ID}`);
    const actions = await find(() => host.querySelector('fd-pane-actions .pane-actions'));

    // Assert
    const labels = [...actions.querySelectorAll('button')].map((button) => text(button));
    expect(labels).toEqual(['Retry triage', 'Skip triage']);
  });

  it('lists resolved issues on History', async () => {
    // Act
    const { host, find } = await serveMock('/issues');
    await find(() => (text(host.querySelector('fd-history-page')).includes('Add a dark theme toggle') ? true : null));

    // Assert
    expect(text(host.querySelector('fd-history-page'))).toContain('Paginate the audit log');
  });

  it.each([
    { query: 'merged=false', titles: ['Drop the retired export endpoint'] },
    { query: 'merged=true&search=RETRY', titles: ['Document the webhook retry policy'] },
    { query: 'merged=false&search=retry', titles: [] },
  ])('filters resolved issues by $query', async ({ query, titles }) => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [...appConfig.providers, ...MOCK_PROVIDERS, provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in'))],
    });

    // Act
    const page = await firstValueFrom(
      TestBed.inject(HttpClient).get<{ items: { title: string }[] }>('/api/issues', { params: new HttpParams({ fromString: `states=completed&${query}` }) }),
    );

    // Assert
    expect(page.items.map((i) => i.title)).toEqual(titles);
  });

  it('shows the empty board for the empty scenario', async () => {
    // Act
    const { host, find } = await serveMock('/?mock=empty');
    const empty = await find(() => host.querySelector('fd-board-page fd-empty-state'));

    // Assert
    expect(text(empty)).toContain('Nothing in flight');
  });

  it('keeps the board loading for the loading scenario', async () => {
    // Act
    const { host, find } = await serveMock('/?mock=loading');
    const skeleton = await find(() => host.querySelector('fd-board-page fd-skeleton'));

    // Assert
    expect(skeleton).not.toBeNull();
    expect(host.querySelector('.board-row')).toBeNull();
  });

  it('shows the load error for the error scenario', async () => {
    // Arrange
    const error = vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    const { host, find } = await serveMock('/?mock=error');
    const loadError = await find(() => host.querySelector('fd-board-page fd-load-error'));

    // Assert
    expect(text(loadError)).toContain("Couldn't load the board.");
    expect(error).toHaveBeenCalled();
  });

  it('answers an /api request it has no fixture for with a 404 and a warning naming the URL', async () => {
    // Arrange
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});
    TestBed.configureTestingModule({
      providers: [...appConfig.providers, ...MOCK_PROVIDERS, provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in'))],
    });

    // Act
    const failure = await firstValueFrom(TestBed.inject(HttpClient).get('/api/not-mocked')).catch((err: unknown) => err);

    // Assert
    expect(failure).toMatchObject({ status: 404 });
    expect(warn).toHaveBeenCalledWith(expect.stringContaining('GET /api/not-mocked'));
  });

  it('lists the fixture repository on repository settings and logs no error', async () => {
    // Arrange
    const error = vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    const { host, find } = await serveMock('/settings/repositories');
    await find(() => (text(host).includes('acme/webhooks') ? true : null));

    // Assert
    expect(error).not.toHaveBeenCalled();
  });

  it('answers the unclaimed repositories with an empty list', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [...appConfig.providers, ...MOCK_PROVIDERS, provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in'))],
    });

    // Act
    const body = await firstValueFrom(TestBed.inject(HttpClient).get('/api/repositories/unclaimed'));

    // Assert
    expect(body).toEqual([]);
  });

  it('lists three open suggestions and shows 3 in the header badge', async () => {
    // Act
    const { host, find } = await serveMock('/suggestions');
    await find(() => (host.querySelectorAll('fd-suggestion-list li, fd-suggestion-list [role="listitem"]').length > 0 ? true : null));

    // Assert
    expect(text(host)).toContain('Cache the provider rate budget');
    expect(text(host)).toContain('Name the failing check on the Board row');
    expect(text(host)).toContain('Retry a dependency scan after a stalled restore');
    expect(text(host.querySelector('a[href="/suggestions"] .app-header__nav-badge'))).toBe('3');
  });

  it('answers statistics series for each requested id, merged peaking at 5 and closed at 1', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [...appConfig.providers, ...MOCK_PROVIDERS, provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in'))],
    });
    const to = new Date();
    const from = new Date(to.getTime() - 13 * 86_400_000);

    // Act
    const body = await firstValueFrom(TestBed.inject(HttpClient).get<{ bucket: string; series: { id: string; points: { value: number; bucketStart: string }[] }[] }>(
      '/api/statistics/series',
      { params: { ids: 'issues.completed.by_outcome.*,unknown.metric', bucket: 'day', from: from.toISOString(), to: to.toISOString() } },
    ));

    // Assert
    const peak = (id: string) => Math.max(...body.series.find((s) => s.id === id)!.points.map((p) => p.value));
    expect(peak('issues.completed.by_outcome.merged')).toBe(5);
    expect(peak('issues.completed.by_outcome.closed')).toBe(1);
    expect(body.series.find((s) => s.id === 'unknown.metric')?.points).toEqual([]);
    expect(body.series[0].points.every((p) => p.bucketStart.endsWith('T00:00:00.000Z'))).toBe(true);
  });

  it('answers week buckets from the Monday holding from to the open Monday holding to', async () => {
    // Arrange
    TestBed.configureTestingModule({
      providers: [...appConfig.providers, ...MOCK_PROVIDERS, provideFakeBrowserLocation(new FakeBrowserLocation('/sign-in'))],
    });
    const from = new Date('2026-11-04T15:00:00Z');
    const to = new Date('2026-12-02T09:00:00Z');

    // Act
    const body = await firstValueFrom(TestBed.inject(HttpClient).get<{ series: { points: { bucketStart: string; live: boolean }[] }[] }>(
      '/api/statistics/series',
      { params: { ids: 'issues.completed.by_outcome.merged', bucket: 'week', from: from.toISOString(), to: to.toISOString() } },
    ));

    // Assert
    const points = body.series[0].points;
    expect(points.map((p) => p.bucketStart)).toEqual([
      '2026-11-02T00:00:00.000Z',
      '2026-11-09T00:00:00.000Z',
      '2026-11-16T00:00:00.000Z',
      '2026-11-23T00:00:00.000Z',
      '2026-11-30T00:00:00.000Z',
    ]);
    expect(points.map((p) => p.live)).toEqual([false, false, false, false, true]);
  });

  it('charts finished issues on Statistics, merged peaking at 5 and closed at 1', async () => {
    // Act
    const { host, find, render } = await serveMock('/statistics');
    const card = await find(() => [...host.querySelectorAll('fd-chart-card')].find((c) => text(c.querySelector('h3')) === 'Issues finished') ?? null);
    await find(() => (text(card.querySelector('.chart-card__legend')).includes('Closed') ? true : null));
    (card.querySelector('.chart-card__toggle') as HTMLButtonElement).click();
    const rows = await find(() => {
      render();
      const found = [...card.querySelectorAll('fd-chart-table tbody tr')].filter((row) => row.querySelectorAll('td').length === 3);
      return found.length > 0 ? found : null;
    });

    // Assert
    const column = (index: number) => rows.map((row) => Number(text(row.querySelectorAll('td')[index])));
    expect(text(card.querySelector('.chart-card__legend'))).toBe('Merged Closed');
    expect(Math.max(...column(0))).toBe(5);
    expect(Math.max(...column(1))).toBe(1);
  });

  it('answers empty suggestions and statistics for the empty scenario', async () => {
    // Act
    const { host, find } = await serveMock('/suggestions?mock=empty');
    await find(() => (host.querySelector('fd-suggestions-page') !== null ? true : null));

    // Assert
    expect(text(host)).not.toContain('Cache the provider rate budget');
  });

  it('answers statistics series with no points for the empty scenario', async () => {
    // Arrange
    await serveMock('/statistics?mock=empty');
    const to = new Date();

    // Act
    const body = await firstValueFrom(TestBed.inject(HttpClient).get<{ series: { points: unknown[] }[] }>(
      '/api/statistics/series',
      { params: { ids: 'issues.completed.by_outcome.*', bucket: 'week', from: new Date(to.getTime() - 28 * 86_400_000).toISOString(), to: to.toISOString() } },
    ));

    // Assert
    expect(body.series.length).toBe(2);
    expect(body.series.every((series) => series.points.length === 0)).toBe(true);
  });

  it('shows the posted question with two options and its comment link on mock-issue-2', async () => {
    // Act
    const { host, find } = await serveMock('/issues/mock-issue-2');
    await find(() => (text(host).includes('Start a fresh history') ? true : null));

    // Assert
    expect(text(host)).toContain('Keep the history under the new slug');
    expect(text(host)).toContain('Start a fresh history');
    expect(text(host.querySelector('fd-pane-clarifications'))).toContain('Posted');
    expect(host.querySelector('a[href$="#issuecomment-1001"]')).not.toBeNull();
  });

  it('shows a ready pull request that needs action, with token totals above one million, on mock-issue-4', async () => {
    // Act
    const { host, find } = await serveMock('/issues/mock-issue-4');
    await find(() => (text(host).includes('1,840,000') ? true : null));

    // Assert
    const figures = Object.fromEntries([...host.querySelectorAll('fd-spend-group .side-group__figures > div')]
      .map((figure) => [text(figure.querySelector('dt')), text(figure.querySelector('dd > span:first-child'))]));
    expect(text(host.querySelector('fd-issue-page'))).toContain('PR ready for review');
    expect(figures).toEqual({ runs: '3', cost: '$4.92', 'tokens in / out': '1.8M / 52K' });
    expect(host.querySelector('fd-spend-group [title="1,840,000 in / 52,000 out"]')).not.toBeNull();
  });

  it('lists mock-issue-4 under Needs you on the board', async () => {
    // Act
    const { host, find } = await serveMock('/');
    const needs = await find(() => host.querySelector('fd-needs-group'));
    await find(() => (needs.querySelectorAll('.board-row').length > 0 ? true : null));

    // Assert
    const titles = [...needs.querySelectorAll('.board-row__title')].map((row) => text(row));
    expect(titles).toContain('Cache provider rate-limit headers');
  });

  it('names three failing checks on a Checks red row under Needs you', async () => {
    // Act
    const { host, find } = await serveMock('/');
    const needs = await find(() => host.querySelector('fd-needs-group'));
    const row = await find(() =>
      [...needs.querySelectorAll('.board-row')].find((r) => text(r).includes('Checks red')) ?? null,
    );

    // Assert
    expect(text(row.querySelector('.needs-group__explanation'))).toBe('lint, build +1 more failed');
  });
});
