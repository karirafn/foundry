import { describe, expect, it } from 'vitest';
import { classificationRows, mergeRequestRows, relationRows, spendView } from './side-column.model';
import { BUCKETS, FRESH_DETAIL, SUMMARY, detailWith, summaryWith, timelineWith } from './side-column.fixture';
import { WorkerRunDetail } from '../../workers/worker-run.model';

const keys = (rows: readonly { key: string }[]): string[] => rows.map((r) => r.key);

const RUN = {
  workerRunId: 'run-1',
  publish: { headSha: 'abc1234def', headCommitUrl: 'https://github.com/acme/api/commit/abc1234def', pullRequestUrl: null, branchCommitCount: 2 },
  revertedFiles: [{ path: 'a.bin', reason: 'binary', sizeBytes: 10 }],
} as unknown as WorkerRunDetail;

describe('mergeRequestRows', () => {
  it('is empty for a fresh issue', () => {
    expect(mergeRequestRows(FRESH_DETAIL, null, SUMMARY)).toEqual([]);
  });

  it('lists every row that has a value, with the head linked to its commit', () => {
    // Arrange
    const detail = detailWith({
      stateDetails: {
        branchName: 'feat/1-x',
        checksFixAttempts: 1,
        rebaseConflictAttempts: 2,
        rebaseOutcome: 'rebased',
        feedbackCutoffAt: '2026-01-01T00:00:00Z',
        failedAt: '2026-01-02T00:00:00Z',
        completedAt: '2026-01-03T00:00:00Z',
      },
    });
    const summary = summaryWith({ pullRequestUrl: 'https://github.com/acme/api/pull/9', checksOutcome: 'passed' });

    // Act
    const rows = mergeRequestRows(detail, RUN, summary);

    // Assert
    expect(keys(rows)).toEqual([
      'Status', 'Branch', 'Head', 'Link', 'Checks', 'Checks fixes', 'Conflict fixes', 'Rebase', 'Feedback cutoff', 'Failed at', 'Completed',
    ]);
    expect(rows.find((r) => r.key === 'Head')).toMatchObject({
      type: 'link',
      label: 'abc1234',
      href: 'https://github.com/acme/api/commit/abc1234def',
    });
    expect(rows.find((r) => r.key === 'Checks')).toMatchObject({ value: 'Passed' });
    expect(rows.find((r) => r.key === 'Checks fixes')).toMatchObject({ value: '1 of 2' });
  });

  it('takes the link from the run when the summary has none', () => {
    // Act
    const rows = mergeRequestRows(FRESH_DETAIL, { ...RUN, publish: { ...RUN.publish!, pullRequestUrl: 'https://x/pr/1' } }, SUMMARY);

    // Assert
    expect(rows.find((r) => r.key === 'Link')).toMatchObject({ href: 'https://x/pr/1' });
  });

  it('leaves out a row without a value', () => {
    // Act
    const rows = mergeRequestRows(detailWith({ stateDetails: { branchName: 'feat/1-x' } }), null, SUMMARY);

    // Assert
    expect(keys(rows)).toEqual(['Branch']);
  });

  it.each([
    ['passed', 'Passed, run by Foundry'],
    ['infrastructure_failed', 'Could not run, run by Foundry'],
  ])('says Foundry ran the %s checks of a repository it runs the checks for', (outcome, label) => {
    // Arrange
    const detail = detailWith({
      checksRun: {
        commit: '4f1c9e2a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e',
        state: 'finished',
        startedAt: '2026-12-22T09:00:00Z',
        result: outcome === 'passed' ? 'passed' : 'could_not_run',
        exitCode: null,
        fault: null,
        durationSeconds: 134,
        logTail: '',
        wait: null,
      },
    });

    // Act
    const rows = mergeRequestRows(detail, null, summaryWith({ checksOutcome: outcome }));

    // Assert
    expect(rows.find((r) => r.key === 'Checks')).toMatchObject({ value: label });
  });

  it('reads Merged for a merged pull request', () => {
    // Act
    const rows = mergeRequestRows(FRESH_DETAIL, null, summaryWith({ pullRequestUrl: 'https://x/pr/1', pullRequestMerged: true }));

    // Assert
    expect(rows[0]).toMatchObject({ key: 'Status', value: 'Merged' });
  });
});

describe('classificationRows', () => {
  it('is empty for a fresh issue', () => {
    expect(classificationRows(FRESH_DETAIL)).toEqual([]);
  });

  it('shows kind with its source and the triage disagreement', () => {
    // Arrange
    const detail = detailWith({ kind: { source: 'labelled', kind: 'bug', conflictingTriageKind: 'refactor' } });

    // Act
    const rows = classificationRows(detail);

    // Assert
    expect(rows[0]).toMatchObject({
      type: 'kind',
      label: 'Bug',
      sourceNote: 'From label',
      triageDiffers: 'Triage read it as a refactor. The label decides; nothing changes.',
    });
  });

  it('shows demand with the escalated marker, labels and author', () => {
    // Arrange
    const detail = detailWith({
      implementDemand: 'demanding',
      demandEscalated: true,
      demandReason: 'none',
      labels: ['foundry', 'bug'],
      author: 'kari',
    });

    // Act
    const rows = classificationRows(detail);

    // Assert
    expect(keys(rows)).toEqual(['Demand', 'Labels', 'Author']);
    expect(rows[0]).toMatchObject({ tier: 'Demanding', escalated: true, reason: 'No trigger made it demanding' });
    expect(rows[1]).toMatchObject({ labels: ['foundry', 'bug'] });
    expect(rows[2]).toMatchObject({ value: 'kari' });
  });
});

