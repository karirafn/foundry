import { TestBed } from '@angular/core/testing';
import { WritableSignal, computed, signal } from '@angular/core';
import { vi } from 'vitest';
import { IssueSummary } from '../issues/issue.model';
import { LifecycleStep } from '../issues/lifecycle.model';
import { IssueService } from '../issues/issue.service';
import { WorkerSignalRService } from '../../core/services/worker-signalr.service';
import { AgentActivity } from '../../core/models/agent-activity.model';
import { IssueSignalRService } from '../../core/services/issue-signalr.service';
import {
  FakeConnectionGate,
  provideFakeConnectionGate,
} from '../../core/testing/fake-connection-gate';
import { RepositorySummary } from '../settings/repositories/repository.model';
import { RepositoryService } from '../settings/repositories/repository.service';
import { BoardGroupsView, BoardStateService } from './board-state.service';
import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { FakeHubTransport, provideFakeHubs } from '../../core/testing/fake-hub-transport';
import { LastAudit } from '../suggestions/audit-strip/audit-schedule.model';

function onStep(step: string, phase: LifecycleStep['phase'] = 'running'): LifecycleStep {
  return { step, actor: 'code', status: 'current', phase };
}

function buildIssue(overrides: Partial<IssueSummary> = {}): IssueSummary {
  const unstarted = overrides.awaitsDispatch === true || overrides.waitsOnBlockers === true;
  const state = overrides.state ?? 'in_progress';
  return {
    startedAt: unstarted ? null : '2026-01-01T00:00:00Z',
    holdsSlot: !unstarted && /in_progress$/.test(state) && overrides.publishPhase == null,
    id: 'issue-1',
    issueNumber: 1,
    title: 'An issue',
    state: 'in_progress',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/1',
    repositoryEligibilityStatus: 'eligible',
    stage: 'implement',
    needsAction: false,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: 'fresh',
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    ...overrides,
  };
}

interface FakeTransition {
  ready: Promise<void>;
  updateCallbackDone: Promise<void>;
  finished: Promise<void>;
}

interface Harness {
  service: BoardStateService;
  issues: WritableSignal<IssueSummary[]>;
  initialLoading: WritableSignal<boolean>;
  gate: FakeConnectionGate;
  hubHandlers: Map<string, (data: IssueSummary) => void>;
  repositories: WritableSignal<RepositorySummary[]>;
  activities: WritableSignal<ReadonlyMap<string, AgentActivity>>;
  suggestionsHub: FakeHubTransport;
}

function buildActivity(overrides: Partial<AgentActivity> = {}): AgentActivity {
  return {
    workerRunId: 'run-1',
    issueId: 'issue-1',
    role: 'implement',
    createdAt: '2026-01-01T00:00:00Z',
    lastEventAt: null,
    tasks: [],
    currentTask: null,
    completedTaskCount: 0,
    subagents: [],
    inFlightTool: null,
    tokens: { inputTokens: 0, outputTokens: 0 },
    backgroundTasks: [],
    ...overrides,
  };
}

function setup(): Harness {
  const issues = signal<IssueSummary[]>([]);
  const activities = signal<ReadonlyMap<string, AgentActivity>>(new Map());
  const initialLoading = signal(true);
  const gate = new FakeConnectionGate();
  const hubHandlers = new Map<string, (data: IssueSummary) => void>();
  const repositories = signal<RepositorySummary[]>([]);
  const suggestionsHub = new FakeHubTransport();
  const issueService = {
    issues,
    initialLoading,
    eligibleQueuedIssues: computed(() =>
      issues().filter((i) => i.awaitsDispatch && i.state !== 'blocked'),
    ),
  };
  TestBed.configureTestingModule({
    providers: [
      BoardStateService,
      provideHttpClient(),
      provideHttpClientTesting(),
      provideFakeHubs({ suggestions: suggestionsHub }),
      provideFakeConnectionGate(gate),
      { provide: IssueService, useValue: issueService },
      { provide: RepositoryService, useValue: { repositories } },
      {
        provide: WorkerSignalRService,
        useValue: { agentActivityForIssue: (id: string) => activities().get(id) ?? null },
      },
      {
        provide: IssueSignalRService,
        useValue: {
          on: (method: string, cb: (data: IssueSummary) => void) => hubHandlers.set(method, cb),
          off: (method: string) => hubHandlers.delete(method),
        },
      },
    ],
  });
  return {
    service: TestBed.inject(BoardStateService),
    issues,
    initialLoading,
    gate,
    hubHandlers,
    repositories,
    activities,
    suggestionsHub,
  };
}

