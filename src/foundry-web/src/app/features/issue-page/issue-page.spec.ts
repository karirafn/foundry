import { Component, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { of } from 'rxjs';
import { IssueSignalRService } from '../../core/services/issue-signalr.service';
import { SettingsService } from '../../core/services/settings.service';
import { WorkerSignalRService } from '../../core/services/worker-signalr.service';
import { IssueSummary } from '../issues/issue.model';
import { IssueService } from '../issues/issue.service';
import { IssuePaneComponent } from './issue-pane';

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

@Component({
  imports: [IssuePaneComponent],
  template: `<fd-issue-pane [issueId]="issueId()" [summary]="summary()" (closed)="closes = closes + 1" />`,
})
class HostComponent {
  readonly issueId = signal('f');
  readonly summary = signal<IssueSummary | null>(summary);
  closes = 0;
}

async function setup(withSummary = true) {
  TestBed.configureTestingModule({
    imports: [HostComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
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
  const fixture = TestBed.createComponent(HostComponent);
  if (!withSummary) {
    fixture.componentInstance.summary.set(null);
  }
  document.body.appendChild(fixture.nativeElement);
  service.selectIssue('f');
  const render = async () => {
    fixture.detectChanges();
    await fixture.whenStable();
  };
  await render();
  return { fixture, host: fixture.componentInstance, el: fixture.nativeElement as HTMLElement, service, httpMock, render };
}

describe('IssuePaneComponent', () => {
  afterEach(() => {
    document.body.innerHTML = '';
  });

  it('heads the pane with the issue number and title from the summary', async () => {
    // Act
    const { el, httpMock } = await setup();

    // Assert
    httpMock.expectOne('/api/issues/f');
    const heading = el.querySelector('h2#issue-pane-title')!;
    expect(heading.textContent?.trim()).toBe('#142 Add retry to the webhook relay');
    expect(heading.getAttribute('title')).toBe('Add retry to the webhook relay');
    expect(heading.getAttribute('tabindex')).toBe('-1');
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
    const { el, host, httpMock, render } = await setup();
    host.summary.set({ ...summary, publishPhase });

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
    const { el, httpMock } = await setup(false);

    // Assert
    httpMock.expectOne('/api/issues/f');
    const heading = el.querySelector('h2#issue-pane-title')!;
    expect(heading.getAttribute('aria-busy')).toBe('true');
    expect(heading.textContent?.trim()).toBe('Loading issue…');
  });

  it('heads the pane from the detail when there is no summary', async () => {
    // Arrange
    const { el, httpMock, render } = await setup(false);

    // Act
    httpMock.expectOne('/api/issues/f').flush(detail);
    await render();

    // Assert
    const heading = el.querySelector('h2#issue-pane-title')!;
    expect(heading.getAttribute('aria-busy')).toBeNull();
    expect(heading.textContent?.trim()).toBe('#142 Add retry to the webhook relay');
  });

  it('renders the lifecycle and pull request link from the detail on a deep link without a board summary', async () => {
    // Arrange
    const { el, httpMock, render } = await setup(false);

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
    expect(el.querySelector('fd-pane-lifecycle .pane-lifecycle__round')?.textContent?.trim()).toBe('Round 2');
    const pr = Array.from(el.querySelectorAll('.pane-header__links a')).find((a) => a.textContent?.trim() === 'View PR');
    expect(pr?.getAttribute('href')).toBe('https://github.com/acme/api/pull/31');
  });

  it('says the issue is no longer tracked when its detail is gone', async () => {
    // Arrange
    const consoleError = vi.spyOn(console, 'error').mockImplementation(() => undefined);
    const { el, httpMock, render } = await setup();

    // Act
    httpMock.expectOne('/api/issues/f').flush('Not Found', { status: 404, statusText: 'Not Found' });
    await render();

    // Assert
    expect(el.textContent).toContain('This issue is no longer tracked.');
    expect(el.querySelector('fd-pane-facts')).toBeNull();
    expect(consoleError).toHaveBeenCalledWith(expect.objectContaining({ status: 404 }));
  });

  it('has a named close button that asks to close the pane', async () => {
    // Arrange
    const { el, host, httpMock } = await setup();
    httpMock.expectOne('/api/issues/f');

    // Act
    (el.querySelector('button[aria-label="Close issue details"]') as HTMLButtonElement).click();

    // Assert
    expect(host.closes).toBe(1);
  });

  it('moves focus to the heading when it swaps to another issue', async () => {
    // Arrange
    const { host, httpMock, render, service } = await setup();
    httpMock.expectOne('/api/issues/f');

    // Act
    service.selectIssue('g');
    host.summary.set({ ...summary, id: 'g', issueNumber: 7, title: 'Second' });
    host.issueId.set('g');
    await render();

    // Assert
    httpMock.expectOne('/api/issues/g');
    expect(document.activeElement?.id).toBe('issue-pane-title');
    expect(document.activeElement?.textContent?.trim()).toBe('#7 Second');
  });
});
