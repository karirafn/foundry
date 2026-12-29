import { IssueSummary } from '../issues/issue.model';
import type { NeedsItem } from './board.model';
import { RepositorySummary } from '../settings/repositories/repository.model';
import {
  STAGE_LABELS,
  STAGE_ORDER,
  TRIGGER_LABEL,
  blockedMarker,
  buildBoardGroups,
  groupFor,
  needsReason,
  repoName,
  rowAction,
  rowMarker,
} from './board.model';

function buildIssue(overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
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
    startedAt: '2026-01-01T00:00:00Z',
    ...overrides,
  };
}

function queued(id: string, overrides: Partial<IssueSummary> = {}): IssueSummary {
  return buildIssue({
    id,
    state: 'queued',
    stage: 'implement',
    awaitsDispatch: true,
    runKind: 'fresh',
    startedAt: null,
    ...overrides,
  });
}

function repository(overrides: Partial<RepositorySummary> = {}): RepositorySummary {
  return {
    id: 'repo-1',
    slug: 'acme/api',
    accountId: 'account-1',
    accountName: 'acme',
    providerType: 'github',
    position: 0,
    pollIntervalSeconds: null,
    effectivePollIntervalSeconds: 60,
    pollIntervalIsDefault: true,
    isActive: true,
    maxConcurrentWorkers: 1,
    rebaseAfterRun: true,
    mergeWhenChecksPass: false,
    reviewPullRequests: true,
    branchRulesUnavailableOnPlan: false,
    lastPolledAt: null,
    eligibility: { status: 'ineligible', violations: [], warnings: [], reason: null },
    ...overrides,
  };
}

function ids(items: readonly { issue: IssueSummary }[]): string[] {
  return items.map((i) => i.issue.id);
}

describe('STAGE_LABELS', () => {
  it('names the stages in sentence case', () => {
    expect(STAGE_ORDER.map((s) => STAGE_LABELS[s])).toEqual([
      'Triage',
      'Implement',
      'Review',
      'Merge',
    ]);
  });
});

describe('TRIGGER_LABEL', () => {
  it('is the backend trigger label', () => {
    // Copied from WebhookRelevance.cs in the Monitoring module.
    expect(TRIGGER_LABEL).toBe('foundry');
  });
});

describe('groupFor', () => {
  it('puts a needs-action issue in Needs you before every other rule', () => {
    expect(
      groupFor(buildIssue({ needsAction: true, awaitsDispatch: true, waitsOnBlockers: true })),
    ).toBe('needs');
  });

  it('puts a failed review run waiting for its retry in Needs you', () => {
    expect(groupFor(buildIssue({ state: 'review_failed', needsAction: false }))).toBe('needs');
  });

  it('keeps an unstarted issue that needs a person in Needs you', () => {
    expect(groupFor(buildIssue({ needsAction: true, startedAt: null }))).toBe('needs');
  });

  it.each([
    ['in_progress', undefined],
    ['checks_pending', undefined],
    ['review', undefined],
    ['in_progress', 'publishing'],
  ] as const)('puts a started %s issue (publish phase %s) in Started', (state, publishPhase) => {
    expect(groupFor(buildIssue({ state, publishPhase }))).toBe('started');
  });

  it('puts a started issue waiting on blockers in Started', () => {
    expect(groupFor(buildIssue({ waitsOnBlockers: true }))).toBe('started');
  });

  it.each([null, undefined])('puts an issue with startedAt %s in Queue', (startedAt) => {
    expect(groupFor(buildIssue({ state: 'queued', awaitsDispatch: true, startedAt }))).toBe('queue');
  });
});

