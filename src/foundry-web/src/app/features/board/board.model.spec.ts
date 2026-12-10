import { IssueSummary } from '../issues/issue.model';
import type { NeedsItem } from './board.model';
import { RepositorySummary } from '../settings/repositories/repository.model';
import {
  STAGE_LABELS,
  STAGE_ORDER,
  TRIGGER_LABEL,
  bandFor,
  buildBoardBands,
  isCompactReview,
  isRunning,
  needsReason,
  reviewableLink,
  repoName,
  rowAction,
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

describe('bandFor', () => {
  it('puts a needs-action issue in Needs you before every other rule', () => {
    expect(
      bandFor(buildIssue({ needsAction: true, awaitsDispatch: true, waitsOnBlockers: true })),
    ).toBe('needs');
  });

  it.each(['in_progress', 'revision_in_progress', 'triage_in_progress'] as const)(
    'puts a running %s issue with a worker card',
    (state) => {
      expect(bandFor(buildIssue({ state }))).toBe('workers');
    },
  );

  it('puts a publishing run with the steps, not the workers', () => {
    expect(
      bandFor(
        buildIssue({ state: 'in_progress', publishPhase: 'publishing' }),
      ),
    ).toBe('steps');
  });

  it('puts an issue with a code step with the steps', () => {
    expect(bandFor(buildIssue({ state: 'checks_pending' }))).toBe('steps');
  });

  it('puts an issue waiting on blockers in Blocked even though it awaits dispatch', () => {
    expect(
      bandFor(buildIssue({ state: 'blocked', awaitsDispatch: true, waitsOnBlockers: true })),
    ).toBe('blocked');
  });

  it('puts an issue awaiting dispatch in the Pipeline', () => {
    expect(bandFor(buildIssue({ state: 'queued', awaitsDispatch: true }))).toBe('pipeline');
  });

  it('puts an issue no rule matches in In progress, so it is still shown', () => {
    expect(bandFor(buildIssue({ state: 'checks_pending' }))).toBe('steps');
  });
});

describe('buildBoardBands', () => {
  it('leaves out done issues silently', () => {
    // Act
    const bands = buildBoardBands([buildIssue({ stage: 'done', state: 'completed' })], [], []);

    // Assert
    expect(bands.workers).toEqual([]);
  });

  it('still places an issue whose stage this dashboard does not know', () => {
    // Act
    const bands = buildBoardBands(
      [buildIssue({ id: 'a', stage: null, state: 'checks_pending' })],
      [],
      [],
    );

    // Assert
    expect(bands.steps).toEqual([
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
    const bands = buildBoardBands(issues, [], []);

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
    const bands = buildBoardBands(issues, [], []);

    // Assert
    expect(bands.needs).toHaveLength(25);
  });

  it('orders workers by when they started running, longest first', () => {
    // Arrange
    const issues = [
      buildIssue({ id: 'late', enteredStateAt: '2026-01-02T00:00:00Z' }),
      buildIssue({ id: 'early', enteredStateAt: '2026-01-01T00:00:00Z' }),
    ];

    // Act
    const bands = buildBoardBands(issues, [], []);

    // Assert
    expect(ids(bands.workers)).toEqual(['early', 'late']);
  });

  it('gives each worker the run kind the server declares', () => {
    // Arrange
    const issues = [
      buildIssue({ id: 't', stage: 'triage', state: 'triage_in_progress', runKind: 'triage' }),
      buildIssue({ id: 'c', state: 'in_progress', runKind: 'continuation' }),
      buildIssue({ id: 'r', state: 'revision_in_progress', runKind: 'checks_fix' }),
    ];

    // Act
    const bands = buildBoardBands(issues, [], []);

    // Assert
    expect(bands.workers.map((w) => [w.issue.id, w.runKind])).toEqual([
      ['t', 'triage'],
      ['c', 'continuation'],
      ['r', 'checks_fix'],
    ]);
  });

  it('lists the pipeline in global dispatch order across stages', () => {
    // Arrange
    const issues = [
      queued('i1'),
      queued('t1', { stage: 'triage', state: 'triage_queued' }),
      queued('i2', { state: 'revision_queued' }),
    ];

    // Act
    const bands = buildBoardBands(issues, ['t1', 'i1', 'i2'], []);

    // Assert
    expect(bands.pipeline.map((p) => [p.issue.id, p.slot])).toEqual([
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
    const bands = buildBoardBands(issues, ['first'], []);

    // Assert
    expect(bands.pipeline.map((p) => [p.issue.id, p.slot.kind])).toEqual([
      ['first', 'position'],
      ['detected-1', 'detected'],
      ['detected-2', 'detected'],
      ['ineligible', 'ineligible'],
      ['unreachable', 'ineligible'],
    ]);
  });

  it("gives a pipeline row the server's run kind", () => {
    // Act
    const bands = buildBoardBands(
      [queued('r', { state: 'revision_queued', runKind: 'checks_fix' })],
      ['r'],
      [],
    );

    // Assert
    expect(bands.pipeline[0].runKind).toBe('checks_fix');
  });

  it('places a queued review in the pipeline in the Review stage with its run kind', () => {
    // Arrange
    const issue = queued('r', { state: 'review_queued', stage: 'review', runKind: 'review' });

    // Act
    const bands = buildBoardBands([issue], ['r'], []);

    // Assert
    expect(bands.pipeline).toEqual([
      expect.objectContaining({
        stage: 'review',
        runKind: 'review',
        slot: { kind: 'position', position: 1 },
      }),
    ]);
  });

  it('places a running review with the workers in the Review stage', () => {
    // Arrange
    const issue = buildIssue({
      id: 'r',
      state: 'review_in_progress',
      stage: 'review',
      runKind: 'review',
    });

    // Act
    const bands = buildBoardBands([issue], [], []);

    // Assert
    expect(bands.workers).toEqual([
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
    const bands = buildBoardBands([issue], [], []);

    // Assert
    expect(bands.needs).toEqual([
      expect.objectContaining({
        stage: 'review',
        reason: { label: 'Review failed', tone: 'warning' },
        explanation: 'Review run failed: claude api error',
      }),
    ]);
  });

  it('places a running findings fix with the workers under its run kind', () => {
    // Arrange
    const issue = buildIssue({
      id: 'f',
      state: 'revision_in_progress',
      revisionTriggerKind: 'review_findings',
      runKind: 'findings_fix',
    });

    // Act
    const bands = buildBoardBands([issue], [], []);

    // Assert
    expect(bands.workers).toEqual([expect.objectContaining({ runKind: 'findings_fix' })]);
  });

  it.each([
    ['pipeline', 'queued', false],
    ['blocked', 'blocked', true],
  ] as const)(
    'still places a %s issue without a known run kind',
    (band, state, waitsOnBlockers) => {
      // Arrange
      const issue = queued('q', { state, waitsOnBlockers, runKind: null });

      // Act
      const bands = buildBoardBands([issue], ['q'], []);

      // Assert
      expect(bands[band]).toEqual([expect.objectContaining({ runKind: null, issue })]);
    },
  );

  it('still places a worker whose run kind is null', () => {
    // Arrange
    const issue = buildIssue({ id: 'w', state: 'in_progress', runKind: null });

    // Act
    const bands = buildBoardBands([issue], [], []);

    // Assert
    expect(bands.workers).toEqual([expect.objectContaining({ runKind: null, issue })]);
  });

  it('lists blocked issues in server order', () => {
    // Arrange
    const issues = [
      queued('b2', { state: 'blocked', waitsOnBlockers: true, runKind: 'fresh' }),
      queued('b1', {
        state: 'triage_blocked',
        stage: 'triage',
        waitsOnBlockers: true,
        runKind: 'triage',
      }),
    ];

    // Act
    const bands = buildBoardBands(issues, [], []);

    // Assert
    expect(bands.blocked.map((b) => [b.issue.id, b.runKind])).toEqual([
      ['b2', 'fresh'],
      ['b1', 'triage'],
    ]);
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
      const { alerts } = buildBoardBands(issues, [], repositories);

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
      const { alerts } = buildBoardBands(issues, [], repositories);

      // Assert
      expect(alerts.map((a) => [a.repositoryId, a.firstViolation])).toEqual([
        ['repo-2', 'Right one'],
      ]);
    });

    it('raises no alert for an unreachable repository', () => {
      // Act
      const { alerts } = buildBoardBands(
        [queued('a', { repositoryEligibilityStatus: 'unreachable' })],
        [],
        [repository()],
      );

      // Assert
      expect(alerts).toEqual([]);
    });

    it('raises no alert for an ineligible repository with nothing queued', () => {
      // Act
      const { alerts } = buildBoardBands(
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
    return buildBoardBands([buildIssue({ needsAction: true, ...overrides })], [], []).needs[0]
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

describe('isRunning', () => {
  it('is true while a worker runs', () => {
    expect(isRunning(buildIssue({ state: 'in_progress' }))).toBe(true);
  });

  it('is false while the run publishes', () => {
    expect(isRunning(buildIssue({ state: 'in_progress', publishPhase: 'publishing' }))).toBe(false);
  });

  it('is false for a state with no worker', () => {
    expect(isRunning(buildIssue({ state: 'checks_pending' }))).toBe(false);
  });
});

describe('rowAction', () => {
  function needsItem(overrides: Partial<IssueSummary>): NeedsItem {
    const item = buildBoardBands([buildIssue({ issueNumber: 873, needsAction: true, ...overrides })], [], []).needs[0];
    if (item === undefined) {
      throw new Error('the issue is not in Needs you');
    }
    return item;
  }

  const PR = 'https://github.com/acme/api/pull/9';
  const MR = 'https://gitlab.com/acme/api/-/merge_requests/9';

  it('opens the pull request of a ready PR in a new tab', () => {
    // Act
    const action = rowAction(needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, providerType: 'github' }));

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
    const action = rowAction(needsItem({ state: 'review', stage: 'review', pullRequestUrl: MR, providerType: 'gitlab' }));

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
      needsItem({ state: 'awaiting_input', questionPostStatus: 'posted', questionCommentUrl: comment }),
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
      needsItem({ state: 'awaiting_input', questionPostStatus: 'posted', questionCommentUrl: null }),
    );

    // Assert
    expect(action).toMatchObject({ kind: 'link', label: 'Answer', href: 'https://github.com/acme/api/issues/1' });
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

  it.each([['publish_blocked'], ['branch_diverged']] as const)('opens the pane to review %s', (state) => {
    // Act
    const action = rowAction(needsItem({ state }));

    // Assert
    expect(action).toEqual({ kind: 'open', label: 'Review', ariaLabel: 'Review issue #873' });
  });

  it('fixes the checks of a review whose checks still fail', () => {
    // Act
    const action = rowAction(
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, checksOutcome: 'still_failing' }),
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
      needsItem({ state: 'review', stage: 'review', pullRequestUrl: PR, checksOutcome: 'infrastructure_failed' }),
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
    const action = rowAction(needsItem({ state: 'review_failed', stage: 'review', needsAction: false }));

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

describe('isCompactReview', () => {
  const review = (overrides: Partial<IssueSummary> = {}): IssueSummary =>
    buildIssue({ state: 'review', stage: 'review', needsAction: true, ...overrides });

  it('is true for a ready pull request', () => {
    expect(isCompactReview(review())).toBe(true);
  });

  it('is true for a ready merge request', () => {
    expect(isCompactReview(review({ providerType: 'gitlab' }))).toBe(true);
  });

  it('is true for a skipped review', () => {
    expect(isCompactReview(review({ reviewOutcome: 'skipped' }))).toBe(true);
  });

  it('is true for a skipped merge', () => {
    expect(isCompactReview(review({ mergeOutcome: 'skipped' }))).toBe(true);
  });

  it('is false while checks are red', () => {
    expect(isCompactReview(review({ checksOutcome: 'still_failing' }))).toBe(false);
  });

  it("is false when CI couldn't run", () => {
    expect(isCompactReview(review({ checksOutcome: 'infrastructure_failed' }))).toBe(false);
  });

  it('is false for an issue outside review', () => {
    expect(isCompactReview(buildIssue({ state: 'unchanged', needsAction: true }))).toBe(false);
  });
});

describe('reviewableLink', () => {
  const PR = 'https://github.com/acme/api/pull/9';
  const MR = 'https://gitlab.com/acme/api/-/merge_requests/9';

  it('links a ready pull request for review on GitHub', () => {
    // Act
    const link = reviewableLink(
      buildIssue({ state: 'review', needsAction: true, pullRequestUrl: PR, providerType: 'github' }),
    );

    // Assert
    expect(link).toEqual({ href: PR, label: 'Review PR', hint: ' (opens GitHub in a new tab)' });
  });

  it('links a skipped review as a merge request on GitLab', () => {
    // Act
    const link = reviewableLink(
      buildIssue({
        state: 'review',
        needsAction: true,
        reviewOutcome: 'skipped',
        pullRequestUrl: MR,
        providerType: 'gitlab',
      }),
    );

    // Assert
    expect(link).toEqual({ href: MR, label: 'Review MR', hint: ' (opens GitLab in a new tab)' });
  });

  it('is null without a pull request', () => {
    expect(reviewableLink(buildIssue({ state: 'review', needsAction: true }))).toBeNull();
  });

  it('is null while checks are red', () => {
    expect(
      reviewableLink(
        buildIssue({
          state: 'review',
          needsAction: true,
          checksOutcome: 'still_failing',
          pullRequestUrl: PR,
        }),
      ),
    ).toBeNull();
  });
});
