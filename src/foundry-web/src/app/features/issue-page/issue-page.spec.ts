import { Component, signal } from '@angular/core';
import { Location } from '@angular/common';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { FakeConnectionGate, provideFakeConnectionGate } from '../../core/testing/fake-connection-gate';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { of } from 'rxjs';
import { IssueSignalRService } from '../../core/services/issue-signalr.service';
import { SettingsService } from '../../core/services/settings.service';
import { WorkerSignalRService } from '../../core/services/worker-signalr.service';
import { IssueSummary } from '../issues/issue.model';
import { IssueService } from '../issues/issue.service';
import { IssuePageComponent } from './issue-page';

const summary: IssueSummary = {
  id: 'f',
  issueNumber: 142,
  title: 'Add retry to the webhook relay',
  state: 'in_progress',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/142',
  stage: 'implement',
  needsAction: false,
  awaitsDispatch: false,
  waitsOnBlockers: false,
  runKind: null,
  repositoryId: 'repo-1',
  enteredStateAt: '2026-01-01T00:00:00Z',
  round: 1,
};

// The detail as the API sends it: its own fields, with the issue's summary embedded.
const detail = {
  id: 'f',
  issueNumber: 142,
  title: 'Add retry to the webhook relay',
  state: 'in_progress',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/142',
  author: 'dev',
  labels: [],
  stateDetails: null,
  kind: { source: 'labelled', kind: 'feature', conflictingTriageKind: null },
  triage: null,
  implementDemand: null,
  demandReason: null,
  demandEscalated: false,
  clarifications: [],
  summary,
};

const runningRun = {
  workerRunId: 'run-1',
  issueId: 'f',
  role: 'implement',
  state: 'running',
  failureCategory: null,
  failureSummary: null,
  resultText: null,
  subtype: null,
  isError: null,
  durationMs: null,
  numTurns: null,
  totalCostUsd: null,
  inputTokens: null,
  outputTokens: null,
  lastActivityAt: null,
  hasStoredLog: false,
  cancelRequestedAt: null,
  publish: { headSha: 'abc1234', headCommitUrl: null, pullRequestUrl: 'https://github.com/acme/api/pull/9', branchCommitCount: 1 },
  publishRetry: null,
  discardsAt: null,
  secretFindings: [],
  revertedFiles: [],
  publishBlockedAt: null,
  falsePositivesConfirmedAt: null,
  confirmedFindings: [],
  toolchain: null,
};

function runEntry(overrides: Record<string, unknown> = {}) {
  return {
    kind: 'run',
    workerRunId: 'run-1',
    role: 'implement',
    runKind: 'fresh',
    state: 'running',
    createdAt: '2026-01-01T00:00:00Z',
    startedAt: '2026-01-01T00:00:05Z',
    endedAt: null,
    durationMs: null,
    totalCostUsd: null,
    inputTokens: null,
    outputTokens: null,
    model: null,
    effort: null,
    failureCategory: null,
    hasStoredLog: false,
    carriedOver: false,
    carriedFromRunId: null,
    decisions: [],
    ...overrides,
  };
}

function timelineOf(entries: unknown[], focusRunId: string | null = null) {
  return {
    rounds: [{
      number: 1,
      cause: 'first_run',
      startedAt: '2026-01-01T00:00:00Z',
      endedAt: null,
      runCount: 1,
      totalCostUsd: 0,
      current: true,
      unrecorded: false,
      entries,
    }],
    recordedSince: '2026-01-01T00:00:00Z',
    timeBuckets: null,
    focusRunId,
  };
}

@Component({ template: '' })
class BlankComponent {}

interface SetupOptions {
  /** The board list already holds the issue's summary (the page was opened from the board). */
  readonly listed?: boolean;
  readonly url?: string;
  readonly state?: Record<string, unknown>;
}

