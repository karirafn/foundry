import { TestBed } from '@angular/core/testing';
import { HttpClient } from '@angular/common/http';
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
});
