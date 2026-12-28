import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { page } from 'vitest/browser';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueDetail, IssueSummary } from '../../issues/issue.model';
import { IssueService } from '../../issues/issue.service';
import { WorkerRunService } from '../../workers/worker-run.service';
import { PaneStatusComponent } from './pane-status';

const LONG_LINE = `.foundry/checks.sh: line 4: ${'godot --headless --run-tests --verbose '.repeat(8)}: command not found`;

const SUMMARY: IssueSummary = {
  id: 'abc',
  issueNumber: 42,
  title: 'Enable dark mode',
  state: 'review',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/42',
  providerType: 'github',
  stage: 'review',
  needsAction: true,
  awaitsDispatch: false,
  waitsOnBlockers: false,
  runKind: null,
  repositoryId: 'repo-1',
  enteredStateAt: '2026-01-01T00:00:00Z',
  round: 1,
  checksOutcome: 'infrastructure_failed',
  pullRequestUrl: 'https://github.com/acme/api/pull/7',
};

const DETAIL: IssueDetail = {
  id: 'abc',
  issueNumber: 42,
  title: 'Enable dark mode',
  state: 'review',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/42',
  runKind: null,
  summary: SUMMARY,
  author: 'dev',
  labels: [],
  stateDetails: {
    workerRunId: null,
    branchName: 'feat/42-dark-mode',
    feedbackCutoffAt: null,
    failureReason: null,
    failedAt: null,
    completedAt: null,
    blockedBy: null,
    violations: null,
    transientRetry: null,
    checksOutcome: 'infrastructure_failed',
  },
  kind: { source: 'labelled', kind: 'feature', conflictingTriageKind: null },
  triage: null,
  implementDemand: null,
  demandReason: null,
  demandEscalated: false,
  clarifications: [],
  checksRun: {
    commit: '4f1c9e2a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e',
    state: 'finished',
    startedAt: '2026-12-22T09:00:00Z',
    result: 'could_not_run',
    exitCode: null,
    fault: 'command_not_found',
    durationSeconds: 3,
    logTail: `+ godot --headless --run-tests\n${LONG_LINE}`,
    wait: null,
  },
};

@Component({
  selector: 'fd-pane-status-layout-host',
  imports: [PaneStatusComponent],
  styleUrl: '../issue-page.scss',
  template: `<article class="issue-page">
    <fd-pane-status class="issue-page__now" [detail]="detail" [run]="null" [summary]="summary" />
  </article>`,
})
class HostComponent {
  readonly detail = DETAIL;
  readonly summary = SUMMARY;
}

async function render(width: number): Promise<HTMLElement> {
  await page.viewport(width, 900);
  TestBed.configureTestingModule({
    providers: [
      provideRouter([]),
      { provide: IssueService, useValue: {} },
      { provide: WorkerSignalRService, useValue: { agentActivityForIssue: () => null } },
      { provide: WorkerRunService, useValue: {} },
    ],
  });
  const fixture = TestBed.createComponent(HostComponent);
  await fixture.whenStable();
  return fixture.nativeElement as HTMLElement;
}

// Runs in a real browser (test-layout target); jsdom would measure every box as 0.
describe('pane status layout, checks log', () => {
  it.each([390, 1200])('scrolls a long log line sideways inside the callout without widening the page at %ipx', async (width) => {
    // Act
    const el = await render(width);

    // Assert
    const log = el.querySelector('pre.pane-callout__log') as HTMLElement;
    const callout = el.querySelector('.pane-callout') as HTMLElement;
    expect(getComputedStyle(log).whiteSpace).toBe('pre');
    expect(log.scrollWidth).toBeGreaterThan(log.clientWidth);
    expect(log.getBoundingClientRect().right).toBeLessThanOrEqual(callout.getBoundingClientRect().right + 0.5);
    expect(document.documentElement.scrollWidth).toBeLessThanOrEqual(width);
  });
});