const REQUESTED_AUDIT: LastAudit = {
  status: 'requested',
  result: 'running',
  workerRunId: null,
  startedAt: '2026-12-07T12:12:30Z',
  claimedAt: null,
  runStartedAt: null,
  endedAt: null,
  sourceHost: 'github.com',
  sourceUnavailableReason: null,
  failureCategory: null,
  counts: null,
  summary: null,
  friction: [],
  failedDuring: null,
  failureReason: null,
};

const CLAIMED_AUDIT: LastAudit = {
  ...REQUESTED_AUDIT,
  status: 'claimed',
  workerRunId: 'run-audit',
  claimedAt: '2026-12-07T12:20:43Z',
};

// Pushes a snapshot and lets its batching window close, so each push is a batch of its own.
async function pushAudit(h: Harness, audit: LastAudit): Promise<void> {
  h.suggestionsHub.emit('AuditUpdated', audit);
  TestBed.tick();
  await vi.advanceTimersByTimeAsync(150);
}

// jsdom has no matchMedia; the board reads the setting through the document's window.
function prefersReducedMotion(): void {
  vi.stubGlobal('matchMedia', (query: string) => ({ matches: query === '(prefers-reduced-motion: reduce)' }));
}

function load(h: Harness, issues: IssueSummary[]): void {
  h.issues.set(issues);
  h.initialLoading.set(false);
  TestBed.tick();
}

function change(h: Harness, issues: IssueSummary[]): void {
  h.issues.set(issues);
  TestBed.tick();
}

function idsIn(
  bands: BoardGroupsView,
  band: 'needs' | 'started' | 'queue',
): string[] {
  return bands[band].map((item) => item.issue.id);
}

function stubViewTransition(make: () => FakeTransition = resolvedTransition) {
  const start = vi.fn((update: () => Promise<void> | void) => {
    void update();
    return make();
  });
  (document as unknown as { startViewTransition?: unknown }).startViewTransition = start;
  return start;
}

function resolvedTransition(): FakeTransition {
  return {
    ready: Promise.resolve(),
    updateCallbackDone: Promise.resolve(),
    finished: Promise.resolve(),
  };
}