describe('buildBoardGroups', () => {
  it('leaves out done issues silently', () => {
    // Act
    const bands = buildBoardGroups([buildIssue({ stage: 'done', state: 'completed' })], [], []);

    // Assert
    expect(bands.started).toEqual([]);
  });

  it('places a completed issue awaiting its post-mortem in Started, even when it needs no action and was not started', () => {
    // Act
    const bands = buildBoardGroups(
      [buildIssue({ id: 'a', stage: 'done', state: 'completed', awaitsPostmortem: true, startedAt: null })],
      [],
      [],
    );

    // Assert
    expect(ids(bands.started)).toEqual(['a']);
  });

  it('still places an issue whose stage this dashboard does not know', () => {
    // Act
    const bands = buildBoardGroups(
      [buildIssue({ id: 'a', stage: null, state: 'checks_pending' })],
      [],
      [],
    );

    // Assert
    expect(bands.started).toEqual([
      expect.objectContaining({ stage: null, issue: expect.objectContaining({ id: 'a' }) }),
    ]);
  });

  it('orders needs by tone, then longest waiting, then issue number', () => {
    // Arrange
    const issues = [
      buildIssue({
        id: 'ready',
        issueNumber: 1,
        state: 'review',
        needsAction: true,
        enteredStateAt: '2026-01-01T00:00:00Z',
        round: 1,
      }),
      buildIssue({
        id: 'neutral',
        issueNumber: 2,
        state: 'unchanged',
        needsAction: true,
        enteredStateAt: '2026-01-01T00:00:00Z',
        round: 1,
      }),
      buildIssue({
        id: 'error-new',
        issueNumber: 3,
        state: 'failed',
        needsAction: true,
        enteredStateAt: '2026-01-03T00:00:00Z',
        round: 1,
      }),
      buildIssue({
        id: 'warning',
        issueNumber: 4,
        state: 'awaiting_input',
        needsAction: true,
        enteredStateAt: '2026-01-01T00:00:00Z',
        round: 1,
      }),
      buildIssue({
        id: 'error-old-9',
        issueNumber: 9,
        state: 'failed',
        needsAction: true,
        enteredStateAt: '2026-01-02T00:00:00Z',
        round: 1,
      }),
      buildIssue({
        id: 'error-old-5',
        issueNumber: 5,
        state: 'publish_failed',
        needsAction: true,
        enteredStateAt: '2026-01-02T00:00:00Z',
        round: 1,
      }),
    ];

    // Act
    const bands = buildBoardGroups(issues, [], []);

    // Assert
    expect(ids(bands.needs)).toEqual([
      'error-old-5',
      'error-old-9',
      'error-new',
      'warning',
      'ready',
      'neutral',
    ]);
  });

  it('keeps every needs item', () => {
    // Arrange
    const issues = Array.from({ length: 25 }, (_, i) =>
      buildIssue({ id: `n${i}`, issueNumber: i, state: 'failed', needsAction: true }),
    );

    // Act
    const bands = buildBoardGroups(issues, [], []);

    // Assert
    expect(bands.needs).toHaveLength(25);
  });

  it('orders Started by when each issue was first claimed, then by issue number', () => {
    // Arrange
    const issues = [
      buildIssue({ id: 'late', issueNumber: 1, startedAt: '2026-01-02T00:00:00Z' }),
      buildIssue({ id: 'tie-b', issueNumber: 9, startedAt: '2026-01-01T00:00:00Z' }),
      buildIssue({ id: 'tie-a', issueNumber: 5, startedAt: '2026-01-01T00:00:00Z' }),
    ];

    // Act
    const groups = buildBoardGroups(issues, [], []);

    // Assert
    expect(ids(groups.started)).toEqual(['tie-a', 'tie-b', 'late']);
  });

  it('keeps a started issue at its index while it moves between states that need no person', () => {
    // Arrange
    const a = buildIssue({ id: 'a', startedAt: '2026-01-01T00:00:00Z' });
    const b = buildIssue({ id: 'b', startedAt: '2026-01-02T00:00:00Z' });
    const states = ['queued', 'in_progress', 'checks_pending', 'review_queued', 'review'] as const;

    // Act
    const positions = states.map((state, i) =>
      ids(
        buildBoardGroups(
          [b, a].map((x) => (x === b ? { ...x, state, enteredStateAt: `2026-02-0${i + 1}T00:00:00Z` } : x)),
          [],
          [],
        ).started,
      ).indexOf('b'),
    );

    // Assert
    expect(positions).toEqual([1, 1, 1, 1, 1]);
  });

  it('returns an issue to its Started index when it leaves Needs you', () => {
    // Arrange
    const a = buildIssue({ id: 'a', startedAt: '2026-01-01T00:00:00Z' });
    const b = buildIssue({ id: 'b', startedAt: '2026-01-02T00:00:00Z' });
    const c = buildIssue({ id: 'c', startedAt: '2026-01-03T00:00:00Z' });

    // Act
    const needing = buildBoardGroups([a, { ...b, needsAction: true, state: 'failed' }, c], [], []);
    const back = buildBoardGroups([a, b, c], [], []);

    // Assert
    expect(ids(needing.started)).toEqual(['a', 'c']);
    expect(ids(needing.needs)).toEqual(['b']);
    expect(ids(back.started)).toEqual(['a', 'b', 'c']);
  });

  it('gives each started row the run kind the server declares', () => {
    // Arrange
    const issues = [
      buildIssue({ id: 't', issueNumber: 1, stage: 'triage', state: 'triage_in_progress', runKind: 'triage' }),
      buildIssue({ id: 'c', issueNumber: 2, state: 'in_progress', runKind: 'continuation' }),
      buildIssue({ id: 'r', issueNumber: 3, state: 'revision_in_progress', runKind: 'checks_fix' }),
    ];

    // Act
    const bands = buildBoardGroups(issues, [], []);

    // Assert
    expect(bands.started.map((w) => [w.issue.id, w.runKind])).toEqual([
      ['t', 'triage'],
      ['c', 'continuation'],
      ['r', 'checks_fix'],
    ]);
  });

  it('lists the queue in global dispatch order across stages', () => {
    // Arrange
    const issues = [
      queued('i1'),
      queued('t1', { stage: 'triage', state: 'triage_queued' }),
      queued('i2', { state: 'revision_queued' }),
    ];

    // Act
    const bands = buildBoardGroups(issues, ['t1', 'i1', 'i2'], []);

    // Assert
    expect(bands.queue.map((p) => [p.issue.id, p.slot])).toEqual([
      ['t1', { kind: 'position', position: 1 }],
      ['i1', { kind: 'position', position: 2 }],
      ['i2', { kind: 'position', position: 3 }],
    ]);
  });

  it('lists detected rows after the positioned ones, then held rows, each in server order', () => {
    // Arrange
    const issues = [
      queued('ineligible', { repositoryEligibilityStatus: 'ineligible' }),
      queued('detected-1', { state: 'detected', stage: 'triage' }),
      queued('unreachable', { repositoryEligibilityStatus: 'unreachable' }),
      queued('first'),
      queued('detected-2', { state: 'detected', stage: 'triage' }),
    ];

    // Act
    const bands = buildBoardGroups(issues, ['first'], []);

    // Assert
    expect(bands.queue.map((p) => [p.issue.id, p.slot.kind])).toEqual([
      ['first', 'position'],
      ['detected-1', 'detected'],
      ['detected-2', 'detected'],
      ['ineligible', 'ineligible'],
      ['unreachable', 'ineligible'],
    ]);
  });

  it("gives a queue row the server's run kind", () => {
    // Act
    const bands = buildBoardGroups(
      [queued('r', { state: 'revision_queued', runKind: 'checks_fix' })],
      ['r'],
      [],
    );

    // Assert
    expect(bands.queue[0].runKind).toBe('checks_fix');
  });

  it('places a queued review in the queue in the Review stage with its run kind', () => {
    // Arrange
    const issue = queued('r', { state: 'review_queued', stage: 'review', runKind: 'review' });

    // Act
    const bands = buildBoardGroups([issue], ['r'], []);

    // Assert
    expect(bands.queue).toEqual([
      expect.objectContaining({
        stage: 'review',
        runKind: 'review',
        slot: { kind: 'position', position: 1 },
      }),
    ]);
  });

  it('places a running review in Started in the Review stage', () => {
    // Arrange
    const issue = buildIssue({
      id: 'r',
      state: 'review_in_progress',
      stage: 'review',
      runKind: 'review',
    });

    // Act
    const bands = buildBoardGroups([issue], [], []);

    // Assert
    expect(bands.started).toEqual([
      expect.objectContaining({ stage: 'review', runKind: 'review' }),
    ]);
  });

  it('places a review run waiting for its automatic retry with the failures, in the Review stage', () => {
    // Arrange
    const issue = buildIssue({
      id: 'f',
      state: 'review_failed',
      stage: 'review',
      needsAction: false,
      runKind: null,
      failureClassification: 'transient_api_error',
    });

    // Act
    const bands = buildBoardGroups([issue], [], []);

    // Assert
    expect(bands.needs).toEqual([
      expect.objectContaining({
        stage: 'review',
        reason: { label: 'Review failed', tone: 'warning' },
        explanation: 'Review run failed: claude api error',
      }),
    ]);
  });

  it('places a running findings fix in Started under its run kind', () => {
    // Arrange
    const issue = buildIssue({
      id: 'f',
      state: 'revision_in_progress',
      revisionTriggerKind: 'review_findings',
      runKind: 'findings_fix',
    });

    // Act
    const bands = buildBoardGroups([issue], [], []);

    // Assert
    expect(bands.started).toEqual([expect.objectContaining({ runKind: 'findings_fix' })]);
  });

  it.each([
    ['queued', false],
    ['blocked', true],
  ] as const)(
    'still places a %s queue issue without a known run kind',
    (state, waitsOnBlockers) => {
      // Arrange
      const issue = queued('q', { state, waitsOnBlockers, runKind: null });

      // Act
      const bands = buildBoardGroups([issue], ['q'], []);

      // Assert
      expect(bands.queue).toEqual([expect.objectContaining({ runKind: null, issue })]);
    },
  );

  it('still places a started issue whose run kind is null', () => {
    // Arrange
    const issue = buildIssue({ id: 'w', state: 'in_progress', runKind: null });

    // Act
    const bands = buildBoardGroups([issue], [], []);

    // Assert
    expect(bands.started).toEqual([expect.objectContaining({ runKind: null, issue })]);
  });

  it('lists blocked issues after every other queue row, in server order', () => {
    // Arrange
    const issues = [
      queued('b2', { state: 'blocked', waitsOnBlockers: true, runKind: 'fresh' }),
      queued('ineligible', { repositoryEligibilityStatus: 'ineligible' }),
      queued('b1', {
        state: 'triage_blocked',
        stage: 'triage',
        waitsOnBlockers: true,
        runKind: 'triage',
      }),
      queued('first'),
    ];

    // Act
    const bands = buildBoardGroups(issues, ['first'], []);

    // Assert
    expect(bands.queue.map((b) => [b.issue.id, b.slot.kind])).toEqual([
      ['first', 'position'],
      ['ineligible', 'ineligible'],
      ['b2', 'blocked'],
      ['b1', 'blocked'],
    ]);
  });

  it('raises no repository alert for a blocked issue in an ineligible repository', () => {
    // Act
    const bands = buildBoardGroups(
      [queued('b', { waitsOnBlockers: true, repositoryEligibilityStatus: 'ineligible' })],
      [],
      [repository()],
    );

    // Assert
    expect(bands.alerts).toEqual([]);
  });

  describe('repository alerts', () => {
    it('raises one alert per ineligible repository holding queued issues', () => {
      // Arrange
      const issues = [
        queued('a', { repositoryEligibilityStatus: 'ineligible', repositoryId: 'repo-1' }),
        queued('b', { repositoryEligibilityStatus: 'ineligible', repositoryId: 'repo-1' }),
        queued('c', {
          repositoryEligibilityStatus: 'ineligible',
          repositoryId: 'repo-2',
          repositorySlug: 'acme/web',
        }),
      ];
      const repositories = [
        repository({
          id: 'repo-1',
          slug: 'acme/api',
          eligibility: {
            status: 'ineligible',
            violations: [
              { rule: 'branch-protection:a', description: 'Require pull requests' },
              { rule: 'branch-protection:b', description: 'Block force pushes' },
              { rule: 'branch-protection:c', description: 'Require checks' },
            ],
            warnings: [],
            reason: null,
          },
        }),
        repository({ id: 'repo-2', slug: 'acme/web' }),
      ];

      // Act
      const { alerts } = buildBoardGroups(issues, [], repositories);

      // Assert
      expect(alerts).toEqual([
        {
          repositoryId: 'repo-1',
          slug: 'acme/api',
          heldCount: 2,
          firstViolation: 'Require pull requests',
          moreViolations: 2,
        },
        {
          repositoryId: 'repo-2',
          slug: 'acme/web',
          heldCount: 1,
          firstViolation: null,
          moreViolations: 0,
        },
      ]);
    });

    it('joins issues to repositories by id, never by slug', () => {
      // Arrange
      const issues = [
        queued('a', {
          repositoryEligibilityStatus: 'ineligible',
          repositoryId: 'repo-2',
          repositorySlug: 'acme/api',
        }),
      ];
      const repositories = [
        repository({
          id: 'repo-1',
          slug: 'acme/api',
          eligibility: {
            status: 'ineligible',
            violations: [{ rule: 'x', description: 'Wrong one' }],
            warnings: [],
            reason: null,
          },
        }),
        repository({
          id: 'repo-2',
          slug: 'acme/api',
          eligibility: {
            status: 'ineligible',
            violations: [{ rule: 'y', description: 'Right one' }],
            warnings: [],
            reason: null,
          },
        }),
      ];

      // Act
      const { alerts } = buildBoardGroups(issues, [], repositories);

      // Assert
      expect(alerts.map((a) => [a.repositoryId, a.firstViolation])).toEqual([
        ['repo-2', 'Right one'],
      ]);
    });

    it('raises no alert for an unreachable repository', () => {
      // Act
      const { alerts } = buildBoardGroups(
        [queued('a', { repositoryEligibilityStatus: 'unreachable' })],
        [],
        [repository()],
      );

      // Assert
      expect(alerts).toEqual([]);
    });

    it('raises no alert for an ineligible repository with nothing queued', () => {
      // Act
      const { alerts } = buildBoardGroups(
        [buildIssue({ repositoryEligibilityStatus: 'ineligible' })],
        [],
        [repository()],
      );

      // Assert
      expect(alerts).toEqual([]);
    });
  });
});