describe('relationRows', () => {
  const known = [{ id: 'other', issueNumber: 7, repositorySlug: 'acme/api' }];

  it('is empty when nothing blocks the issue', () => {
    expect(relationRows(FRESH_DETAIL, SUMMARY, known)).toEqual([]);
  });

  it('links a listed blocker to its Foundry page and an unlisted one to the provider', () => {
    // Arrange
    const detail = detailWith({
      stateDetails: { blockedBy: [{ issueNumber: 7, reason: 'needs it' }, { issueNumber: 99, reason: null }] },
    });

    // Act
    const rows = relationRows(detail, SUMMARY, known);

    // Assert
    expect(rows).toHaveLength(1);
    expect(rows[0]).toMatchObject({
      key: 'Blocked by',
      issues: [
        { label: '#7', route: '/issues/other', href: null, reason: 'Triage: needs it' },
        { label: '#99', route: null, href: 'https://github.com/acme/api/issues/99', reason: null },
      ],
    });
  });

  it('lists the issue whose conflict fix this one waits on', () => {
    // Act
    const rows = relationRows(FRESH_DETAIL, summaryWith({ conflictWaitsFor: 7 }), known);

    // Assert
    expect(rows).toEqual([
      {
        type: 'issues',
        key: 'Waits on a conflict fix for',
        issues: [{ label: '#7', route: '/issues/other', href: null, reason: null }],
      },
    ]);
  });
});

describe('spendView', () => {
  const NOW = Date.parse('2026-01-01T05:00:00Z');
  const tokens = (n: number) => ({ total: n, knownRunCount: 1, unknownRunCount: 0 });
  const stats = { runCount: 7, durationMs: null, numTurns: null, totalCostUsd: 2.256, inputTokens: tokens(5), outputTokens: tokens(18600) };

  it('is null before anything is known', () => {
    expect(spendView(SUMMARY, null, NOW)).toBeNull();
  });

  it('shows runs, cost, tokens and a four-segment bar listed in text', () => {
    // Act
    const view = spendView(summaryWith({ runStats: stats }), timelineWith(BUCKETS), NOW);

    // Assert
    expect(view?.figures.map((f) => f.caption)).toEqual(['runs', 'cost', 'tokens in / out', 'wall time']);
    expect(view?.figures[3].value).toBe('2h 47m');
    expect(view?.segments?.map((s) => [s.label, s.duration])).toEqual([
      ['Claude working', '57m 0s'],
      ['Foundry code', '1h 46m'],
      ['Waiting', '30s'],
      ['Waiting on you', '4m 0s'],
    ]);
    expect(view?.barLabel).toBe(
      'Where the time went: Claude working 57m 0s, Foundry code 1h 46m, Waiting 30s, Waiting on you 4m 0s',
    );
    expect(view?.downtimeNote).toBeNull();
  });

  it('omits a segment of zero time', () => {
    // Act
    const view = spendView(SUMMARY, timelineWith({ ...BUCKETS, waiting: 0, you: 0 }), NOW);

    // Assert
    expect(view?.segments?.map((s) => s.tone)).toEqual(['claude', 'code']);
  });

  it('notes the downtime Foundry was off', () => {
    // Act
    const view = spendView(SUMMARY, timelineWith({ ...BUCKETS, downtimeExcludedMs: 14 * 3_600_000 }), NOW);

    // Assert
    expect(view?.downtimeNote).toBe('plus 14h 0m while Foundry was off');
  });

  it('hides the bar and note but keeps cost and tokens when the log does not cover the issue', () => {
    // Act
    const view = spendView(summaryWith({ runStats: stats }), timelineWith(null), NOW);

    // Assert
    expect(view?.segments).toBeNull();
    expect(view?.barLabel).toBeNull();
    expect(view?.downtimeNote).toBeNull();
    expect(view?.figures.map((f) => f.caption)).toEqual(['runs', 'cost', 'tokens in / out', 'wall time']);
  });

  describe('token figure', () => {
    const total = (n: number, known = 1, unknown = 0) => ({ total: n, knownRunCount: known, unknownRunCount: unknown });
    const tokenFigure = (inputTokens: ReturnType<typeof total>, outputTokens: ReturnType<typeof total>) =>
      spendView(summaryWith({ runStats: { ...stats, inputTokens, outputTokens } }), null, NOW)?.figures.find(
        (f) => f.caption === 'tokens in / out',
      );

    it('reads an exact total compact, with the exact values in the title', () => {
      // Act
      const figure = tokenFigure(total(1_840_000), total(52_000));

      // Assert
      expect(figure?.value).toBe('1.8M / 52K');
      expect(figure?.title).toBe('1,840,000 in / 52,000 out');
    });

    it('reads a total below 1,000 as the plain number', () => {
      expect(tokenFigure(total(999), total(0, 0))?.value).toBe('999 / 0');
    });

    it('keeps the prefix of a partial total', () => {
      // Act
      const figure = tokenFigure(total(1_840_000, 1, 2), total(52_000));

      // Assert
      expect(figure?.value).toBe('≥ 1.8M / 52K');
      expect(figure?.title).toBe('≥ 1,840,000 in / 52,000 out');
    });

    it('reads an unknown total as a dash', () => {
      expect(tokenFigure(total(0, 0, 2), total(52_000))?.value).toBe('- / 52K');
    });

    it('gives screen readers the described totals instead of the compact form', () => {
      expect(tokenFigure(total(1_840_000, 1, 2), total(52_000))?.srText).toBe(
        'at least 1,840,000 input tokens, 2 runs untracked, 52,000 output tokens',
      );
    });
  });

  it('takes wall time from the first round start to now without buckets', () => {
    // Act
    const view = spendView(SUMMARY, timelineWith(null), NOW);

    // Assert
    expect(view?.figures).toEqual([{ value: '5h 0m', caption: 'wall time', title: null, srText: null }]);
  });
});
