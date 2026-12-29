import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { Router, provideRouter } from '@angular/router';
import { vi } from 'vitest';
import { IssueService } from '../issues/issue.service';
import { IssueSummary } from '../issues/issue.model';
import { summaryWith } from '../issue-page/side-column/side-column.fixture';
import { FakeNotificationApi, provideNotificationApi } from '../../core/testing/fake-notification-api';
import { NOTIFICATIONS_STORAGE_KEY } from '../../core/services/browser-notifications.service';
import { NeedsYouNotifierService } from './needs-you-notifier.service';

const WINDOW_MS = 2000;

function needing(id: string, issueNumber: number, enteredStateAt = '2026-12-01T00:00:00Z', extra: Record<string, unknown> = {}): IssueSummary {
  return summaryWith({
    id,
    issueNumber,
    title: `Issue ${issueNumber}`,
    state: 'review',
    checksOutcome: 'still_failing',
    needsAction: true,
    enteredStateAt,
    ...extra,
  });
}

function setVisibility(state: DocumentVisibilityState): void {
  Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => state });
}

interface SetupOptions {
  readonly initial?: IssueSummary[];
  readonly on?: boolean;
  readonly initialLoading?: boolean;
}

function setup({ initial = [], on = true, initialLoading = false }: SetupOptions = {}) {
  const api = new FakeNotificationApi();
  if (on) {
    api.permission = 'granted';
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
  }
  const issues = {
    issues: signal(initial),
    initialLoading: signal(initialLoading),
    loadError: signal<string | null>(null),
  };
  TestBed.configureTestingModule({
    providers: [provideRouter([]), provideNotificationApi(api), { provide: IssueService, useValue: issues }],
  });
  const notifier = TestBed.inject(NeedsYouNotifierService);
  notifier.start();
  TestBed.tick();
  const push = (list: IssueSummary[]) => {
    issues.issues.set(list);
    TestBed.tick();
  };
  const shown = () => api.shown.map((n) => ({ title: n.title, body: n.options.body, tag: n.options.tag }));
  return { api, issues, push, shown };
}

describe('NeedsYouNotifierService', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    setVisibility('hidden');
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    localStorage.clear();
    delete (document as { visibilityState?: unknown }).visibilityState;
  });

  it('notifies with the reason label when an issue starts needing action in a hidden tab', () => {
    // Arrange
    const { push, shown } = setup();

    // Act
    push([needing('a', 123)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([
      { title: '#123 needs you: Checks red', body: 'Issue 123', tag: 'a:2026-12-01T00:00:00Z' },
    ]);
  });

  it('waits for the batch window before notifying', () => {
    // Arrange
    const { push, shown } = setup();

    // Act
    push([needing('a', 123)]);
    vi.advanceTimersByTime(WINDOW_MS - 1);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('takes the issues that already need action at the first load as the baseline', () => {
    // Arrange
    const { push, shown } = setup({ initial: [needing('a', 1)] });

    // Act
    push([needing('a', 1), needing('b', 2, undefined, { title: 'Other change' })]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown().map((n) => n.title)).toEqual(['#2 needs you: Checks red']);
  });

  it('waits for the first load before taking the baseline', () => {
    // Arrange
    const { issues, push, shown } = setup({ initialLoading: true });
    push([needing('a', 1)]);

    // Act
    issues.initialLoading.set(false);
    TestBed.tick();
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('notifies for an issue that began to need action while the connection was away, once the list reloads', () => {
    // Arrange
    const { issues, push, shown } = setup({ initial: [needing('a', 1)] });
    issues.loadError.set('Connection lost');
    TestBed.tick();

    // Act
    issues.loadError.set(null);
    push([needing('a', 1), needing('b', 2)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown().map((n) => n.title)).toEqual(['#2 needs you: Checks red']);
  });

  it('sends nothing while the tab is visible, and never notifies that entry later', () => {
    // Arrange
    const { push, shown } = setup();
    setVisibility('visible');
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Act
    setVisibility('hidden');
    push([needing('a', 1, undefined, { title: 'Renamed' })]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('sends nothing when the tab becomes visible during the batch window', () => {
    // Arrange
    const { push, shown } = setup();
    push([needing('a', 1)]);

    // Act
    setVisibility('visible');
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('sends nothing while notifications are off, and never notifies that entry after they turn on', () => {
    // Arrange
    const { api, push, shown } = setup({ on: false });
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Act
    api.permission = 'granted';
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, 'on');
    push([needing('a', 1, undefined, { title: 'Renamed' })]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('notifies each issue and enteredStateAt pair once, through reloads and other field changes', () => {
    // Arrange
    const { push, shown } = setup();
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Act
    push([needing('a', 1, undefined, { title: 'Renamed' })]);
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toHaveLength(1);
  });

  it('notifies again when an issue stops needing action and later needs it again', () => {
    // Arrange
    const { push, shown } = setup({ initial: [needing('a', 1, '2026-12-01T00:00:00Z')] });
    push([summaryWith({ id: 'a', issueNumber: 1, state: 'review_in_progress', needsAction: false, enteredStateAt: '2026-12-02T00:00:00Z' })]);

    // Act
    push([needing('a', 1, '2026-12-03T00:00:00Z')]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown().map((n) => n.tag)).toEqual(['a:2026-12-03T00:00:00Z']);
  });

  it('does not notify for a review_failed issue, which waits for its automatic retry', () => {
    // Arrange
    const { push, shown } = setup();

    // Act
    push([summaryWith({ id: 'a', issueNumber: 1, state: 'review_failed', needsAction: false, enteredStateAt: '2026-12-01T00:00:00Z' })]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([]);
  });

  it('combines issues that start needing action within the window into one notification of up to three lines', () => {
    // Arrange
    const { push, shown } = setup();

    // Act
    push([needing('c', 3)]);
    vi.advanceTimersByTime(500);
    push([needing('c', 3), needing('a', 1), needing('d', 4), needing('b', 2)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toEqual([
      {
        title: '4 issues need you',
        body: '#3 Issue 3\n#1 Issue 1\n#4 Issue 4',
        tag: [
          'a:2026-12-01T00:00:00Z',
          'b:2026-12-01T00:00:00Z',
          'c:2026-12-01T00:00:00Z',
          'd:2026-12-01T00:00:00Z',
        ].join('|'),
      },
    ]);
  });

  it('drops an issue that stops needing action within the window', () => {
    // Arrange
    const { push, shown } = setup();
    push([needing('a', 1), needing('b', 2)]);

    // Act
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown().map((n) => n.title)).toEqual(['#1 needs you: Checks red']);
  });

  it('opens the issue page on a click of a single notification', () => {
    // Arrange
    const { api, push } = setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    vi.spyOn(window, 'focus').mockImplementation(() => {});
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Act
    api.shown[0].onclick!(new Event('click'));

    // Assert
    expect(navigate).toHaveBeenCalledWith('/issues/a');
  });

  it('opens the Board on a click of a combined notification', () => {
    // Arrange
    const { api, push } = setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl').mockResolvedValue(true);
    vi.spyOn(window, 'focus').mockImplementation(() => {});
    push([needing('a', 1), needing('b', 2)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Act
    api.shown[0].onclick!(new Event('click'));

    // Assert
    expect(navigate).toHaveBeenCalledWith('/');
  });

  it('starts once however often it is started', () => {
    // Arrange
    const { push, shown } = setup();
    TestBed.inject(NeedsYouNotifierService).start();
    TestBed.tick();

    // Act
    push([needing('a', 1)]);
    vi.advanceTimersByTime(WINDOW_MS);

    // Assert
    expect(shown()).toHaveLength(1);
  });
});