describe('needs explanations', () => {
  function explanation(overrides: Partial<IssueSummary>): string {
    return buildBoardGroups([buildIssue({ needsAction: true, ...overrides })], [], []).needs[0]
      .explanation;
  }

  it('names the role and failure classification of a failed run', () => {
    expect(explanation({ state: 'failed', failureClassification: 'timed_out' })).toBe(
      'Implement run failed: timed out',
    );
  });

  it('names the triage role for a failed triage', () => {
    expect(
      explanation({
        state: 'triage_failed',
        stage: 'triage',
        failureClassification: 'non_zero_exit',
      }),
    ).toBe('Triage run failed: non-zero exit');
  });

  it('names the review role for a failed review run', () => {
    expect(
      explanation({
        state: 'review_failed',
        stage: 'review',
        failureClassification: 'transient_api_error',
      }),
    ).toBe('Review run failed: claude api error');
  });

  it('falls back when a failed run has no classification', () => {
    expect(explanation({ state: 'failed' })).toBe('The run failed');
  });

  it.each([
    [{ state: 'review', checksOutcome: 'still_failing' }, 'Checks failed'],
    [{ state: 'review', checksOutcome: 'still_failing', failingCheckNames: null }, 'Checks failed'],
    [{ state: 'review', checksOutcome: 'still_failing', failingCheckNames: [] }, 'Checks failed'],
    [{ state: 'review', checksOutcome: 'still_failing', failingCheckNames: ['lint'] }, 'lint failed'],
    [{ state: 'review', checksOutcome: 'still_failing', failingCheckNames: ['lint', 'build'] }, 'lint, build failed'],
    [
      { state: 'review', checksOutcome: 'still_failing', failingCheckNames: ['lint', 'build', 'test'] },
      'lint, build +1 more failed',
    ],
    [
      { state: 'review', checksOutcome: 'still_failing', failingCheckNames: ['lint', 'build', 'test', 'e2e', 'docs'] },
      'lint, build +3 more failed',
    ],
    [
      {
        state: 'review',
        checksOutcome: 'infrastructure_failed',
        providerType: 'gitlab',
        failingCheckNames: ['build'],
      },
      'CI failed before running any code; retry it on GitLab',
    ],
    [
      { state: 'review', checksOutcome: 'infrastructure_failed', providerType: 'gitlab' },
      'CI failed before running any code; retry it on GitLab',
    ],
    [
      { state: 'review', checksOutcome: 'infrastructure_failed', providerType: null },
      'CI failed before running any code; retry it on the provider',
    ],
    [{ state: 'publish_failed' }, "Foundry couldn't push the run's commits"],
    [{ state: 'publish_blocked' }, 'A secret was found, so nothing was pushed'],
    [{ state: 'awaiting_input' }, 'Questions are waiting for your answers'],
    [{ state: 'branch_diverged' }, "The branch moved; the run's work is on a side branch"],
    [{ state: 'review' }, 'Ready for your review'],
    [
      { state: 'review', mergeOutcome: 'skipped', mergeSkippedReason: 'head_moved' },
      "Checks passed; Foundry didn't merge: branch moved after checks",
    ],
    [
      { state: 'review', mergeOutcome: 'skipped', mergeSkippedReason: 'from_the_future' },
      "Checks passed; Foundry didn't merge: from_the_future",
    ],
    [{ state: 'review', mergeOutcome: 'skipped' }, "Checks passed; Foundry didn't merge"],
    [{ state: 'review', mergeOutcome: 'disabled' }, 'Ready for your review'],
    [
      { state: 'review', reviewOutcome: 'skipped', reviewSkippedReason: 'verdict_invalid' },
      "Checks passed; the review didn't finish: invalid verdict",
    ],
    [
      { state: 'review', reviewOutcome: 'skipped', reviewSkippedReason: 'from_the_future' },
      "Checks passed; the review didn't finish: from_the_future",
    ],
    [{ state: 'review', reviewOutcome: 'skipped' }, "Checks passed; the review didn't finish"],
    [{ state: 'review', pullRequestMarkedReady: true }, 'Ready for your review'],
    [
      { state: 'review', pullRequestMarkedReady: false, providerType: 'gitlab' },
      'Foundry could not mark it ready. Mark it ready on GitLab.',
    ],
    [
      { state: 'review', pullRequestMarkedReady: false, providerType: null },
      'Foundry could not mark it ready. Mark it ready on the provider.',
    ],
    [{ state: 'mark_ready_pending', providerType: 'gitlab' }, 'Foundry is marking the merge request ready'],
    [{ state: 'unchanged' }, 'The run made no changes'],
    [{ state: 'rebase_pending' }, "Open to see what's needed"],
  ] as [Partial<IssueSummary>, string][])('explains %o as %s', (overrides, text) => {
    expect(explanation(overrides)).toBe(text);
  });
});

