import { Component, signal } from '@angular/core';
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

  it('renders the header, then the status, then the facts', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued' });
    await render();

    // Assert
    const layers = Array.from(el.querySelectorAll('fd-pane-header, fd-pane-status, fd-pane-facts, fd-pane-activity')).map((n) =>
      n.tagName.toLowerCase());
    expect(layers).toEqual(['fd-pane-header', 'fd-pane-status', 'fd-pane-facts']);
    expect(el.querySelector('fd-pane-facts dl')).not.toBeNull();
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

  it('renders the clarifications between the status and the facts, and updates them when the detail reloads', async () => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    const open = { questions: [{ $type: 'legacy', question: 'Which API?', context: '' }], input: null, askedAt: '2026-01-02T00:00:00Z', answeredAt: null };
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'queued', clarifications: [open] });
    await render();

    // Act
    service.loadDetail('f');
    httpMock.expectOne('/api/issues/f').flush({
      ...detail,
      state: 'queued',
      clarifications: [{ ...open, input: [{ kind: 'comments', text: 'Use v2.' }], answeredAt: '2026-01-03T00:00:00Z' }],
    });
    await render();

    // Assert
    const layers = Array.from(el.querySelectorAll('fd-pane-status, fd-pane-clarifications section, fd-pane-facts')).map((n) =>
      n.tagName.toLowerCase());
    expect(layers).toEqual(['fd-pane-status', 'section', 'fd-pane-facts']);
    expect(el.querySelector('.pane-clarifications__comment')?.textContent).toBe('Use v2.');
  });

  it('shows the latest review between the status and the facts, loaded from the review run', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();
    const stateDetails = {
      workerRunId: null,
      branchName: 'feat/142-retry',
      feedbackCutoffAt: null,
      failureReason: null,
      failedAt: null,
      completedAt: null,
      blockedBy: null,
      transientRetry: null,
      reviewRunId: 'review-run',
    };

    // Act
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'revision_queued', stateDetails });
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
    const layers = Array.from(el.querySelectorAll('fd-pane-status, fd-pane-review section, fd-pane-facts')).map((n) =>
      n.tagName.toLowerCase());
    expect(layers).toEqual(['fd-pane-status', 'section', 'fd-pane-facts']);
    expect(el.querySelector('fd-pane-review .pane-review__outcome .badge')?.textContent?.trim()).toBe('Changes requested');
  });

  it('renders the activity after the facts while a worker runs', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Assert
    const layers = Array.from(el.querySelectorAll('fd-pane-header, fd-pane-status, fd-pane-facts, fd-pane-activity')).map((n) =>
      n.tagName.toLowerCase());
    expect(layers).toEqual(['fd-pane-header', 'fd-pane-status', 'fd-pane-facts', 'fd-pane-activity']);
    expect(el.querySelector('.pane-callout__title')?.textContent?.trim()).toBe('Implementing');
  });

  it.each(['publishing', 'retrying'] as const)('hides the activity while the run is %s', async (publishPhase) => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    service.issues.set([{ ...summary, publishPhase }]);

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Assert
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('removes the activity once the run ends', async () => {
    // Arrange
    const { el, httpMock, render, service } = await setup();
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Act
    service.loadDetail('f');
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'review' });
    await render();

    // Assert
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('shows a finished issue\'s stored post-mortem diagnosis', async () => {
    // Arrange
    const { el, httpMock, render } = await setup();
    httpMock.expectOne('/api/issues/f').flush({ ...detail, state: 'completed' });
    await render();

    // Act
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
    expect(el.querySelector('fd-pane-postmortem .pane-postmortem__summary')?.textContent).toContain('Bundled three changes.');
  });

  it('shows the facts skeleton under the status skeleton while the detail loads', async () => {
    // Act
    const { el, httpMock } = await setup();

    // Assert
    httpMock.expectOne('/api/issues/f');
    expect(el.querySelector('fd-pane-status [aria-busy="true"]')).not.toBeNull();
    expect(el.querySelector('fd-pane-facts [aria-busy="true"]')).not.toBeNull();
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
    expect(el.querySelector('fd-pane-status [role="alert"]')?.textContent).toContain('Failed to load issue details');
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
    expect(el.querySelector('fd-pane-facts')).toBeNull();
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
