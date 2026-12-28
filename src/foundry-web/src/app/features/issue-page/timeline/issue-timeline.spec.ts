import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Location } from '@angular/common';
import { provideLocationMocks } from '@angular/common/testing';
import { ActivatedRoute } from '@angular/router';
import { BehaviorSubject, of } from 'rxjs';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { IssueDetail } from '../../issues/issue.model';
import { IssueTimelineComponent } from './issue-timeline';

const T0 = '2026-01-01T00:00:00Z';

function run(overrides: Record<string, unknown> = {}) {
  return {
    kind: 'run',
    workerRunId: 'run-1',
    role: 'implement',
    runKind: 'fresh',
    state: 'completed',
    createdAt: T0,
    startedAt: T0,
    endedAt: '2026-01-01T00:25:00Z',
    durationMs: 1_500_000,
    totalCostUsd: 0.66,
    inputTokens: 1000,
    outputTokens: 2000,
    model: 'Opus',
    effort: null,
    failureCategory: null,
    hasStoredLog: false,
    carriedOver: false,
    carriedFromRunId: null,
    decisions: [],
    ...overrides,
  };
}

function round(number: number | null, entries: unknown[], overrides: Record<string, unknown> = {}) {
  return {
    number,
    cause: number === 1 ? 'first_run' : 'failed_checks',
    startedAt: T0,
    endedAt: '2026-01-01T01:02:00Z',
    runCount: entries.filter((e) => (e as { kind: string }).kind === 'run').length,
    totalCostUsd: 0.66,
    current: false,
    unrecorded: false,
    entries,
    ...overrides,
  };
}

function timeline(rounds: unknown[], overrides: Record<string, unknown> = {}) {
  return { rounds, recordedSince: T0, timeBuckets: null, focusRunId: null, ...overrides };
}

function workerRun(overrides: Record<string, unknown> = {}) {
  return {
    workerRunId: 'run-1',
    issueId: 'f',
    role: 'implement',
    state: 'completed',
    failureCategory: null,
    failureSummary: null,
    resultText: null,
    subtype: null,
    isError: null,
    durationMs: 1_500_000,
    numTurns: 12,
    totalCostUsd: 0.66,
    inputTokens: 1000,
    outputTokens: 2000,
    lastActivityAt: null,
    hasStoredLog: false,
    cancelRequestedAt: null,
    publish: null,
    publishRetry: null,
    discardsAt: null,
    secretFindings: [],
    revertedFiles: [],
    publishBlockedAt: null,
    falsePositivesConfirmedAt: null,
    confirmedFindings: [],
    toolchain: null,
    ...overrides,
  };
}

const detail = {
  id: 'f',
  issueNumber: 142,
  state: 'review',
  stateDetails: null,
  triage: { outcome: 'ready', kind: 'feature', questions: [], decidedAt: T0, screenshots: 'none', screenshotsReason: 'No UI.' },
  implementDemand: 'routine',
  demandReason: 'A small change.',
  clarifications: [],
} as unknown as IssueDetail;

function setup(options: { fragment?: string | null; working?: boolean; issueDetail?: IssueDetail } = {}) {
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    imports: [IssueTimelineComponent],
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      provideLocationMocks(),
      { provide: ActivatedRoute, useValue: { fragment: new BehaviorSubject(options.fragment ?? null) } },
      {
        provide: WorkerSignalRService,
        useValue: {
          agentActivityForIssue: () => null,
          agentActivityForRun: () => null,
          connectionStatus: signal('connected'),
          streamLog: () => of(),
        },
      },
    ],
  });
  const fixture = TestBed.createComponent(IssueTimelineComponent);
  fixture.componentRef.setInput('issueId', 'f');
  fixture.componentRef.setInput('detail', options.issueDetail ?? detail);
  fixture.componentRef.setInput('working', options.working ?? false);
  fixture.detectChanges();
  const http = TestBed.inject(HttpTestingController);
  const el = fixture.nativeElement as HTMLElement;
  const load = (body: object): void => {
    http.expectOne('/api/issues/f/timeline').flush(body);
    fixture.detectChanges();
  };
  return { fixture, http, el, load };
}