describe('repoName', () => {
  it('is the last segment of the slug', () => {
    expect(repoName('acme/team/isal-monitoring')).toBe('isal-monitoring');
  });
});

describe('needsReason', () => {
  it('is null for an issue that needs no action', () => {
    expect(needsReason(buildIssue())).toBeNull();
  });

  it('reads red checks for a review whose checks are still failing', () => {
    expect(
      needsReason(
        buildIssue({ state: 'review', needsAction: true, checksOutcome: 'still_failing' }),
      ),
    ).toEqual({ label: 'Checks red', tone: 'error' });
  });

  it("reads CI couldn't run as a warning for a review whose checks failed before any job ran", () => {
    expect(
      needsReason(
        buildIssue({ state: 'review', needsAction: true, checksOutcome: 'infrastructure_failed' }),
      ),
    ).toEqual({ label: "CI couldn't run", tone: 'warning' });
  });

  it("reads CI couldn't run before a skipped merge", () => {
    expect(
      needsReason(
        buildIssue({
          state: 'review',
          needsAction: true,
          checksOutcome: 'infrastructure_failed',
          mergeOutcome: 'skipped',
        }),
      )?.label,
    ).toBe("CI couldn't run");
  });

  it('reads a ready pull request for a GitHub review', () => {
    expect(
      needsReason(buildIssue({ state: 'review', needsAction: true, providerType: 'github' })),
    ).toEqual({
      label: 'PR ready',
      tone: 'ready',
    });
  });

  it('reads a ready pull request when Foundry marked it ready', () => {
    expect(
      needsReason(
        buildIssue({ state: 'review', needsAction: true, providerType: 'github', pullRequestMarkedReady: true }),
      ),
    ).toEqual({ label: 'PR ready', tone: 'ready' });
  });

  it.each([
    ['github', 'PR still a draft'],
    ['gitlab', 'MR still a draft'],
  ])('reads a %s review whose pull request was never marked ready as still a draft', (providerType, label) => {
    expect(
      needsReason(
        buildIssue({ state: 'review', needsAction: true, providerType, pullRequestMarkedReady: false }),
      ),
    ).toEqual({ label, tone: 'warning' });
  });

  it.each([
    [{ checksOutcome: 'still_failing' }, 'Checks red'],
    [{ checksOutcome: 'infrastructure_failed' }, "CI couldn't run"],
    [{ reviewOutcome: 'skipped' }, 'Review skipped'],
    [{ mergeOutcome: 'skipped' }, 'Merge skipped'],
  ] as [Partial<IssueSummary>, string][])('reads %o before a draft pull request', (overrides, label) => {
    expect(
      needsReason(
        buildIssue({ state: 'review', needsAction: true, pullRequestMarkedReady: false, ...overrides }),
      )?.label,
    ).toBe(label);
  });

  it('reads a mark_ready_pending issue as marking its pull request ready, not Needs you', () => {
    expect(
      needsReason(buildIssue({ state: 'mark_ready_pending', needsAction: true, providerType: 'gitlab' })),
    ).toEqual({ label: 'Marking MR ready', tone: 'neutral' });
  });

  it('reads a skipped merge as a warning', () => {
    expect(
      needsReason(
        buildIssue({
          state: 'review',
          needsAction: true,
          mergeOutcome: 'skipped',
          mergeSkippedReason: 'unauthorized',
        }),
      ),
    ).toEqual({ label: 'Merge skipped', tone: 'warning' });
  });

  it('reads a skipped review as a warning', () => {
    expect(
      needsReason(
        buildIssue({
          state: 'review',
          needsAction: true,
          reviewOutcome: 'skipped',
          reviewSkippedReason: 'verdict_invalid',
        }),
      ),
    ).toEqual({ label: 'Review skipped', tone: 'warning' });
  });

  it('reads a skipped review before a skipped merge', () => {
    expect(
      needsReason(
        buildIssue({
          state: 'review',
          needsAction: true,
          reviewOutcome: 'skipped',
          mergeOutcome: 'skipped',
        }),
      )?.label,
    ).toBe('Review skipped');
  });

  it('reads a failed review run as a warning', () => {
    expect(needsReason(buildIssue({ state: 'review_failed', needsAction: true }))).toEqual({
      label: 'Review failed',
      tone: 'warning',
    });
  });

  it('reads red checks before a skipped merge', () => {
    expect(
      needsReason(
        buildIssue({
          state: 'review',
          needsAction: true,
          checksOutcome: 'still_failing',
          mergeOutcome: 'skipped',
        }),
      )?.label,
    ).toBe('Checks red');
  });

  it('reads a ready merge request for a GitLab review', () => {
    expect(
      needsReason(buildIssue({ state: 'review', needsAction: true, providerType: 'gitlab' }))
        ?.label,
    ).toBe('MR ready');
  });

  it.each([
    ['awaiting_input', 'Needs answers', 'warning'],
    ['unchanged', 'No changes', 'neutral'],
    ['failed', 'Failed', 'error'],
    ['continuable_failed', 'Failed', 'error'],
    ['revision_failed', 'Failed', 'error'],
    ['triage_failed', 'Failed', 'error'],
    ['publish_failed', 'Publish failed', 'error'],
    ['publish_blocked', 'Publish blocked', 'error'],
    ['branch_diverged', 'Branch diverged', 'warning'],
  ] as const)('reads %s as %s', (state, label, tone) => {
    expect(needsReason(buildIssue({ state, needsAction: true }))).toEqual({ label, tone });
  });
});