describe('BoardStateService', () => {
  beforeEach(() => vi.useFakeTimers());

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    delete (document as unknown as { startViewTransition?: unknown }).startViewTransition;
  });

  it('renders the first load straight away', () => {
    // Arrange
    const h = setup();

    // Act
    load(h, [buildIssue({ id: 'a' })]);

    // Assert
    expect(idsIn(h.service.groups(), 'started')).toEqual(['a']);
  });

  it('renders nothing while the first load is pending', () => {
    // Arrange
    const h = setup();

    // Act
    h.issues.set([buildIssue({ id: 'a' })]);
    TestBed.tick();

    // Assert
    expect(idsIn(h.service.groups(), 'started')).toEqual([]);
  });

  it('holds a later change until the batching window closes', () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    vi.advanceTimersByTime(149);

    // Assert
    expect(idsIn(h.service.groups(), 'needs')).toEqual([]);
  });

  it('applies a change 150 ms after the last one', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
  });

  it('applies a burst of changes no later than 500 ms after the first', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);

    // Act
    for (let i = 0; i < 5; i++) {
      change(h, [buildIssue({ id: 'a', title: `t${i}` })]);
      await vi.advanceTimersByTimeAsync(100);
    }

    // Assert
    expect(h.service.groups().started[0].issue.title).toBe('t4');
  });

  it('runs the placement changes of one window as one view transition', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' }), buildIssue({ id: 'b' })]);
    const start = stubViewTransition();

    // Act
    change(h, [
      buildIssue({ id: 'a', needsAction: true, state: 'failed' }),
      buildIssue({ id: 'b' }),
    ]);
    change(h, [
      buildIssue({ id: 'a', needsAction: true, state: 'failed' }),
      buildIssue({ id: 'b', stage: 'merge', state: 'review', needsAction: true }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).toHaveBeenCalledTimes(1);
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a', 'b']);
  });

  it('applies a change that moves no card without a view transition', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    const start = stubViewTransition();

    // Act
    change(h, [buildIssue({ id: 'a', title: 'Renamed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).not.toHaveBeenCalled();
    expect(h.service.groups().started[0].issue.title).toBe('Renamed');
  });

  it('applies changes without animation when the browser has no view transitions', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);

    // Act
    change(h, [buildIssue({ id: 'a', stage: 'merge', state: 'review', needsAction: true })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
  });

  it('catches the AbortError of a skipped transition', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    const abort = new DOMException('Skipped', 'AbortError');
    stubViewTransition(() => ({
      ready: Promise.reject(abort),
      updateCallbackDone: Promise.reject(abort),
      finished: Promise.reject(abort),
    }));
    const error = vi.spyOn(console, 'error').mockImplementation(() => {});

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(error).not.toHaveBeenCalled();
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
  });

  it('snaps without a transition or arrival while the gate is not live', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    const start = stubViewTransition();
    h.gate.phase.set('reloading');
    TestBed.tick();

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);

    // Assert: applied at once, before any debounce.
    expect(start).not.toHaveBeenCalled();
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
    expect(h.service.groups().needs[0].arrived).toBe(false);
    expect(h.service.glided()).toBe(false);
  });

  it('announces nothing for a batch applied while the gate is not live', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    h.gate.phase.set('reloading');
    TestBed.tick();

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);

    // Assert
    expect(h.service.announcement()).toBe('');
  });

  it('glides again once the gate is live', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    const start = stubViewTransition();
    h.gate.phase.set('reloading');
    TestBed.tick();
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    h.gate.phase.set('live');
    TestBed.tick();

    // Act
    change(h, [buildIssue({ id: 'a' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).toHaveBeenCalledTimes(1);
  });

  it('does not bring a cleared completion ghost back after a snap', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' }), buildIssue({ id: 'b' })]);
    h.hubHandlers.get('IssueUpdated')!(buildIssue({ id: 'a', state: 'completed' }));
    h.issues.set([buildIssue({ id: 'b' })]);
    h.service.resync();

    // Act
    await vi.advanceTimersByTimeAsync(1_200);

    // Assert
    expect(idsIn(h.service.groups(), 'started')).toEqual(['b']);
  });

  it('renders the latest data at once on resync, without waiting for its effects', () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    const start = stubViewTransition();

    // Act
    h.issues.set([buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    h.service.resync();

    // Assert
    expect(start).not.toHaveBeenCalled();
    expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
    expect(h.service.groups().needs[0].arrived).toBe(false);
  });

  it('marks a card that starts needing a person as arrived', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);

    // Act
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.groups().needs[0].arrived).toBe(true);
  });

  it('keeps the arrival through the three beacon pulses', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Act
    await vi.advanceTimersByTimeAsync(4_400);

    // Assert
    expect(h.service.groups().needs[0].arrived).toBe(true);
  });

  it('clears the arrival once the beacon has pulsed three times after the glide', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a' })]);
    change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Act
    await vi.advanceTimersByTimeAsync(4_500);

    // Assert
    expect(h.service.groups().needs[0].arrived).toBe(false);
  });

  it('does not mark cards that already needed a person on the first load', () => {
    // Arrange
    const h = setup();

    // Act
    load(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);

    // Assert
    expect(h.service.groups().needs[0].arrived).toBe(false);
  });

  it('announces a card that starts needing a person', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a', issueNumber: 142 })]);

    // Act
    change(h, [buildIssue({ id: 'a', issueNumber: 142, needsAction: true, state: 'failed' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#142 needs you: Failed');
  });

  it('announces the new step of an issue whose step changes', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 60,
        state: 'checks_pending',
        lifecycle: [onStep('checks')],
      }),
    ]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        issueNumber: 60,
        state: 'rebase_pending',
        lifecycle: [onStep('rebase')],
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#60 Rebase');
  });

  it('announces the phase of a step whose phase changes', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 61,
        state: 'checks_pending',
        lifecycle: [onStep('publish')],
      }),
    ]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        issueNumber: 61,
        state: 'checks_pending',
        lifecycle: [onStep('publish', 'retrying')],
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#61 Publish, retrying');
  });

  it('announces a new round', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 62,
        state: 'checks_pending',
        lifecycle: [onStep('checks')],
      }),
    ]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        issueNumber: 62,
        state: 'checks_pending',
        round: 2,
        lifecycle: [onStep('checks')],
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#62 Checks, round 2');
  });

  it('does not announce a step that has not changed', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a', state: 'checks_pending', lifecycle: [onStep('checks')] })]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        state: 'checks_pending',
        title: 'Renamed',
        lifecycle: [onStep('checks')],
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('');
  });

  it('announces an arrival in Needs you once, not its new step as well', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 63,
        state: 'checks_pending',
        lifecycle: [onStep('checks')],
      }),
    ]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        issueNumber: 63,
        state: 'failed',
        needsAction: true,
        lifecycle: [onStep('implement', 'failed')],
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#63 needs you: Failed');
  });

  describe('completion', () => {
    function complete(h: Harness, issue: IssueSummary): void {
      const completed = {
        ...issue,
        state: 'completed' as const,
        stage: 'done' as const,
        needsAction: false,
      };
      h.hubHandlers.get('IssueUpdated')?.(completed);
      change(
        h,
        h.issues().filter((i) => i.id !== issue.id),
      );
    }

    it('keeps a confirming ghost of a completed card where it was', async () => {
      // Arrange
      const h = setup();
      const review = buildIssue({
        id: 'a',
        stage: 'merge',
        state: 'review',
        needsAction: true,
      });
      load(h, [
        buildIssue({ id: 'z', stage: 'merge', state: 'review', needsAction: true }),
        review,
      ]);

      // Act
      complete(h, review);
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      const needs = h.service.groups().needs;
      expect(needs.map((c) => [c.issue.id, c.phase])).toEqual([
        ['z', 'live'],
        ['a', 'confirm'],
      ]);
    });

    it('holds the completed summary in the ghost, so its rail reaches Done', async () => {
      // Arrange
      const h = setup();
      const merging = buildIssue({
        id: 'a',
        state: 'merge_pending',
        stage: 'merge',
        lifecycle: [onStep('merge')],
      });
      load(h, [merging]);

      // Act
      complete(h, {
        ...merging,
        lifecycle: [{ step: 'done', actor: 'code', status: 'current', phase: null }],
      });
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      const ghost = h.service.groups().started[0];
      expect(ghost.phase).toBe('confirm');
      expect(ghost.issue.lifecycle?.[0].step).toBe('done');
    });

    it('collapses the ghost after 1200 ms', async () => {
      // Arrange
      const h = setup();
      const review = buildIssue({
        id: 'a',
        stage: 'merge',
        state: 'review',
        needsAction: true,
      });
      load(h, [review]);
      complete(h, review);

      // Act
      await vi.advanceTimersByTimeAsync(1200);

      // Assert
      expect(h.service.groups().needs[0].phase).toBe('collapse');
    });

    it('removes the card once the collapse has run', async () => {
      // Arrange
      const h = setup();
      const review = buildIssue({
        id: 'a',
        stage: 'merge',
        state: 'review',
        needsAction: true,
      });
      load(h, [review]);
      complete(h, review);

      // Act
      await vi.advanceTimersByTimeAsync(1200 + 180);

      // Assert
      expect(h.service.groups().needs).toEqual([]);
    });

    it('announces the completion', async () => {
      // Arrange
      const h = setup();
      const review = buildIssue({
        id: 'a',
        issueNumber: 139,
        stage: 'merge',
        state: 'review',
        needsAction: true,
      });
      load(h, [review]);

      // Act
      complete(h, review);
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      expect(h.service.announcement()).toBe('#139 completed');
    });

    it('records no completion for a push that still awaits the post-mortem', async () => {
      // Arrange
      const h = setup();
      const started = buildIssue({ id: 'a', issueNumber: 139, stage: 'merge', state: 'review' });
      load(h, [started]);

      // Act
      h.hubHandlers.get('IssueUpdated')?.({
        ...started,
        state: 'completed',
        stage: 'done',
        awaitsPostmortem: true,
      });
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      expect(h.service.announcement()).toBe('');
      expect(h.service.groups().started.map((c) => c.phase)).toEqual(['live']);
    });

    it('announces completion when a reload removes a completed issue that was awaiting its post-mortem', async () => {
      // Arrange
      const h = setup();
      const awaiting = buildIssue({
        id: 'a',
        issueNumber: 139,
        stage: 'done',
        state: 'completed',
        awaitsPostmortem: true,
      });
      load(h, [awaiting]);

      // Act
      change(h, []);
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      expect(h.service.announcement()).toBe('#139 completed');
      expect(h.service.groups().started.map((c) => c.phase)).toEqual(['confirm']);
    });

    it('lets a card that leaves for another reason go without a ghost', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a' })]);

      // Act
      change(h, []);
      await vi.advanceTimersByTimeAsync(150);

      // Assert
      expect(idsIn(h.service.groups(), 'started')).toEqual([]);
    });
  });

  describe('the audit', () => {
    afterEach(() => vi.unstubAllGlobals());

    it('places a requested audit in Pipeline and counts it', async () => {
      // Arrange
      const h = setup();
      load(h, []);

      // Act
      await pushAudit(h, REQUESTED_AUDIT);

      // Assert
      expect(h.service.groups().audit).toEqual({
        band: 'queue',
        startedAt: REQUESTED_AUDIT.startedAt,
        sourceHost: 'github.com',
        moved: false,
      });
      expect(h.service.itemCount()).toBe(1);
    });

    it('places a claimed audit in In progress by its run', async () => {
      // Arrange
      const h = setup();
      load(h, []);
      await pushAudit(h, REQUESTED_AUDIT);

      // Act
      await pushAudit(h, CLAIMED_AUDIT);

      // Assert
      expect(h.service.groups().audit).toMatchObject({ band: 'started', workerRunId: 'run-audit' });
    });

    it('drops an audit that ended from the board', async () => {
      // Arrange
      const h = setup();
      load(h, []);
      await pushAudit(h, CLAIMED_AUDIT);

      // Act
      await pushAudit(h, { ...CLAIMED_AUDIT, status: 'completed', result: 'completed', endedAt: '2026-12-07T12:21:30Z' });

      // Assert
      expect(h.service.groups().audit).toBeNull();
      expect(h.service.itemCount()).toBe(0);
    });

    it('glides the audit from Pipeline to In progress when it is claimed', async () => {
      // Arrange
      const h = setup();
      load(h, []);
      await pushAudit(h, REQUESTED_AUDIT);
      const start = stubViewTransition();

      // Act
      await pushAudit(h, CLAIMED_AUDIT);

      // Assert
      expect(start).toHaveBeenCalledTimes(1);
      expect(h.service.glided()).toBe(true);
    });

    it('glides the claim and an issue move of the same window as one transition', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a' })]);
      await pushAudit(h, REQUESTED_AUDIT);
      const start = stubViewTransition();

      // Act
      change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
      await pushAudit(h, CLAIMED_AUDIT);

      // Assert
      expect(start).toHaveBeenCalledTimes(1);
      expect(idsIn(h.service.groups(), 'needs')).toEqual(['a']);
      expect(h.service.groups().audit?.band).toBe('started');
    });

    it('applies a claim that lands during an issue glide once that glide finishes', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a' })]);
      await pushAudit(h, REQUESTED_AUDIT);
      let finish: () => void = () => undefined;
      const start = stubViewTransition(() => ({
        ready: Promise.resolve(),
        updateCallbackDone: Promise.resolve(),
        finished: new Promise<void>((resolve) => (finish = resolve)),
      }));
      change(h, [buildIssue({ id: 'a', needsAction: true, state: 'failed' })]);
      await vi.advanceTimersByTimeAsync(150);

      // Act
      await pushAudit(h, CLAIMED_AUDIT);
      await vi.advanceTimersByTimeAsync(500);
      const auditDuringGlide = h.service.groups().audit?.band;
      finish();
      await vi.advanceTimersByTimeAsync(0);

      // Assert
      expect(auditDuringGlide).toBe('queue');
      expect(start).toHaveBeenCalledTimes(2);
      expect(h.service.groups().audit?.band).toBe('started');
    });

    it('skips the glide under reduced motion and fades the audit row in instead', async () => {
      // Arrange
      const h = setup();
      load(h, []);
      await pushAudit(h, REQUESTED_AUDIT);
      const start = stubViewTransition();
      prefersReducedMotion();

      // Act
      await pushAudit(h, CLAIMED_AUDIT);

      // Assert
      expect(start).not.toHaveBeenCalled();
      expect(h.service.groups().audit).toMatchObject({ band: 'started', moved: true });
    });

    it('skips the glide while the side sheet covers the board', async () => {
      // Arrange
      const h = setup();
      load(h, []);
      await pushAudit(h, REQUESTED_AUDIT);
      const start = stubViewTransition();
      h.service.sheetCoversBoard.set(true);

      // Act
      await pushAudit(h, CLAIMED_AUDIT);

      // Assert
      expect(start).not.toHaveBeenCalled();
      expect(h.service.groups().audit?.band).toBe('started');
    });
  });

  it('still shows a card with an unknown stage, without a warning', () => {
    // Arrange
    const h = setup();
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {});

    // Act
    load(h, [buildIssue({ id: 'a', stage: null })]);

    // Assert
    expect(idsIn(h.service.groups(), 'started')).toEqual(['a']);
    expect(warn).not.toHaveBeenCalled();
  });

  it('counts every alert and item on the board', () => {
    // Arrange
    const h = setup();

    // Act
    load(h, [
      buildIssue({
        id: 'a',
        awaitsDispatch: true,
        runKind: 'fresh',
        state: 'queued',
        repositoryEligibilityStatus: 'ineligible',
      }),
      buildIssue({ id: 'b', needsAction: true, state: 'failed' }),
      buildIssue({ id: 'c' }),
    ]);

    // Assert
    expect(h.service.itemCount()).toBe(4);
  });

  it('places the issues in their groups', () => {
    // Arrange
    const h = setup();

    // Act
    load(h, [
      buildIssue({ id: 'n', needsAction: true, state: 'failed' }),
      buildIssue({ id: 'w' }),
      buildIssue({ id: 's', state: 'checks_pending' }),
      buildIssue({ id: 'p', state: 'queued', awaitsDispatch: true, runKind: 'fresh' }),
      buildIssue({
        id: 'b',
        state: 'blocked',
        awaitsDispatch: true,
        runKind: 'fresh',
        waitsOnBlockers: true,
      }),
    ]);

    // Assert
    const bands = h.service.groups();
    expect([
      idsIn(bands, 'needs'),
      idsIn(bands, 'started'),
      idsIn(bands, 'queue'),
    ]).toEqual([['n'], ['w', 's'], ['p', 'b']]);
  });

  it('applies a pipeline renumbering without a view transition', async () => {
    // Arrange
    const h = setup();
    const a = buildIssue({ id: 'a', state: 'queued', awaitsDispatch: true, runKind: 'fresh' });
    const b = buildIssue({ id: 'b', state: 'queued', awaitsDispatch: true, runKind: 'fresh' });
    load(h, [a, b]);
    const start = stubViewTransition();

    // Act
    change(h, [b, a]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).not.toHaveBeenCalled();
    expect(idsIn(h.service.groups(), 'queue')).toEqual(['b', 'a']);
  });

  it('glides a band change even while the pipeline renumbers', async () => {
    // Arrange
    const h = setup();
    const queued = Array.from({ length: 20 }, (_, i) =>
      buildIssue({ id: `q${i}`, state: 'queued', awaitsDispatch: true, runKind: 'fresh' }),
    );
    load(h, [buildIssue({ id: 'w' }), ...queued]);
    const start = stubViewTransition();

    // Act
    change(h, [buildIssue({ id: 'w', needsAction: true, state: 'failed' }), ...queued.reverse()]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).toHaveBeenCalledTimes(1);
  });

  it('snaps when more than 12 cards change band', async () => {
    // Arrange
    const h = setup();
    const running = Array.from({ length: 13 }, (_, i) => buildIssue({ id: `w${i}` }));
    load(h, running);
    const start = stubViewTransition();

    // Act
    change(
      h,
      running.map((i) => ({ ...i, needsAction: true, state: 'failed' as const })),
    );
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).not.toHaveBeenCalled();
    expect(h.service.groups().needs).toHaveLength(13);
  });

  it('announces a worker that starts', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 7,
        state: 'queued',
        awaitsDispatch: true,
        runKind: 'fresh',
      }),
    ]);

    // Act
    change(h, [buildIssue({ id: 'a', issueNumber: 7, state: 'in_progress' })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#7 started: implement');
  });

  it('does not announce a start when a started issue changes state without taking a slot', async () => {
    // Arrange
    const h = setup();
    load(h, [buildIssue({ id: 'a', issueNumber: 7, state: 'checks_pending', holdsSlot: false })]);

    // Act
    change(h, [buildIssue({ id: 'a', issueNumber: 7, state: 'review_queued', holdsSlot: false })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).not.toContain('started');
  });

  it('keeps a started issue in its Started row without a glide while it changes between states', async () => {
    // Arrange
    const start = stubViewTransition();
    const h = setup();
    load(h, [buildIssue({ id: 'a', issueNumber: 7, state: 'checks_pending', holdsSlot: false })]);

    // Act
    change(h, [buildIssue({ id: 'a', issueNumber: 7, state: 'review_queued', holdsSlot: false })]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(start).not.toHaveBeenCalled();
    expect(idsIn(h.service.groups(), 'started')).toEqual(['a']);
  });

  it('announces a revision that starts with its run kind', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        issueNumber: 8,
        state: 'revision_queued',
        awaitsDispatch: true,
        runKind: 'checks_fix',
      }),
    ]);

    // Act
    change(h, [
      buildIssue({ id: 'a', issueNumber: 8, state: 'revision_in_progress', runKind: 'checks_fix' }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe('#8 started: checks fix');
  });

  it('announces a repository that newly holds issues', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        state: 'queued',
        awaitsDispatch: true,
        runKind: 'fresh',
        repositorySlug: 'acme/web',
      }),
    ]);

    // Act
    change(h, [
      buildIssue({
        id: 'a',
        state: 'queued',
        awaitsDispatch: true,
        runKind: 'fresh',
        repositorySlug: 'acme/web',
        repositoryEligibilityStatus: 'ineligible',
      }),
    ]);
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.announcement()).toBe("web can't be worked on");
  });

  it('fills an alert from the repository list once it loads', async () => {
    // Arrange
    const h = setup();
    load(h, [
      buildIssue({
        id: 'a',
        state: 'queued',
        awaitsDispatch: true,
        runKind: 'fresh',
        repositoryEligibilityStatus: 'ineligible',
      }),
    ]);

    // Act
    h.repositories.set([
      {
        id: 'repo-1',
        slug: 'acme/api',
        eligibility: {
          status: 'ineligible',
          violations: [{ rule: 'r', description: 'Require pull requests' }],
          reason: null,
        },
      } as RepositorySummary,
    ]);
    TestBed.tick();
    await vi.advanceTimersByTimeAsync(150);

    // Assert
    expect(h.service.groups().alerts[0].firstViolation).toBe('Require pull requests');
  });

  it('stops listening to the hub when destroyed', () => {
    // Arrange
    const h = setup();

    // Act
    TestBed.resetTestingModule();

    // Assert
    expect(h.hubHandlers.has('IssueUpdated')).toBe(false);
  });

  describe('clock and silence', () => {
    const START = Date.parse('2026-01-01T12:00:00Z');

    function silentRun(
      h: Harness,
      issueId: string,
      workerRunId: string,
      lastEventAt: string,
    ): void {
      h.activities.update((current) =>
        new Map(current).set(issueId, buildActivity({ issueId, workerRunId, lastEventAt })),
      );
      TestBed.tick();
    }

    beforeEach(() => vi.setSystemTime(START));

    it('ticks the shared clock every second', async () => {
      // Arrange
      const h = setup();

      // Act
      await vi.advanceTimersByTimeAsync(1000);

      // Assert
      expect(h.service.now()).toBe(START + 1000);
    });

    it('announces a worker that goes silent', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a', issueNumber: 7 })]);
      silentRun(h, 'a', 'run-a', new Date(START - 299_000).toISOString());

      // Act
      await vi.advanceTimersByTimeAsync(1000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('#7 worker silent for 5 minutes');
    });

    it('does not announce a worker under the silence threshold', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a', issueNumber: 7 })]);
      silentRun(h, 'a', 'run-a', new Date(START - 60_000).toISOString());

      // Act
      await vi.advanceTimersByTimeAsync(1000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('');
    });

    it('does not announce a worker waiting on a background task past the threshold', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a', issueNumber: 7 })]);
      h.activities.update((current) =>
        new Map(current).set(
          'a',
          buildActivity({
            issueId: 'a',
            workerRunId: 'run-a',
            lastEventAt: new Date(START - 299_000).toISOString(),
            backgroundTasks: [{ taskType: 'local_bash', description: 'dotnet test' }],
          }),
        ),
      );
      TestBed.tick();

      // Act
      await vi.advanceTimersByTimeAsync(1000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('');
    });

    it('announces a silence episode once', async () => {
      // Arrange
      const h = setup();
      load(h, [
        buildIssue({ id: 'a', issueNumber: 7 }),
        buildIssue({
          id: 'b',
          issueNumber: 8,
          state: 'queued',
          awaitsDispatch: true,
          runKind: 'fresh',
        }),
      ]);
      silentRun(h, 'a', 'run-a', new Date(START - 300_000).toISOString());
      expect(h.service.announcement()).toBe('#7 worker silent for 5 minutes');
      change(h, [
        buildIssue({ id: 'a', issueNumber: 7 }),
        buildIssue({ id: 'b', issueNumber: 8, state: 'in_progress' }),
      ]);
      await vi.advanceTimersByTimeAsync(150);
      expect(h.service.announcement()).toBe('#8 started: implement');

      // Act
      await vi.advanceTimersByTimeAsync(5000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('#8 started: implement');
    });

    it('announces a new silence episode after the run reports again', async () => {
      // Arrange
      const h = setup();
      load(h, [
        buildIssue({ id: 'a', issueNumber: 7 }),
        buildIssue({
          id: 'b',
          issueNumber: 8,
          state: 'queued',
          awaitsDispatch: true,
          runKind: 'fresh',
        }),
      ]);
      silentRun(h, 'a', 'run-a', new Date(START - 300_000).toISOString());
      change(h, [
        buildIssue({ id: 'a', issueNumber: 7 }),
        buildIssue({ id: 'b', issueNumber: 8, state: 'in_progress' }),
      ]);
      await vi.advanceTimersByTimeAsync(150);
      expect(h.service.announcement()).toBe('#8 started: implement');
      silentRun(h, 'a', 'run-a', new Date(START).toISOString());

      // Act
      await vi.advanceTimersByTimeAsync(300_000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('#7 worker silent for 5 minutes');
    });

    it('does not announce a run that has logged no event yet, however long ago it was claimed', async () => {
      // Arrange
      const h = setup();
      load(h, [buildIssue({ id: 'a', issueNumber: 7 })]);
      h.activities.update((current) =>
        new Map(current).set(
          'a',
          buildActivity({ issueId: 'a', workerRunId: 'run-a', createdAt: new Date(START - 600_000).toISOString() }),
        ),
      );
      TestBed.tick();

      // Act
      await vi.advanceTimersByTimeAsync(1000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('');
    });

    it('does not announce silence for a run whose issue is not running', async () => {
      // Arrange
      const h = setup();
      load(h, [
        buildIssue({
          id: 'a',
          issueNumber: 7,
          state: 'queued',
          awaitsDispatch: true,
          runKind: 'fresh',
        }),
      ]);
      silentRun(h, 'a', 'run-a', new Date(START - 600_000).toISOString());

      // Act
      await vi.advanceTimersByTimeAsync(1000);
      TestBed.tick();

      // Assert
      expect(h.service.announcement()).toBe('');
    });
  });
});