async function setup({ listed = true, url = '/issues/f', state }: SetupOptions = {}) {
  const gate = new FakeConnectionGate();
  TestBed.configureTestingModule({
    providers: [
      provideRouter([
        { path: '', pathMatch: 'full', component: BlankComponent },
        { path: 'issues', component: BlankComponent },
        { path: 'issues/:id', component: IssuePageComponent },
      ]),
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeConnectionGate(gate),
      { provide: SettingsService, useValue: { settings: signal(null), loadSettings: () => Promise.resolve() } },
      {
        provide: IssueSignalRService,
        useValue: { on: () => {}, off: () => {}, onReconnected: () => {}, connectionStatus: signal('connected') },
      },
      {
        provide: WorkerSignalRService,
        useValue: {
          activeAgentCount: signal(0),
          activityForIssue: () => null,
          agentActivityForIssue: () => null,
          agentActivityForRun: () => null,
          roleRuns: signal([]),
          connectionStatus: signal('connected'),
          activityFor: () => null,
          logStreamFor: () => null,
          streamLog: () => of(),
        },
      },
    ],
  });
  const service = TestBed.inject(IssueService);
  const httpMock = TestBed.inject(HttpTestingController);
  if (listed) {
    service.issues.set([summary]);
    service.initialLoading.set(false);
  }
  const harness = await RouterTestingHarness.create();
  document.body.appendChild(harness.fixture.nativeElement);
  const router = TestBed.inject(Router);
  const render = async () => {
    harness.detectChanges();
    await harness.fixture.whenStable();
  };
  const navigate = async (to: string, navigationState?: Record<string, unknown>) => {
    await router.navigateByUrl(to, { state: navigationState });
    await render();
  };
  await navigate(url, state);
  return { harness, el: harness.routeNativeElement as HTMLElement, service, httpMock, render, navigate, gate };
}

const text = (node: Element | null | undefined) => node?.textContent?.replace(/\s+/g, ' ').trim();