describe('blockedMarker', () => {
  it.each([
    [[1618], 'Blocked by #1618'],
    [[1618, 1619], 'Blocked by #1618 +1'],
    [[1618, 1619, 1620], 'Blocked by #1618 +2'],
    [[], 'Waiting on blockers'],
    [undefined, 'Waiting on blockers'],
  ])('reads %j as %s', (blockedBy, expected) => {
    expect(blockedMarker(buildIssue({ blockedBy }))).toBe(expected);
  });
});

describe('rowMarker', () => {
  const NOW = Date.parse('2026-01-01T04:00:00Z');
  const step = (name: string) => [{ step: name, actor: 'code', status: 'current', phase: null }] as const;

  function startedItem(overrides: Partial<IssueSummary>) {
    return buildBoardGroups([buildIssue(overrides)], [], []).started[0];
  }

  it('reads the step wording and the time in the state', () => {
    expect(rowMarker(startedItem({ lifecycle: step('review_queued') }), NOW)).toBe('Queued for review · 4h');
  });

  it.each([
    ['github', 'Marking PR ready · 4h'],
    ['gitlab', 'Marking MR ready · 4h'],
  ])('reads a %s mark_ready_pending row as marking the pull request ready', (providerType, marker) => {
    // Arrange
    const item = startedItem({
      state: 'mark_ready_pending',
      stage: 'merge',
      providerType,
      lifecycle: [{ step: 'mark_ready', actor: 'code', status: 'current', phase: 'running' }],
    });

    // Act
    const text = rowMarker(item, NOW);

    // Assert
    expect(text).toBe(marker);
  });

  it('keeps a mark_ready_pending issue out of Needs you', () => {
    expect(groupFor(buildIssue({ state: 'mark_ready_pending', stage: 'merge', needsAction: false }))).toBe('started');
  });

  it('reads In progress when a started issue has no lifecycle', () => {
    expect(rowMarker(startedItem({ lifecycle: undefined }), NOW)).toBe('In progress · 4h');
  });

  it('reads the blockers of a started issue waiting on them', () => {
    expect(rowMarker(startedItem({ waitsOnBlockers: true, blockedBy: [1618] }), NOW)).toBe('Blocked by #1618');
  });

  it('keeps Detected and Repo ineligible for queue rows', () => {
    const queue = buildBoardGroups(
      [
        queued('d', { state: 'detected', stage: 'triage' }),
        queued('i', { repositoryEligibilityStatus: 'ineligible' }),
      ],
      [],
      [],
    ).queue;
    expect(queue.map((q) => rowMarker(q, NOW))).toEqual(['Detected', 'Repo ineligible']);
  });

  it('reads the blockers of a blocked queue row', () => {
    const [row] = buildBoardGroups(
      [queued('b', { waitsOnBlockers: true, blockedBy: [1618, 1619] })],
      [],
      [],
    ).queue;
    expect(rowMarker(row, NOW)).toBe('Blocked by #1618 +1');
  });
});