function text(node: Element | null | undefined): string {
  return (node?.textContent ?? '').replace(/\s+/g, ' ').trim();
}

function heads(el: HTMLElement): HTMLButtonElement[] {
  return Array.from(el.querySelectorAll<HTMLButtonElement>('.timeline-run__head'));
}

describe('IssueTimelineComponent', () => {
  it('labels the section with its Timeline heading and shows the legend of who held the issue', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([]));

    // Assert
    const section = el.querySelector('section')!;
    expect(text(el.querySelector(`#${section.getAttribute('aria-labelledby')}`))).toBe('Timeline');
    expect(Array.from(el.querySelectorAll('.timeline__legend li')).map(text)).toEqual(['Claude', 'Foundry code', 'Waiting', 'You']);
  });

  it('lists rounds newest first, the current one expanded and earlier ones folded to one line', () => {
    // Arrange
    const { el, load } = setup();
    const current = round(2, [run({ workerRunId: 'run-2' })], { current: true, endedAt: null, startedAt: new Date(Date.now() - 62.5 * 60_000).toISOString() });

    // Act
    load(timeline([current, round(1, [run(), run({ workerRunId: 'run-0' })], { totalCostUsd: 1.6 })]));

    // Assert
    const rounds = Array.from(el.querySelectorAll('.timeline__round-head'));
    expect(rounds.map((r) => r.getAttribute('aria-expanded'))).toEqual(['true', 'false']);
    expect(text(rounds[0])).toBe('Round 2 Checks failed 1h 2m 1 run $0.66');
    expect(text(rounds[1])).toBe('Round 1 Triaged and implemented 1h 2m 2 runs $1.60');
    expect(el.querySelectorAll('.timeline__round')[1].querySelector('fd-timeline-run')).toBeNull();
  });

  it('expands a folded round in place', () => {
    // Arrange
    const { fixture, el, load } = setup();
    load(timeline([round(2, [], { current: true, endedAt: null }), round(1, [run()])]));

    // Act
    el.querySelectorAll<HTMLButtonElement>('.timeline__round-head')[1].click();
    fixture.detectChanges();

    // Assert
    expect(el.querySelectorAll('.timeline__round-head')[1].getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelectorAll('.timeline__round')[1].querySelector('fd-timeline-run')).not.toBeNull();
  });

  it('opens the focus run and keeps every other run closed', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([round(1, [run({ workerRunId: 'run-a' }), run({ workerRunId: 'run-b' })], { current: true })], { focusRunId: 'run-b' }));

    // Assert
    expect(heads(el).map((h) => h.getAttribute('aria-expanded'))).toEqual(['false', 'true']);
  });

  it('opens the run a #run fragment names, expanding its folded round, and scrolls to it', async () => {
    // Arrange
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    const { fixture, el, load } = setup({ fragment: 'run-run-old' });

    // Act
    load(timeline([round(2, [run({ workerRunId: 'run-new' })], { current: true }), round(1, [run({ workerRunId: 'run-old' })])],
      { focusRunId: 'run-new' }));
    await fixture.whenStable();

    // Assert
    expect(el.querySelectorAll('.timeline__round-head')[1].getAttribute('aria-expanded')).toBe('true');
    expect(heads(el).map((h) => h.getAttribute('aria-expanded'))).toEqual(['true', 'true']);
    expect(scroll).toHaveBeenCalled();
    expect(el.querySelector('#run-run-old')).not.toBeNull();
  });

  it('shows a run head with its role, outcome, model, duration and cost', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([round(1, [run({ runKind: 'checks_fix', state: 'failed', failureCategory: 'mystery_token' })], { current: true })]));

    // Assert
    expect(text(heads(el)[0])).toBe('Fix checks Failed: Mystery token Opus 25m 0s $0.66');
  });

  it('names Claude as the holder of a run entry in text, not by its colour alone', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([round(1, [run()], { current: true })]));

    // Assert
    const entry = el.querySelector('.timeline__entry')!;
    expect(entry.classList).toContain('timeline__tone--claude');
    expect(text(entry.querySelector('.timeline__holder'))).toBe('Claude');
  });

  it('shows a steps entry as one line with its count, holder and duration, coloured by its bucket', () => {
    // Arrange
    const { el, load } = setup();
    const steps = {
      kind: 'steps',
      startedAt: T0,
      endedAt: '2026-01-01T00:18:00Z',
      durationMs: 1_080_000,
      bucket: 'foundry_code',
      loops: [{ steps: [{ state: 'rebase_pending', cause: 'before_ready' }, { state: 'checks_pending', cause: 'before_ready' }], count: 2 }],
    };

    // Act
    load(timeline([round(1, [steps], { current: true })]));

    // Assert
    const entry = el.querySelector('.timeline__entry')!;
    expect(text(entry)).toBe('Rebased before ready, checks before ready ×2 Foundry code 18m 0s');
    expect(entry.classList).toContain('timeline__tone--code');
  });

  it('renders a steps entry with an unknown bucket and state neutrally, keeping it', () => {
    // Arrange
    const { el, load } = setup();
    const steps = { kind: 'steps', startedAt: T0, endedAt: null, durationMs: null, bucket: 'novel', loops: [{ steps: [{ state: 'mark_ready', cause: null }], count: 1 }] };

    // Act
    load(timeline([round(1, [steps], { current: true })]));

    // Assert
    const entry = el.querySelector('.timeline__entry')!;
    expect(entry.classList).toContain('timeline__tone--neutral');
    expect(text(entry.querySelector('.timeline__steps-text'))).toBe('Mark ready');
  });

  it('shows a carried-over review as one line linking to its source run', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([round(1, [run({ workerRunId: 'r2', role: 'review', carriedOver: true, carriedFromRunId: 'r1' })], { current: true })]));

    // Assert
    expect(text(el.querySelector('.timeline-run__line'))).toBe('Review carried over: the patch was unchanged');
    expect(heads(el)).toEqual([]);
  });

  it('links a carried-over review to its source run on the issue page itself, not the app root', () => {
    // Arrange
    const { el, load } = setup();
    TestBed.inject(Location).go('/issues/f');

    // Act
    load(timeline([round(1, [run({ workerRunId: 'r2', role: 'review', carriedOver: true, carriedFromRunId: 'r1' })], { current: true })]));

    // Assert
    expect(el.querySelector('.timeline-run--carried a')?.getAttribute('href')).toBe('/issues/f#run-r1');
  });

  it('opens a carried-over review\'s source run in place, expanding its folded round, when its link is clicked', async () => {
    // Arrange
    const scroll = vi.fn();
    Element.prototype.scrollIntoView = scroll;
    const { fixture, el, load } = setup();
    load(timeline([
      round(2, [run({ workerRunId: 'r2', role: 'review', carriedOver: true, carriedFromRunId: 'r1' })], { current: true }),
      round(1, [run({ workerRunId: 'r1', role: 'review' })]),
    ]));
    const click = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });

    // Act
    el.querySelector('.timeline-run--carried a')!.dispatchEvent(click);
    fixture.detectChanges();
    await fixture.whenStable();

    // Assert
    expect(click.defaultPrevented).toBe(true);
    expect(el.querySelectorAll('.timeline__round-head')[1].getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('#run-r1 .timeline-run__head')?.getAttribute('aria-expanded')).toBe('true');
    expect(scroll).toHaveBeenCalled();
  });

  it('leaves a modified click on a carried-over review\'s link to the browser', () => {
    // Arrange
    const { el, load } = setup();
    load(timeline([
      round(2, [run({ workerRunId: 'r2', role: 'review', carriedOver: true, carriedFromRunId: 'r1' })], { current: true }),
      round(1, [run({ workerRunId: 'r1', role: 'review' })]),
    ]));
    const click = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0, ctrlKey: true });

    // Act
    el.querySelector('.timeline-run--carried a')!.dispatchEvent(click);

    // Assert
    expect(click.defaultPrevented).toBe(false);
  });

  it('shows an unanswered question as yours, open, as the last entry of its round', () => {
    // Arrange
    const { el, load } = setup();
    const question = {
      kind: 'person',
      at: T0,
      action: 'question',
      actor: null,
      state: null,
      cause: null,
      question: { questions: [{ $type: 'legacy', question: 'Which API?', context: '' }], askedAt: T0, answeredAt: null, input: null },
      feedback: null,
      decisions: [],
    };

    // Act
    load(timeline([round(1, [run(), question], { current: true })]));

    // Assert
    const last = el.querySelectorAll('.timeline__entry')[1];
    expect(last.classList).toContain('timeline__tone--you');
    expect(text(last.querySelector('.timeline__person-title'))).toBe('Questions waiting for your answer');
    expect(text(last.querySelector('.timeline__you'))).toBe('You');
    expect(text(last.querySelector('.pane-clarifications__chip'))).toBe('Open');
    expect(text(last.querySelector('.pane-clarifications__question-text'))).toBe('Which API?');
  });

  describe('across the clock tick', () => {
    beforeEach(() => {
      vi.useFakeTimers();
    });

    afterEach(() => {
      vi.useRealTimers();
    });

    it('keeps an answered question\'s open disclosure open', () => {
      // Arrange
      const { fixture, el, load } = setup();
      const answered = {
        kind: 'person',
        at: T0,
        action: 'question',
        actor: null,
        state: null,
        cause: null,
        question: {
          questions: [{
            $type: 'structured',
            question: 'Which API?',
            problem: 'Two exist.',
            impact: 'Clients break.',
            options: ['v1', 'v2'],
            recommendedOption: 'b',
            recommendationReason: 'Clients moved.',
            evidence: [],
          }],
          askedAt: T0,
          answeredAt: '2026-01-01T00:10:00Z',
          input: [{ kind: 'comments', text: 'Use v2.' }],
        },
        feedback: null,
        decisions: [],
      };
      load(timeline([round(1, [answered], { current: true })]));
      const details = el.querySelector<HTMLDetailsElement>('.pane-clarifications__question details')!;
      details.open = true;

      // Act
      vi.advanceTimersByTime(60_000);
      fixture.detectChanges();

      // Assert
      const after = el.querySelector<HTMLDetailsElement>('.pane-clarifications__question details')!;
      expect(after).toBe(details);
      expect(after.open).toBe(true);
    });
  });

  it('opens review feedback with the comments it consumed', () => {
    // Arrange
    const { el, load } = setup();
    const feedback = {
      kind: 'person',
      at: T0,
      action: 'feedback',
      actor: null,
      state: null,
      cause: null,
      question: null,
      feedback: { comments: [{ body: 'Rename it.', path: 'src/a.ts', line: 3 }], omittedCommentCount: 0 },
      decisions: [],
    };

    // Act
    load(timeline([round(2, [feedback, run()], { current: true, cause: 'review_feedback' })]));

    // Assert
    const first = el.querySelector('.timeline__entry')!;
    expect(text(first.querySelector('.timeline__person-title'))).toBe('Review feedback');
    expect(text(first.querySelector('.pane-clarifications__comment'))).toBe('Rename it.');
  });

  it('notes above the seam that steps before the log were not recorded', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline(
      [round(1, [run({ workerRunId: 'r2' })], { current: true }), round(null, [run()], { unrecorded: true, cause: null })],
      { recordedSince: '2026-11-24T10:00:00Z' },
    ));

    // Assert
    const seam = el.querySelector('.timeline__seam')!;
    expect(text(seam)).toBe("Steps before Nov 24, 2026 weren't recorded; runs are shown alone.");
    expect(seam.nextElementSibling?.textContent).toContain('Unrecorded runs');
  });

  it('shows no pre-log note when the log covers the issue', () => {
    // Arrange
    const { el, load } = setup();

    // Act
    load(timeline([round(1, [run()], { current: true })]));

    // Assert
    expect(el.querySelector('.timeline__seam')).toBeNull();
  });

  it('refetches the Timeline once per new detail, queueing one request behind the one in flight', () => {
    // Arrange
    const { fixture, http, load } = setup();
    load(timeline([]));

    // Act
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();

    // Assert
    http.expectOne('/api/issues/f/timeline').flush(timeline([]));
    http.expectOne('/api/issues/f/timeline').flush(timeline([]));
    http.expectNone('/api/issues/f/timeline');
  });
});