describe('IssuePageComponent', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('heads the page with one h1 of the issue number and title from the summary', async () => {
    // Act
    const { el, httpMock } = await setup();

    // Assert
    httpMock.expectOne('/api/issues/f');
    const headings = el.querySelectorAll('h1');
    expect(headings.length).toBe(1);
    expect(headings[0].id).toBe('issue-page-title');
    expect(text(headings[0])).toBe('#142 Add retry to the webhook relay');
    expect(headings[0].getAttribute('title')).toBe('Add retry to the webhook relay');
    expect(headings[0].getAttribute('tabindex')).toBe('-1');
  });

  it('renders the header, then the status, then the Timeline beside the side groups', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued' });
    await render();

    // Assert
    const layers = Array.from(el.querySelectorAll(
      'fd-pane-header, fd-pane-status, fd-merge-request-group, fd-spend-group, fd-issue-timeline, fd-classification-group, fd-relations-group',
    )).map((n) => n.tagName.toLowerCase());
    expect(layers).toEqual([
      'fd-pane-header',
      'fd-pane-status',
      'fd-merge-request-group',
      'fd-spend-group',
      'fd-issue-timeline',
      'fd-classification-group',
      'fd-relations-group',
    ]);
    expect(el.querySelector('fd-classification-group dl')).not.toBeNull();
  });

  describe('next that needs you', () => {
    const needing = (id: string, issueNumber: number, enteredStateAt: string, extra: Partial<IssueSummary> = {}): IssueSummary => ({
      ...summary,
      id,
      issueNumber,
      needsAction: true,
      enteredStateAt,
      ...extra,
    });
    const nextLink = (el: Element) => el.querySelector<HTMLAnchorElement>('.issue-page__next a');

    it('links the first of the Board needs order, with the count of the others', async () => {
      // Arrange
      const { el, service, httpMock, render } = await setup();
      service.issues.set([
        summary,
        needing('b', 2, '2026-01-02T00:00:00Z'),
        needing('a', 1, '2026-01-01T00:00:00Z'),
        needing('c', 3, '2026-01-03T00:00:00Z'),
      ]);
      httpMock.expectOne('/api/issues/f');

      // Act
      await render();

      // Assert
      expect(text(nextLink(el))).toBe('Next that needs you: #1');
      expect(nextLink(el)?.getAttribute('href')).toBe('/issues/a');
      expect(text(el.querySelector('.issue-page__next-count'))).toBe('2 more');
    });

    it('excludes the viewed issue', async () => {
      // Arrange
      const { el, service, httpMock, render } = await setup();
      service.issues.set([needing('f', 142, '2026-01-01T00:00:00Z'), needing('b', 2, '2026-01-02T00:00:00Z')]);
      httpMock.expectOne('/api/issues/f');

      // Act
      await render();

      // Assert
      expect(nextLink(el)?.getAttribute('href')).toBe('/issues/b');
      expect(el.querySelector('.issue-page__next-count')).toBeNull();
    });

    it('is hidden when no other issue needs action', async () => {
      // Arrange
      const { el, service, httpMock, render } = await setup();
      service.issues.set([needing('f', 142, '2026-01-01T00:00:00Z'), needing('r', 5, '2026-01-01T00:00:00Z', { needsAction: false, state: 'review_failed' })]);
      httpMock.expectOne('/api/issues/f');

      // Act
      await render();

      // Assert
      expect(el.querySelector('.issue-page__next')).toBeNull();
    });

    it('appears once the list loads on a deep link', async () => {
      // Arrange
      const { el, service, httpMock, render } = await setup({ listed: false });
      httpMock.expectOne('/api/issues/f');
      expect(el.querySelector('.issue-page__next')).toBeNull();

      // Act
      service.issues.set([needing('b', 2, '2026-01-02T00:00:00Z')]);
      service.initialLoading.set(false);
      await render();

      // Assert
      expect(nextLink(el)?.getAttribute('href')).toBe('/issues/b');
    });

    it('advances when the next issue stops needing action', async () => {
      // Arrange
      const { el, service, httpMock, render } = await setup();
      service.issues.set([needing('a', 1, '2026-01-01T00:00:00Z'), needing('b', 2, '2026-01-02T00:00:00Z')]);
      httpMock.expectOne('/api/issues/f');
      await render();

      // Act
      service.issues.update((list) => list.map((i) => (i.id === 'a' ? { ...i, needsAction: false } : i)));
      await render();

      // Assert
      expect(nextLink(el)?.getAttribute('href')).toBe('/issues/b');
    });
  });

  it('shows the author on the header line once the detail lands', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Assert
    expect(text(el.querySelector('.pane-header__author'))).toBe('Opened by dev');
  });

  it('refetches the Timeline with each detail load, so an answered question shows its answer', async () => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    const question = { questions: [{ $type: 'legacy', question: 'Which API?', context: '' }], askedAt: '2026-01-02T00:00:00Z', answeredAt: null, input: null };
    const person = { kind: 'person', at: '2026-01-02T00:00:00Z', action: 'question', actor: null, state: null, cause: null, question, feedback: null, decisions: [] };
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued' });
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([person]));
    await render();

    // Act
    service.loadDetail('f');
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued' });
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([{
      ...person,
      question: { ...question, answeredAt: '2026-01-03T00:00:00Z', input: [{ kind: 'comments', text: 'Use v2.' }] },
    }]));
    await render();

    // Assert
    expect(el.querySelector('fd-issue-timeline .pane-clarifications__comment')?.textContent).toBe('Use v2.');
  });

  it('opens the focus review run in the Timeline with its verdict', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'review' });
    await render();
    const review = runEntry({ workerRunId: 'review-run', role: 'review', runKind: 'review', state: 'completed', endedAt: '2026-01-01T01:00:00Z', durationMs: 60_000 });

    // Act
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([review], 'review-run'));
    await render();
    httpMock.expectOne('/api/workers/runs/review-run').flush({
      ...runningRun,
      workerRunId: 'review-run',
      role: 'review',
      state: 'completed',
      reviewVerdict: {
        summary: 'A test is missing.',
        findings: [],
        dimensions: [],
        criteria: [],
        tests: { assessment: 'Missing', reason: 'No test covers the retry.', coveringTests: [] },
        outcome: 'ChangesRequested',
        reviewedCommit: '0123456789abcdef0123456789abcdef01234567',
        patchId: null,
        carriedFrom: null,
      },
      productionChangedWithoutTests: true,
      reviewCriteria: [],
    });
    await render();

    // Assert
    expect(el.querySelector('fd-issue-timeline fd-pane-review .pane-review__outcome .badge')?.textContent?.trim()).toBe('Changes requested');
  });

  it('shows the live activity in the running run while a worker runs', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([runEntry()]));
    await render();

    // Assert
    expect(el.querySelector('fd-timeline-run fd-pane-activity')).not.toBeNull();
    expect(el.querySelector('fd-timeline-run .timeline-run__head')?.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('.pane-callout__title')?.textContent?.trim()).toBe('Implementing');
  });

  it.each(['publishing', 'retrying'] as const)('shows no live activity while the run is %s', async (publishPhase) => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    service.issues.set([{ ...summary, publishPhase }]);

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([runEntry()]));
    await render();

    // Assert
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('settles the live run in place into an ordinary run entry once it ends', async () => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([runEntry()]));
    await render();
    const entry = el.querySelector('fd-timeline-run');

    // Act
    service.loadDetail('f');
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'review' });
    await render();
    httpMock.expectOne('/api/issues/f/timeline').flush(
      timelineOf([runEntry({ state: 'completed', endedAt: '2026-01-01T00:20:00Z', durationMs: 1_195_000 })]));
    await render();
    httpMock.match('/api/workers/runs/run-1').filter((r) => !r.cancelled).forEach((r) => r.flush({ ...runningRun, state: 'completed' }));
    await render();

    // Assert
    expect(el.querySelector('fd-pane-activity')).toBeNull();
    expect(el.querySelector('fd-timeline-run')).toBe(entry);
    expect(el.querySelector('fd-timeline-run .timeline-run__head')?.getAttribute('aria-expanded')).toBe('true');
    expect(text(el.querySelector('.timeline-run__outcome'))).toBe('Completed');
  });

  it('shows a finished issue\'s post-mortem diagnosis in its opened post-mortem run', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'completed' });
    await render();
    const postmortem = runEntry({ workerRunId: 'run-pm', role: 'postmortem', runKind: null, state: 'completed', endedAt: '2026-01-01T02:00:00Z', durationMs: 30_000 });
    httpMock.expectOne('/api/issues/f/timeline').flush(timelineOf([postmortem], 'run-pm'));
    await render();

    // Act
    httpMock.expectOne('/api/workers/runs/run-pm').flush({ ...runningRun, workerRunId: 'run-pm', role: 'postmortem', state: 'completed' });
    httpMock.expectOne('/api/issues/f/diagnosis').flush({
      issueId: 'f',
      workerRunId: 'run-pm',
      category: 'scope',
      summary: 'Bundled three changes.',
      evidence: [],
      friction: [],
      diagnosedAt: '2026-12-01T10:00:00Z',
    });
    await render();

    // Assert
    expect(text(el.querySelector('fd-timeline-run .timeline-run__body'))).toContain('Bundled three changes.');
  });

  it('shows no side groups while the detail loads', async () => {
    // Act
    const { el, httpMock } = await setup();

    // Assert
    httpMock.expectOne('/api/issues/f');
    expect(el.querySelector('fd-pane-status [aria-busy="true"]')).not.toBeNull();
    expect(el.querySelector('fd-classification-group dl')).toBeNull();
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('shows a load failure in the status with a Retry that reloads the detail', async () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { el, httpMock, render } = await setup();
    httpMock.expectOne('/api/issues/f').flush('boom', { status: 500, statusText: 'Server Error' });
    await render();

    // Act
    (el.querySelector('fd-pane-status [role="alert"] button') as HTMLButtonElement).click();

    // Assert
    httpMock.expectOne('/api/issues/f');
    expect(el.querySelector('fd-pane-status [role="alert"]')?.textContent).toContain("Couldn't load the issue.");
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 500 }));
  });

  it('loads the worker run for the status and links its pull request in the header', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush({ ...detail, stateDetails: {
      workerRunId: 'run-1', branchName: null, feedbackCutoffAt: null, failureReason: null, failedAt: null,
      completedAt: null, blockedBy: null, violations: null, transientRetry: null,
    } });
    await render();
    httpMock.expectOne('/api/workers/runs/run-1').flush(runningRun);
    await render();

    // Assert
    expect(el.querySelector('fd-pane-actions button')?.textContent?.trim()).toBe('Stop worker');
    const pr = Array.from(el.querySelectorAll('.pane-header__links a')).find((a) => a.textContent?.trim() === 'View PR');
    expect(pr?.getAttribute('href')).toBe('https://github.com/acme/api/pull/9');
  });

  it('shows a busy heading without a summary until the detail lands', async () => {
    // Act
    const { el, httpMock } = await setup({ listed: false });

    // Assert
    httpMock.expectOne('/api/issues/f');
    const heading = el.querySelector('h1#issue-page-title')!;
    expect(heading.getAttribute('aria-busy')).toBe('true');
    expect(heading.textContent?.trim()).toBe('Loading issue…');
  });

  it('heads the pane from the detail when there is no summary', async () => {
    // Arrange
    const { el, httpMock, render } = await setup({ listed: false });

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Assert
    const heading = el.querySelector('h1#issue-page-title')!;
    expect(heading.getAttribute('aria-busy')).toBeNull();
    expect(heading.textContent?.trim()).toBe('#142 Add retry to the webhook relay');
  });

  it('renders the lifecycle and pull request link from the detail on a deep link without a board summary', async () => {
    // Arrange
    const { el, httpMock, render } = await setup({ listed: false });

    // Act
    httpMock.expectOne('/api/issues/f').flush({
      ...detail,
      summary: {
        ...summary,
        round: 2,
        pullRequestUrl: 'https://github.com/acme/api/pull/31',
        lifecycle: [
          { step: 'implement', actor: 'claude', status: 'done', phase: null },
          { step: 'publish', actor: 'code', status: 'current', phase: 'running' },
          { step: 'checks', actor: 'code', status: 'upcoming', phase: null },
        ],
      },
    });
    await render();

    // Assert
    expect(el.querySelector('fd-pane-lifecycle .pane-lifecycle__heading')?.textContent?.trim()).toBe('Lifecycle');
    expect(el.querySelector('fd-pane-lifecycle .pane-lifecycle__position')?.textContent?.trim()).toBe('Round 2, step 2 of 3');
    const pr = Array.from(el.querySelectorAll('.pane-header__links a')).find((a) => a.textContent?.trim() === 'View PR');
    expect(pr?.getAttribute('href')).toBe('https://github.com/acme/api/pull/31');
  });

  it('loads the issue list on a deep link that arrives before any list', async () => {
    // Act
    const { httpMock } = await setup({ listed: false });

    // Assert
    httpMock.expectOne('/api/issues/f');
    httpMock.expectOne((req) => req.url === '/api/issues');
  });

  it('shows the queue position once the list holds the issue as queued', async () => {
    // Arrange
    const { el, httpMock, render } = await setup({ listed: false });
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued', summary: { ...summary, state: 'queued' } });

    // Act
    httpMock.expectOne((req) => req.url === '/api/issues').flush({
      items: [{ ...summary, state: 'queued', repositoryEligibilityStatus: 'eligible' }],
      nextCursor: null,
    });
    await render();

    // Assert
    expect(el.querySelector('.pane-callout')?.textContent).toContain('Next up.');
  });

  it('says the issue is no longer tracked when its detail is gone after it loaded', async () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { el, httpMock, render, service } = await setup();
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Act
    service.loadDetail('f');
    httpMock.expectOne('/api/issues/f').flush('Not Found', { status: 404, statusText: 'Not Found' });
    await render();

    // Assert
    expect(el.textContent).toContain('This issue is no longer tracked.');
    expect(el.querySelector('fd-classification-group')).toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 404 }));
  });

  it('shows not found with links to the Board and History when the first load answers 404', async () => {
    // Arrange
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { el, httpMock, render } = await setup({ listed: false, url: '/issues/gone' });

    // Act
    httpMock.expectOne('/api/issues/gone').flush('Not Found', { status: 404, statusText: 'Not Found' });
    await render();

    // Assert
    expect(text(el.querySelector('h1'))).toBe('Issue not found');
    expect(el.textContent).not.toContain('no longer tracked');
    expect(Array.from(el.querySelectorAll('.issue-page__missing a')).map((a) => a.getAttribute('href'))).toEqual(['/', '/issues']);
  });

  it('shows not found for a malformed id without asking the server', async () => {
    // Act
    const { el, httpMock } = await setup({ url: '/issues/not%20an%20id' });

    // Assert
    httpMock.expectNone((req) => req.url.startsWith('/api/issues/'));
    expect(text(el.querySelector('h1'))).toBe('Issue not found');
  });

  it('leads with a breadcrumb back to the Board by default', async () => {
    // Act
    const { el, httpMock } = await setup();

    // Assert
    httpMock.expectOne('/api/issues/f');
    const crumbs = el.querySelector('nav[aria-label="Breadcrumb"]')!;
    expect(text(crumbs)).toBe('Board #142');
    expect(crumbs.querySelector('a')?.getAttribute('href')).toBe('/');
    expect(crumbs.querySelector('[aria-current="page"]')?.textContent?.trim()).toBe('#142');
    expect(crumbs.compareDocumentPosition(el.querySelector('h1')!) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it('leads back to History when opened from History', async () => {
    // Act
    const { el, httpMock } = await setup({ state: { origin: 'history' } });

    // Assert
    httpMock.expectOne('/api/issues/f');
    const crumbs = el.querySelector('nav[aria-label="Breadcrumb"]')!;
    expect(text(crumbs)).toBe('History #142');
    expect(crumbs.querySelector('a')?.getAttribute('href')).toBe('/issues');
  });

  describe('the breadcrumb click', () => {
    const click = (a: Element, init: MouseEventInit = {}) => {
      const event = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0, ...init });
      a.dispatchEvent(event);
      return event;
    };

    it('goes back, without a forward navigation, on a plain click when opened from History', async () => {
      // Arrange
      const { el, httpMock } = await setup({ state: { origin: 'history' } });
      httpMock.expectOne('/api/issues/f');
      const back = vi.spyOn(TestBed.inject(Location), 'back').mockImplementation(() => undefined);
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl');

      // Act
      const event = click(el.querySelector('nav[aria-label="Breadcrumb"] a')!);

      // Assert
      expect(back).toHaveBeenCalledTimes(1);
      expect(navigate).not.toHaveBeenCalled();
      expect(event.defaultPrevented).toBe(true);
    });

    it.each([
      ['Ctrl', { ctrlKey: true }],
      ['Meta', { metaKey: true }],
      ['Shift', { shiftKey: true }],
      ['middle button', { button: 1 }],
    ])('leaves a %s click to the browser', async (_, init) => {
      // Arrange
      const { el, httpMock } = await setup({ state: { origin: 'history' } });
      httpMock.expectOne('/api/issues/f');
      const back = vi.spyOn(TestBed.inject(Location), 'back').mockImplementation(() => undefined);
      const navigate = vi.spyOn(TestBed.inject(Router), 'navigateByUrl');

      // Act
      const event = click(el.querySelector('nav[aria-label="Breadcrumb"] a')!, init);

      // Assert
      expect(back).not.toHaveBeenCalled();
      expect(navigate).not.toHaveBeenCalled();
      expect(event.defaultPrevented).toBe(false);
    });

    it('navigates to the Board on a plain click when not opened from History', async () => {
      // Arrange
      const { el, httpMock, render } = await setup();
      httpMock.expectOne('/api/issues/f');
      const back = vi.spyOn(TestBed.inject(Location), 'back').mockImplementation(() => undefined);

      // Act
      click(el.querySelector('nav[aria-label="Breadcrumb"] a')!);
      await render();

      // Assert
      expect(back).not.toHaveBeenCalled();
      expect(TestBed.inject(Router).url).toBe('/');
    });
  });

  it('leaves the pull request link out of the Now block, since the header links it', async () => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    service.issues.set([{ ...summary, state: 'review', pullRequestUrl: 'https://github.com/acme/api/pull/7' }]);

    // Act
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'review' });
    await render();

    // Assert
    expect(Array.from(el.querySelectorAll('.pane-callout a')).map((a) => a.textContent?.trim())).not.toContain('View PR');
    expect(Array.from(el.querySelectorAll('.pane-header__links a')).map((a) => a.textContent?.trim())).toContain('View PR');
  });

  it('refetches its detail when the tab becomes visible again', async () => {
    // Arrange
    const { httpMock } = await setup();
    httpMock.expectOne('/api/issues/f').flush(detail);
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('visible');

    // Act
    document.dispatchEvent(new Event('visibilitychange'));

    // Assert
    httpMock.expectOne('/api/issues/f');
  });

  describe('while Foundry runs the checks', () => {
    const run = {
      commit: '4f1c9e2a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e',
      state: 'queued',
      startedAt: null,
      result: null,
      exitCode: null,
      fault: null,
      durationSeconds: null,
      logTail: null,
      wait: { reason: 'starting_shortly', repositorySlug: null, issueNumber: null },
    };
    const finished = { ...run, state: 'finished', startedAt: '2026-12-22T09:00:00Z', result: 'passed', durationSeconds: 134, logTail: '', wait: null };

    beforeEach(() => {
      vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    });

    afterEach(() => {
      vi.useRealTimers();
    });

    it.each(['queued', 'running'])('refetches its detail every 15 seconds while the run is %s', async (state) => {
      // Arrange
      const { httpMock, render } = await setup();
      httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'checks_pending', checksRun: { ...run, state } });
      await render();

      // Act
      vi.advanceTimersByTime(15_000);

      // Assert
      httpMock.expectOne('/api/issues/f');
    });

    it('stops refetching once the run finished', async () => {
      // Arrange
      const { httpMock, render } = await setup();
      httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'checks_pending', checksRun: run });
      await render();
      vi.advanceTimersByTime(15_000);
      httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'review', checksRun: finished });
      await render();

      // Act
      vi.advanceTimersByTime(30_000);

      // Assert
      httpMock.expectNone('/api/issues/f');
    });

    it('does not refetch on a timer for a repository whose provider runs the checks', async () => {
      // Arrange
      const { httpMock, render } = await setup();
      httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'checks_pending' });
      await render();

      // Act
      vi.advanceTimersByTime(30_000);

      // Assert
      httpMock.expectNone('/api/issues/f');
    });
  });

  it('refetches its detail when the connection gate reloads after a reconnect', async () => {
    // Arrange
    const { httpMock, gate } = await setup();
    httpMock.expectOne('/api/issues/f').flush(detail);

    // Act
    const outcome = gate.registered!();
    httpMock.expectOne('/api/issues/f').flush(detail);

    // Assert
    await expect(outcome).resolves.toBe('loaded');
  });

  it('cancels the previous detail request when the id changes', async () => {
    // Arrange
    const { httpMock, navigate } = await setup();
    const first = httpMock.expectOne('/api/issues/f');

    // Act
    await navigate('/issues/g');

    // Assert
    expect(first.cancelled).toBe(true);
    httpMock.expectOne('/api/issues/g');
  });

  it('clears the selected issue when the page is left', async () => {
    // Arrange
    const { httpMock, navigate, service } = await setup();
    httpMock.expectOne('/api/issues/f');

    // Act
    await navigate('/issues');

    // Assert
    expect(service.selectedIssueId()).toBeNull();
  });

  it('moves focus to the heading when it opens another issue', async () => {
    // Arrange
    const { httpMock, navigate, service } = await setup();
    httpMock.expectOne('/api/issues/f');
    service.issues.set([summary, { ...summary, id: 'g', issueNumber: 7, title: 'Second' }]);

    // Act
    await navigate('/issues/g');

    // Assert
    httpMock.expectOne('/api/issues/g');
    expect(document.activeElement?.id).toBe('issue-page-title');
    expect(document.activeElement?.textContent?.trim()).toBe('#7 Second');
  });
});