describe('rowAction', () => {
  function needsItem(overrides: Partial<IssueSummary>): NeedsItem {
    const item = buildBoardGroups(
      [buildIssue({ issueNumber: 873, needsAction: true, ...overrides })],
      [],
      [],
    ).needs[0];
    if (item === undefined) {
      throw new Error('the issue is not in Needs you');
    }
    return item;
  }

  const PR = 'https://github.com/acme/api/pull/9';
  const MR = 'https://gitlab.com/acme/api/-/merge_requests/9';

  it('opens the pull request of a ready PR in a new tab', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, providerType: 'github' }),
    );

    // Assert
    expect(action).toEqual({
      kind: 'link',
      label: 'Open PR',
      ariaLabel: 'Open PR for issue #873 (opens GitHub in a new tab)',
      href: PR,
    });
  });

  it('names a GitLab merge request MR', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: MR, providerType: 'gitlab' }),
    );

    // Assert
    expect(action).toMatchObject({ kind: 'link', label: 'Open MR', href: MR });
    expect(action?.ariaLabel).toBe('Open MR for issue #873 (opens GitLab in a new tab)');
  });

  it('opens the pull request when Foundry skipped the merge', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, mergeOutcome: 'skipped' }),
    );

    // Assert
    expect(action).toMatchObject({ kind: 'link', label: 'Open PR', href: PR });
  });

  it('opens the pull request of a PR still a draft', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: MR, providerType: 'gitlab', pullRequestMarkedReady: false }),
    );

    // Assert
    expect(action).toMatchObject({ kind: 'link', label: 'Open MR', href: MR });
  });

  it('offers nothing for a ready PR with no pull request URL', () => {
    // Act
    const action = rowAction(needsItem({ state: 'review', stage: 'review', pullRequestUrl: null }));

    // Assert
    expect(action).toBeNull();
  });

  it('retries a skipped review', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, reviewOutcome: 'skipped' }),
    );

    // Assert
    expect(action).toEqual({
      kind: 'action',
      label: 'Retry review',
      pendingLabel: 'Retrying…',
      ariaLabel: 'Retry review for issue #873',
      action: 'retry_review',
    });
  });

  it.each([['failed'], ['revision_failed'], ['unchanged'], ['continuable_failed']] as const)(
    'retries the issue in %s',
    (state) => {
      // Act
      const action = rowAction(needsItem({ state }));

      // Assert
      expect(action).toEqual({
        kind: 'action',
        label: 'Retry',
        pendingLabel: 'Retrying…',
        ariaLabel: 'Retry issue #873',
        action: 'retry_issue',
      });
    },
  );

  it('retries a failed triage', () => {
    // Act
    const action = rowAction(needsItem({ state: 'triage_failed', stage: 'triage' }));

    // Assert
    expect(action).toMatchObject({ kind: 'action', label: 'Retry triage', action: 'retry_triage' });
  });

  it('retries a failed publish, with its own pending label', () => {
    // Act
    const action = rowAction(needsItem({ state: 'publish_failed' }));

    // Assert
    expect(action).toEqual({
      kind: 'action',
      label: 'Retry publish',
      pendingLabel: 'Retrying publish…',
      ariaLabel: 'Retry publish for issue #873',
      action: 'retry_publish',
    });
  });

  it('answers posted questions at their comment', () => {
    // Arrange
    const comment = 'https://github.com/acme/api/issues/873#issuecomment-1';

    // Act
    const action = rowAction(
      needsItem({
        state: 'awaiting_input',
        questionPostStatus: 'posted',
        questionCommentUrl: comment,
      }),
    );

    // Assert
    expect(action).toEqual({
      kind: 'link',
      label: 'Answer',
      ariaLabel: 'Answer questions for issue #873 (opens GitHub in a new tab)',
      href: comment,
    });
  });

  it('answers posted questions on the issue when the comment URL is unknown', () => {
    // Act
    const action = rowAction(
      needsItem({
        state: 'awaiting_input',
        questionPostStatus: 'posted',
        questionCommentUrl: null,
      }),
    );

    // Assert
    expect(action).toMatchObject({
      kind: 'link',
      label: 'Answer',
      href: 'https://github.com/acme/api/issues/1',
    });
  });

  it('offers nothing while the questions are being posted, and says so', () => {
    // Arrange
    const item = needsItem({ state: 'awaiting_input', questionPostStatus: 'pending' });

    // Act
    const action = rowAction(item);

    // Assert
    expect(action).toBeNull();
    expect(item.explanation).toBe('Posting questions…');
  });

  it('retries a failed question post', () => {
    // Act
    const action = rowAction(needsItem({ state: 'awaiting_input', questionPostStatus: 'failed' }));

    // Assert
    expect(action).toEqual({
      kind: 'action',
      label: 'Retry post',
      pendingLabel: 'Retrying post…',
      ariaLabel: 'Retry post for issue #873',
      action: 'retry_post',
    });
  });

  it.each([['publish_blocked'], ['branch_diverged']] as const)(
    'opens the pane to review %s',
    (state) => {
      // Act
      const action = rowAction(needsItem({ state }));

      // Assert
      expect(action).toEqual({ kind: 'open', label: 'Review', ariaLabel: 'Review issue #873' });
    },
  );

  it('fixes the checks of a review whose checks still fail', () => {
    // Act
    const action = rowAction(
      needsItem({
        state: 'review',
        stage: 'review',
        pullRequestUrl: PR,
        checksOutcome: 'still_failing',
      }),
    );

    // Assert
    expect(action).toEqual({
      kind: 'action',
      label: 'Fix checks',
      pendingLabel: 'Fixing…',
      ariaLabel: 'Fix checks for issue #873',
      action: 'fix_checks',
    });
  });

  it('opens the checks when CI could not run', () => {
    // Act
    const action = rowAction(
      needsItem({
        state: 'review',
        stage: 'review',
        pullRequestUrl: PR,
        checksOutcome: 'infrastructure_failed',
      }),
    );

    // Assert
    expect(action).toEqual({
      kind: 'link',
      label: 'Open checks',
      ariaLabel: 'Open checks for issue #873 (opens GitHub in a new tab)',
      href: `${PR}/checks`,
    });
  });

  it('offers nothing for a failed review waiting for its automatic retry', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review_failed', stage: 'review', needsAction: false }),
    );

    // Assert
    expect(action).toBeNull();
  });

  it('offers nothing for a state this dashboard does not name', () => {
    // Act
    const action = rowAction(needsItem({ state: 'queued' }));

    // Assert
    expect(action).toBeNull();
  });
});