describe('IssueTimelineComponent opened runs', () => {
  function openRun(entry: Record<string, unknown>, detailRun: Record<string, unknown>, issueDetail: IssueDetail = detail) {
    const ctx = setup({ issueDetail });
    ctx.load(timeline([round(1, [run(entry)], { current: true })], { focusRunId: 'run-1' }));
    ctx.http.expectOne('/api/workers/runs/run-1').flush(workerRun(detailRun));
    ctx.fixture.detectChanges();
    return { ...ctx, body: ctx.el.querySelector('.timeline-run__body') as HTMLElement };
  }

  function rows(el: Element): string[] {
    return Array.from(el.querySelectorAll('.timeline-run__rows dt')).map((dt) => `${text(dt)}: ${text(dt.nextElementSibling)}`);
  }

  it('leads a newest triage run with its verdict, kind, demand, screenshots and what it decided without asking', () => {
    // Act
    const { body } = openRun(
      { role: 'triage', runKind: 'triage', decisions: [{ question: 'Which cap?', decision: 'Three.', ground: 'settled_business', evidence: [] }] },
      { role: 'triage' },
    );

    // Assert
    expect(rows(body).slice(0, 4)).toEqual([
      'Verdict: Ready',
      'Kind: Feature',
      'Demand: Routine: A small change.',
      'Screenshots: None: No UI.',
    ]);
    expect(text(body.querySelector('.timeline-run__label'))).toBe('Decided without asking');
    expect(text(body.querySelector('.pane-clarifications__decision'))).toContain('Which cap?');
  });

  it('leads an implement run with its commits, head, pull request summary and reverted files', () => {
    // Act
    const { body } = openRun({}, {
      publishedCommitSubjects: ['feat: add retry'],
      publish: { headSha: '6cd03cc1234567', headCommitUrl: 'https://github.com/acme/api/commit/6cd03cc', pullRequestUrl: null, branchCommitCount: 2 },
      pullRequestSummary: 'Adds a retry.',
      revertedFiles: [{ path: 'logo.png', reason: 'binary', sizeBytes: 10 }],
    });

    // Assert
    expect(text(body.querySelector('.timeline-run__commits'))).toBe('feat: add retry');
    expect(text(body.querySelector('.timeline-run__line'))).toBe('Head 6cd03cc 2 commits on the branch');
    expect(text(body.querySelector('.timeline-run__text'))).toBe('Adds a retry.');
    expect(body.querySelector('fd-reverted-files')).not.toBeNull();
  });

  it('names the reverted files in the run summary line once the run has loaded', () => {
    // Act
    const { el } = openRun({}, {
      publishedCommitSubjects: ['feat: add retry'],
      revertedFiles: [
        { path: 'a.png', reason: 'binary', sizeBytes: 10, sha256: 'e'.repeat(64), fileUrl: null },
        { path: 'b.png', reason: 'binary', sizeBytes: 10 },
      ],
    });

    // Assert
    expect(text(el.querySelector('.timeline-run__outcome'))).toBe('Pushed 1 commit, 2 files reverted');
  });

  it('leads a failed run with its failure category and summary', () => {
    // Act
    const { body } = openRun({ state: 'failed', failureCategory: 'timeout' }, {
      state: 'failed',
      failureCategory: 'timeout',
      failureSummary: 'The run timed out.',
      publishedCommitSubjects: ['wip'],
    });

    // Assert
    expect(body.firstElementChild?.classList).toContain('timeline-run__failure');
    expect(text(body.firstElementChild)).toContain('The run timed out.');
  });

  it('shows the run result in its opened content', () => {
    // Act
    const { body } = openRun({}, { resultText: 'Implemented the retry and its tests.' });

    // Assert
    const result = body.querySelector('.timeline-run__result');
    expect(text(result?.querySelector('.timeline-run__label'))).toBe('Run result');
    expect(text(result?.querySelector('.timeline-run__text'))).toBe('Implemented the retry and its tests.');
  });

  it('leaves the run result out when the run has none', () => {
    // Act
    const { body } = openRun({}, {});

    // Assert
    expect(body.querySelector('.timeline-run__result')).toBeNull();
  });

  it('folds model, tokens and cost under Run details, and says when the log is no longer kept', () => {
    // Act
    const { body } = openRun({}, { model: 'Opus', effort: 'high', friction: [{ category: 'missing_context', note: 'No docs.' }] });

    // Assert
    const details = body.querySelector('details.timeline-run__details')!;
    expect(text(details.querySelector('summary'))).toBe('Run details');
    expect(rows(details)).toEqual([
      'Model: Opus',
      'Effort: High',
      'Duration: 25m 0s',
      'Turns: 12',
      'Tokens: 1,000 input, 2,000 output',
      'Cost: $0.66',
    ]);
    expect(text(details)).toContain('No docs.');
    expect(text(details.querySelector('.timeline-run__note'))).toBe('Log no longer kept');
  });

  it('refetches an open run only when the Timeline reports its state changed', () => {
    // Arrange
    const { fixture, http, load } = openRun({ state: 'running', endedAt: null, durationMs: null }, { state: 'running' });

    // Act
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();
    load(timeline([round(1, [run({ state: 'running', endedAt: null, durationMs: null })], { current: true })]));
    http.expectNone('/api/workers/runs/run-1');
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();
    load(timeline([round(1, [run()], { current: true })]));

    // Assert
    http.expectOne('/api/workers/runs/run-1');
  });
});

describe('IssueTimelineComponent live run', () => {
  const completed = { ...detail, state: 'completed' } as unknown as IssueDetail;

  it('opens the running run with live activity while a worker runs, and settles it in place when it ends', () => {
    // Arrange
    const { fixture, http, el, load } = setup({ working: true });
    load(timeline([round(1, [run({ state: 'running', endedAt: null, durationMs: null })], { current: true, endedAt: null })]));
    const liveHead = heads(el)[0];

    // Assert
    expect(liveHead.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('.timeline-run__body fd-pane-activity')).not.toBeNull();

    // Act
    fixture.componentRef.setInput('working', false);
    fixture.componentRef.setInput('detail', { ...detail });
    fixture.detectChanges();
    load(timeline([round(1, [run()], { current: true, endedAt: null })]));
    http.match('/api/workers/runs/run-1').filter((request) => !request.cancelled).forEach((request) => request.flush(workerRun()));
    fixture.detectChanges();

    // Assert
    expect(heads(el)[0]).toBe(liveHead);
    expect(liveHead.getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('fd-pane-activity')).toBeNull();
    expect(el.querySelector('details.timeline-run__details')).not.toBeNull();
  });

  it('shows a running post-mortem live on a completed issue', () => {
    // Act
    const { el, load } = setup({ working: false, issueDetail: completed });
    load(timeline([round(1, [
      run(),
      run({ workerRunId: 'run-pm', role: 'postmortem', runKind: 'postmortem', state: 'running', endedAt: null, durationMs: null }),
    ], { current: true, endedAt: null })]));

    // Assert
    expect(heads(el)[1].getAttribute('aria-expanded')).toBe('true');
    expect(el.querySelector('.timeline-run__body fd-pane-activity')).not.toBeNull();
  });

  it('keeps an unended run of any other role closed while no worker runs', () => {
    // Act
    const { el, load } = setup({ working: false });
    load(timeline([round(1, [run({ state: 'running', endedAt: null, durationMs: null })], { current: true, endedAt: null })]));

    // Assert
    expect(heads(el)[0].getAttribute('aria-expanded')).toBe('false');
    expect(el.querySelector('fd-pane-activity')).toBeNull();
  });

  it('retries a post-mortem diagnosis that is not stored yet until it arrives', () => {
    vi.useFakeTimers();
    try {
      // Arrange
      const { fixture, http, el, load } = setup({ issueDetail: completed });
      load(timeline(
        [round(1, [run({ workerRunId: 'run-pm', role: 'postmortem', runKind: 'postmortem' })], { current: true, endedAt: null })],
        { focusRunId: 'run-pm' },
      ));
      http.expectOne('/api/workers/runs/run-pm').flush(workerRun({ workerRunId: 'run-pm', role: 'postmortem' }));
      http.expectOne('/api/issues/f/diagnosis').flush(null, { status: 404, statusText: 'Not Found' });
      fixture.detectChanges();
      expect(text(el.querySelector('.timeline-run__body'))).not.toContain('Missing tests');

      // Act
      vi.advanceTimersByTime(3_000);
      http.expectOne('/api/issues/f/diagnosis').flush({
        issueId: 'f',
        workerRunId: 'run-pm',
        category: 'Missing tests',
        summary: 'The run added no tests.',
        evidence: [],
        friction: [],
        diagnosedAt: T0,
      });
      fixture.detectChanges();

      // Assert
      expect(text(el.querySelector('.timeline-run__body'))).toContain('Missing tests');
      vi.advanceTimersByTime(60_000);
      http.expectNone('/api/issues/f/diagnosis');
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('IssueTimelineComponent clarification announcements', () => {
  const question = { $type: 'legacy', question: 'Which API?', context: 'Two exist.', recommendation: 'The v2 one.' };

  function clarification(overrides: Record<string, unknown> = {}) {
    return { questions: [question], input: null, askedAt: T0, answeredAt: null, decisions: [], ...overrides };
  }

  function withClarifications(clarifications: unknown[], state = 'queued'): IssueDetail {
    return { ...detail, state, clarifications } as unknown as IssueDetail;
  }

  function status(el: HTMLElement): string {
    return text(el.querySelector('.timeline__announcement[role="status"]'));
  }

  it('announces nothing for the clarifications the page first shows', () => {
    // Act
    const { el } = setup({ issueDetail: withClarifications([clarification()], 'awaiting_input') });

    // Assert
    expect(status(el)).toBe('');
  });

  it('announces a round being answered', () => {
    // Arrange
    const { fixture, el } = setup({ issueDetail: withClarifications([clarification()], 'awaiting_input') });

    // Act
    fixture.componentRef.setInput('detail', withClarifications([
      clarification({ input: [{ kind: 'comments', text: 'Use v2.' }], answeredAt: '2026-01-02T09:00:00Z' }),
    ]));
    fixture.detectChanges();

    // Assert
    expect(status(el)).toBe('Clarification round 1 answered.');
  });

  it('announces a round opening, keeping the round it saw across a reload', () => {
    // Arrange
    const answered = clarification({ input: [{ kind: 'comments', text: 'Use v2.' }], answeredAt: '2026-01-01T14:00:00Z' });
    const { fixture, el } = setup({ issueDetail: withClarifications([answered]) });
    fixture.componentRef.setInput('detail', null);
    fixture.detectChanges();

    // Act
    fixture.componentRef.setInput('detail', withClarifications([answered, clarification({ askedAt: '2026-01-02T09:00:00Z' })], 'awaiting_input'));
    fixture.detectChanges();

    // Assert
    expect(status(el)).toBe('Clarification round 2 opened.');
  });

  it('announces a decided round with its count', () => {
    // Arrange
    const { fixture, el } = setup({ issueDetail: withClarifications([]) });
    const decision = { question: 'Which retry cap?', decision: 'Three attempts.', ground: 'settled_business', evidence: [] };

    // Act
    fixture.componentRef.setInput('detail', withClarifications([
      clarification({ questions: [], decisions: [decision, { ...decision, question: 'Which log level?' }] }),
    ]));
    fixture.detectChanges();

    // Assert
    expect(status(el)).toBe('Triage decided 2 questions in round 1.');
  });

  it('announces review feedback with its round number', () => {
    // Arrange
    const answered = clarification({ input: [{ kind: 'comments', text: 'ok' }], answeredAt: '2026-01-01T14:00:00Z' });
    const { fixture, el } = setup({ issueDetail: withClarifications([answered]) });
    const feedback = { comments: [{ body: 'Use a date picker.', path: null, line: null }], omittedCommentCount: 0 };

    // Act
    fixture.componentRef.setInput('detail', withClarifications([answered, clarification({ questions: [], askedAt: '2026-01-02T09:00:00Z', feedback })]));
    fixture.detectChanges();

    // Assert
    expect(status(el)).toBe('Round 2: review feedback received.');
  });
});