describe('Needs you ranked by issues held up', () => {
  function needing(
    id: string,
    number: number,
    overrides: Partial<IssueSummary> = {},
  ): IssueSummary {
    return buildIssue({
      id,
      issueNumber: number,
      state: 'awaiting_input',
      needsAction: true,
      startedAt: null,
      ...overrides,
    });
  }

  function waiting(
    id: string,
    number: number,
    blockedBy: number[],
    overrides: Partial<IssueSummary> = {},
  ): IssueSummary {
    return queued(id, {
      issueNumber: number,
      state: 'blocked',
      waitsOnBlockers: true,
      blockedBy,
      ...overrides,
    });
  }

  function holds(issues: IssueSummary[]): Record<string, number> {
    const needs = buildBoardGroups(issues, [], []).needs;
    return Object.fromEntries(needs.map((n) => [n.issue.id, n.holdsUp]));
  }

  it('counts the issues that name the row directly or through other waiting issues', () => {
    const counts = holds([
      needing('a', 1),
      waiting('b', 2, [1]),
      waiting('c', 3, [1]),
      waiting('d', 4, [2, 3]),
    ]);
    expect(counts['a']).toBe(3);
  });

  it('ends on a cycle and never counts the row itself', () => {
    const counts = holds([needing('a', 1), waiting('b', 2, [1]), waiting('c', 3, [2, 3, 1])]);
    expect(counts['a']).toBe(2);
  });

  it('counts only issues of the same repository', () => {
    const counts = holds([
      needing('a', 1),
      waiting('b', 2, [1], { repositoryId: 'repo-2' }),
      waiting('c', 3, [1]),
    ]);
    expect(counts['a']).toBe(1);
  });

  it('ignores an issue that does not wait on blockers', () => {
    const counts = holds([needing('a', 1), queued('b', { issueNumber: 2, blockedBy: [1] })]);
    expect(counts['a']).toBe(0);
  });

  it('counts nothing for a blocker number no loaded issue carries', () => {
    const counts = holds([needing('a', 1), waiting('b', 2, [99])]);
    expect(counts['a']).toBe(0);
  });

  it('orders a higher count first, ahead of tone', () => {
    const groups = buildBoardGroups(
      [
        needing('failure', 1, { state: 'failed', enteredStateAt: '2026-01-01T00:00:00Z' }),
        needing('holder', 2, { enteredStateAt: '2026-01-02T00:00:00Z' }),
        waiting('b', 3, [2]),
      ],
      [],
      [],
    );
    expect(ids(groups.needs)).toEqual(['holder', 'failure']);
  });

  it('keeps tone, then waiting, then number among equal counts', () => {
    const groups = buildBoardGroups(
      [
        needing('late', 3, { enteredStateAt: '2026-01-03T00:00:00Z' }),
        needing('early', 2, { enteredStateAt: '2026-01-01T00:00:00Z' }),
        needing('failure', 4, { state: 'failed', enteredStateAt: '2026-01-05T00:00:00Z' }),
      ],
      [],
      [],
    );
    expect(ids(groups.needs)).toEqual(['failure', 'early', 'late']);
  });
});
