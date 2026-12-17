import { IssueDetail, IssueStateDetails, IssueSummary, RunStats } from '../../issues/issue.model';
import { WorkerRunDetail } from '../../workers/worker-run.model';
import { PaneFact, buildFacts } from './pane-facts.model';

const stateDetails: IssueStateDetails = {
  workerRunId: null,
  branchName: null,
  feedbackCutoffAt: null,
  failureReason: null,
  failedAt: null,
  completedAt: null,
  blockedBy: null,
  violations: null,
  transientRetry: null,
};

const baseDetail: IssueDetail = {
  id: 'abc123',
  issueNumber: 42,
  title: 'Enable dark mode',
  state: 'queued',
  repositorySlug: 'owner/repo',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/owner/repo/issues/42',
  runKind: null,
  summary: {
    id: 'abc123',
    issueNumber: 42,
    title: 'Enable dark mode',
    state: 'queued',
    repositorySlug: 'owner/repo',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/owner/repo/issues/42',
    stage: 'implement',
    needsAction: false,
    awaitsDispatch: true,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
  },
  author: 'dev',
  labels: [],
  stateDetails: null,
  kind: { source: 'labelled', kind: 'feature', conflictingTriageKind: null },
  triage: null,
  implementDemand: null,
  demandReason: null,
  demandEscalated: false,
  clarifications: [],
};

function issue(state: string, overrides: Partial<IssueDetail> = {}): IssueDetail {
  return { ...baseDetail, state: state as IssueDetail['state'], ...overrides };
}

function details(overrides: Partial<IssueStateDetails>): IssueStateDetails {
  return { ...stateDetails, ...overrides };
}

function runDetail(overrides: Partial<WorkerRunDetail> = {}): WorkerRunDetail {
  return {
    workerRunId: 'run-0123456789abcdef',
    issueId: 'abc123',
    role: 'implement',
    state: 'completed',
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

function summaryWith(runStats: RunStats | null): IssueSummary {
  return { ...baseDetail.summary, runStats };
}

const verdict = (overrides: Partial<NonNullable<IssueDetail['triage']>> = {}): NonNullable<IssueDetail['triage']> => ({
  outcome: 'ready',
  kind: 'feature',
  questions: [],
  decidedAt: '2026-11-06T14:14:03Z',
  ...overrides,
});

function fact<T extends PaneFact['type']>(facts: readonly PaneFact[], type: T): Extract<PaneFact, { type: T }> | undefined {
  return facts.find((f): f is Extract<PaneFact, { type: T }> => f.type === type);
}

function keyed(facts: readonly PaneFact[], key: string): PaneFact | undefined {
  return facts.find((f) => f.key === key);
}

describe('buildFacts', () => {
  it('lists the rows in the Facts table order and omits the empty ones', () => {
    // Arrange
    const detail = issue('failed', {
      labels: ['ui'],
      triage: verdict({ screenshots: 'required', screenshotsReason: 'Adds a dialog.' }),
      implementDemand: 'demanding',
      demandReason: 'Adds a migration.',
      stateDetails: details({
        workerRunId: 'run-0123456789abcdef',
        branchName: 'feat/42-dark-mode',
        feedbackCutoffAt: '2026-02-01T10:00:00Z',
        failedAt: '2026-02-01T11:00:00Z',
        completedAt: '2026-02-01T12:00:00Z',
        blockedBy: [{ issueNumber: 12, reason: null }],
        checksFixAttempts: 1,
        rebaseConflictAttempts: 2,
        rebaseOutcome: 'rebased',
      }),
    });
    const run = runDetail({
      resultText: 'Done.',
      hasStoredLog: true,
      publish: { headSha: 'abcdef1234567890', headCommitUrl: null, pullRequestUrl: null, branchCommitCount: 2 },
      revertedFiles: [{ path: 'a.bin', reason: 'binary', sizeBytes: 10 }],
      falsePositivesConfirmedAt: '2026-02-01T09:00:00Z',
      confirmedFindings: [{ path: 'a.env', line: 3, ruleId: 'generic-api-key' }],
      toolchain: [{ name: 'node', version: '22.22.3' }],
    });
    const stats: RunStats = {
      runCount: 2,
      durationMs: 60_000,
      numTurns: 5,
      totalCostUsd: 1,
      inputTokens: { total: 1, knownRunCount: 1, unknownRunCount: 0 },
      outputTokens: { total: 1, knownRunCount: 1, unknownRunCount: 0 },
    };

    // Act
    const keys = buildFacts(detail, run, summaryWith(stats)).map((f) => f.key);

    // Assert
    expect(keys).toEqual([
      'Kind',
      'Triage',
      'Demand',
      'Screenshots',
      'Branch',
      'Published',
      'Reverted files',
      'Secret findings',
      'Runs',
      'Run',
      'Toolchain',
      'Checks fixes',
      'Conflict fixes',
      'Rebase',
      'Blocked by',
      'Labels',
      'Author',
      'Feedback cutoff',
      'Failed at',
      'Completed',
      'Run result',
      'Log',
    ]);
  });

  it('shows only Kind and Author for an issue with nothing else to tell', () => {
    // Act
    const keys = buildFacts(issue('detected'), null, null).map((f) => f.key);

    // Assert
    expect(keys).toEqual(['Kind', 'Author']);
  });

  describe('Toolchain', () => {
    it('counts the tools the run reported and keeps them in their order', () => {
      // Arrange
      const tools = [
        { name: 'node', version: '22.22.3' },
        { name: 'chromium', version: '156.0.8078.79' },
      ];

      // Act
      const toolchain = fact(buildFacts(issue('in_progress'), runDetail({ toolchain: tools }), null), 'toolchain');

      // Assert
      expect(toolchain).toEqual({ type: 'toolchain', key: 'Toolchain', summary: '2 tools', tools });
    });

    it('says 1 tool for a single tool', () => {
      // Act
      const toolchain = fact(
        buildFacts(issue('in_progress'), runDetail({ toolchain: [{ name: 'git', version: '2.47.3' }] }), null),
        'toolchain',
      );

      // Assert
      expect(toolchain?.summary).toBe('1 tool');
    });

    it('sits directly after the Run row', () => {
      // Act
      const keys = buildFacts(
        issue('in_progress', { stateDetails: details({ workerRunId: 'run-1', checksFixAttempts: 1 }) }),
        runDetail({ toolchain: [{ name: 'git', version: '2.47.3' }] }),
        null,
      ).map((f) => f.key);

      // Assert
      expect(keys.slice(keys.indexOf('Run'), keys.indexOf('Run') + 3)).toEqual(['Run', 'Toolchain', 'Checks fixes']);
    });

    it.each([
      ['reported no toolchain', null],
      ['reported an empty toolchain', []],
    ])('is left out for a run that %s', (_case, toolchain) => {
      // Act
      const facts = buildFacts(issue('in_progress'), runDetail({ toolchain }), null);

      // Assert
      expect(keyed(facts, 'Toolchain')).toBeUndefined();
    });

    it('is left out without a run', () => {
      // Act
      const facts = buildFacts(issue('in_progress', { stateDetails: details({ workerRunId: 'run-1' }) }), null, null);

      // Assert
      expect(keyed(facts, 'Toolchain')).toBeUndefined();
    });
  });

  describe('Secret findings', () => {
    it('counts the findings confirmed as false positives, with the confirmation date', () => {
      // Act
      const facts = buildFacts(
        issue('in_progress'),
        runDetail({
          state: 'publishing',
          falsePositivesConfirmedAt: '2026-11-14T12:00:00Z',
          confirmedFindings: [
            { path: 'a.env', line: 3, ruleId: 'generic-api-key' },
            { path: 'b.json', line: 9, ruleId: 'generic-api-key' },
          ],
        }),
        null,
      );

      // Assert
      const row = keyed(facts, 'Secret findings');
      expect(row?.type).toBe('text');
      expect(row?.type === 'text' ? row.value : null).toMatch(
        /^2 confirmed as false positives, Nov 14, 2026, \d{1,2}:\d{2}:\d{2}\s[AP]M$/,
      );
    });

    it('has no Secret findings row for a run never confirmed', () => {
      // Act
      const facts = buildFacts(issue('publish_blocked'), runDetail({ state: 'publish_blocked' }), null);

      // Assert
      expect(keyed(facts, 'Secret findings')).toBeUndefined();
    });
  });

  describe('Kind', () => {
    it.each([
      ['labelled', 'bug', 'Bug', true, 'From label'],
      ['triaged', 'feature', 'Feature', true, 'From triage'],
      ['unclassified', null, 'Unclassified', false, 'No kind label, and triage has not classified it'],
    ] as const)('reads a %s %s kind as "%s" with the note "%s"', (source, kind, label, known, note) => {
      // Act
      const k = fact(buildFacts(issue('queued', { kind: { source, kind, conflictingTriageKind: null } }), null, null), 'kind');

      // Assert
      expect(k).toMatchObject({ label, known, sourceNote: note, triageDiffers: null });
    });

    it('carries the Triage differs sentence when triage judged another kind', () => {
      // Act
      const k = fact(
        buildFacts(issue('queued', { kind: { source: 'labelled', kind: 'bug', conflictingTriageKind: 'refactor' } }), null, null),
        'kind',
      );

      // Assert
      expect(k?.triageDiffers).toBe('Triage read it as a refactor. The label decides; nothing changes.');
    });

    it('reads documentation without an article in the Triage differs sentence', () => {
      // Act
      const k = fact(
        buildFacts(issue('queued', { kind: { source: 'labelled', kind: 'bug', conflictingTriageKind: 'documentation' } }), null, null),
        'kind',
      );

      // Assert
      expect(k?.triageDiffers).toBe('Triage read it as documentation. The label decides; nothing changes.');
    });
  });

  describe('Triage', () => {
    it('shows a Ready verdict with its kind and decision time', () => {
      // Act
      const t = fact(buildFacts(issue('queued', { triage: verdict() }), null, null), 'triage');

      // Assert
      expect(t?.verdict).toEqual({
        outcomeLabel: 'Ready',
        tone: 'success',
        kindLabel: 'Feature',
        decidedAt: '2026-11-06T14:14:03Z',
        note: null,
      });
    });

    it.each([
      [1, '1 question asked'],
      [3, '3 questions asked'],
    ])('shows a Needs input verdict with %i question(s) asked', (count, phrase) => {
      // Act
      const t = fact(
        buildFacts(
          issue('in_progress', { triage: verdict({ outcome: 'needs_input', questions: Array.from({ length: count }, (_, i) => `Q${i}`) }) }),
          null,
          null,
        ),
        'triage',
      );

      // Assert
      expect(t?.verdict).toMatchObject({ outcomeLabel: 'Needs input', tone: 'warning', note: phrase });
    });

    it('explains a Blocked verdict as depending on open issues, in a neutral tone', () => {
      // Act
      const t = fact(buildFacts(issue('queued', { triage: verdict({ outcome: 'blocked' }) }), null, null), 'triage');

      // Assert
      expect(t?.verdict).toMatchObject({ outcomeLabel: 'Blocked', tone: 'neutral', note: 'Triage found open issues this depends on.' });
    });

    it('falls back to the raw outcome for an outcome it has no label for', () => {
      // Act
      const t = fact(buildFacts(issue('queued', { triage: verdict({ outcome: 'future_outcome' as 'ready' }) }), null, null), 'triage');

      // Assert
      expect(t?.verdict?.outcomeLabel).toBe('future_outcome');
    });

    it.each(['queued', 'blocked'])('says a %s issue without a verdict was not triaged', (state) => {
      // Act
      const t = fact(buildFacts(issue(state), null, null), 'triage');

      // Assert
      expect(t).toBeDefined();
      expect(t?.verdict).toBeNull();
    });

    it.each(['detected', 'triage_queued', 'triage_blocked', 'triage_in_progress', 'triage_failed'])(
      'hides a stale verdict while the issue is %s',
      (state) => {
        // Act
        const facts = buildFacts(issue(state, { triage: verdict() }), null, null);

        // Assert
        expect(fact(facts, 'triage')).toBeUndefined();
      },
    );

    it('hides a stale verdict while triage waits for answers', () => {
      // Arrange
      const detail = issue('awaiting_input', {
        triage: verdict(),
        stateDetails: details({
          awaitingInput: {
            questions: [],
            postStatus: 'pending',
            postedAt: null,
            commentUrl: null,
            postFailureReason: null,
            nextPostAttemptAt: null,
            reminderSentAt: null,
            reminderDueAt: null,
            resumeTarget: 'retriage',
          },
        }),
      });

      // Act
      const facts = buildFacts(detail, null, null);

      // Assert
      expect(fact(facts, 'triage')).toBeUndefined();
    });

    it.each(['completed', 'review', 'failed'])('shows no Triage row for %s with no verdict', (state) => {
      // Act
      const facts = buildFacts(issue(state), null, null);

      // Assert
      expect(fact(facts, 'triage')).toBeUndefined();
    });
  });

  describe('Demand', () => {
    it('shows no Demand row when the issue holds no ready verdict', () => {
      // Act
      const facts = buildFacts(issue('queued', { implementDemand: null, demandEscalated: true }), null, null);

      // Assert
      expect(fact(facts, 'demand')).toBeUndefined();
    });

    it('shows a routine issue as a neutral Routine chip with triage reason', () => {
      // Act
      const d = fact(
        buildFacts(issue('queued', { implementDemand: 'routine', demandReason: 'Copies the sibling slice.' }), null, null),
        'demand',
      );

      // Assert
      expect(d).toEqual({
        type: 'demand',
        key: 'Demand',
        tier: 'Routine',
        tone: 'neutral',
        escalated: false,
        reason: 'Copies the sibling slice.',
      });
    });

    it('shows a demanding issue as a warning Demanding chip', () => {
      // Act
      const d = fact(
        buildFacts(issue('in_progress', { implementDemand: 'demanding', demandReason: 'Adds a migration.' }), null, null),
        'demand',
      );

      // Assert
      expect(d).toMatchObject({ tier: 'Demanding', tone: 'warning', escalated: false, reason: 'Adds a migration.' });
    });

    it('shows an escalated issue as Demanding and keeps the original triage reason', () => {
      // Act
      const d = fact(
        buildFacts(
          issue('revision_queued', { implementDemand: 'demanding', demandReason: 'Copies the sibling slice.', demandEscalated: true }),
          null,
          null,
        ),
        'demand',
      );

      // Assert
      expect(d).toMatchObject({ tier: 'Demanding', tone: 'warning', escalated: true, reason: 'Copies the sibling slice.' });
    });

    it.each(['none', 'NONE', ' None '])('reads the reason %j as no trigger', (reason) => {
      // Act
      const d = fact(buildFacts(issue('queued', { implementDemand: 'demanding', demandReason: reason }), null, null), 'demand');

      // Assert
      expect(d?.reason).toBe('No trigger made it demanding');
    });

    it.each([null, '', '   '])('shows no reason for %j', (reason) => {
      // Act
      const d = fact(buildFacts(issue('queued', { implementDemand: 'demanding', demandReason: reason }), null, null), 'demand');

      // Assert
      expect(d?.reason).toBeNull();
    });

    it('trims the reason and keeps the rest verbatim', () => {
      // Act
      const d = fact(
        buildFacts(issue('queued', { implementDemand: 'routine', demandReason: '  none of the triggers apply  ' }), null, null),
        'demand',
      );

      // Assert
      expect(d?.reason).toBe('none of the triggers apply');
    });

    it.each(['triage_queued', 'triage_in_progress'])('keeps the row while a %s issue still holds a ready verdict', (state) => {
      // Act
      const d = fact(buildFacts(issue(state, { implementDemand: 'routine', demandReason: 'none' }), null, null), 'demand');

      // Assert
      expect(d).toBeDefined();
    });
  });

  describe('Screenshots', () => {
    it.each([
      ['required', 'Adds a settings dialog.', 'required — Adds a settings dialog.'],
      ['none', 'desktop UI, cannot render', 'none — desktop UI, cannot render'],
    ] as const)('shows %s with the triage reason', (screenshots, reason, expected) => {
      // Act
      const s = keyed(
        buildFacts(issue('queued', { triage: verdict({ screenshots, screenshotsReason: reason }) }), null, null),
        'Screenshots',
      );

      // Assert
      expect(s).toEqual({ type: 'text', key: 'Screenshots', value: expected, mono: false });
    });

    it.each([null, '', '   '])('shows only the value for the reason %j', (reason) => {
      // Act
      const s = keyed(
        buildFacts(issue('queued', { triage: verdict({ screenshots: 'none', screenshotsReason: reason }) }), null, null),
        'Screenshots',
      );

      // Assert
      expect(s).toMatchObject({ value: 'none' });
    });

    it('trims the reason', () => {
      // Act
      const s = keyed(
        buildFacts(issue('queued', { triage: verdict({ screenshots: 'required', screenshotsReason: '  Adds a page.  ' }) }), null, null),
        'Screenshots',
      );

      // Assert
      expect(s).toMatchObject({ value: 'required — Adds a page.' });
    });

    it('sits directly after the Demand row', () => {
      // Act
      const keys = buildFacts(
        issue('queued', {
          triage: verdict({ screenshots: 'none', screenshotsReason: 'Back-end only.' }),
          implementDemand: 'routine',
          demandReason: 'none',
        }),
        null,
        null,
      ).map((f) => f.key);

      // Assert
      expect(keys.indexOf('Screenshots')).toBe(keys.indexOf('Demand') + 1);
    });

    it('shows no Screenshots row without a triage verdict', () => {
      // Act
      const facts = buildFacts(issue('queued', { triage: null }), null, null);

      // Assert
      expect(keyed(facts, 'Screenshots')).toBeUndefined();
    });

    it.each(['needs_input', 'blocked'] as const)('shows no Screenshots row for a %s verdict', (outcome) => {
      // Act
      const facts = buildFacts(issue('queued', { triage: verdict({ outcome, screenshots: null, screenshotsReason: null }) }), null, null);

      // Assert
      expect(keyed(facts, 'Screenshots')).toBeUndefined();
    });
  });

  it('shows the branch in mono, and no Branch row without one', () => {
    // Act
    const withBranch = keyed(buildFacts(issue('review', { stateDetails: details({ branchName: 'feat/x' }) }), null, null), 'Branch');
    const without = keyed(buildFacts(issue('review', { stateDetails: details({}) }), null, null), 'Branch');

    // Assert
    expect(withBranch).toMatchObject({ type: 'text', value: 'feat/x', mono: true });
    expect(without).toBeUndefined();
  });

  describe('Published', () => {
    const publish = { headSha: '0123456789abcdef', headCommitUrl: 'https://github.com/o/r/commit/0123456', pullRequestUrl: null, branchCommitCount: 4 };

    it('shows the 7-character head SHA, its link and full SHA, and the commit count', () => {
      // Act
      const p = fact(buildFacts(issue('review'), runDetail({ publish }), null), 'published');

      // Assert
      expect(p).toMatchObject({
        shortSha: '0123456',
        fullSha: '0123456789abcdef',
        href: 'https://github.com/o/r/commit/0123456',
        commits: '4 commits',
      });
    });

    it.each([
      [0, 'No commits'],
      [1, '1 commit'],
    ])('reads %i commits as "%s"', (count, expected) => {
      // Act
      const p = fact(buildFacts(issue('review'), runDetail({ publish: { ...publish, branchCommitCount: count } }), null), 'published');

      // Assert
      expect(p?.commits).toBe(expected);
    });

    it('shows no Published row for a run that published nothing', () => {
      // Act
      const facts = buildFacts(issue('review'), runDetail(), null);

      // Assert
      expect(fact(facts, 'published')).toBeUndefined();
    });
  });

  it('lists the reverted files, and no row without any', () => {
    // Arrange
    const files = [{ path: 'assets/demo.mp4', reason: 'oversized' as const, sizeBytes: 50_541_363 }];

    // Act
    const withFiles = fact(buildFacts(issue('review'), runDetail({ revertedFiles: files }), null), 'reverted_files');
    const without = fact(buildFacts(issue('review'), runDetail(), null), 'reverted_files');

    // Assert
    expect(withFiles?.files).toEqual(files);
    expect(without).toBeUndefined();
  });

  describe('Runs', () => {
    const stats = (overrides: Partial<RunStats> = {}): RunStats => ({
      runCount: 3,
      durationMs: 3_840_000,
      numTurns: 42,
      totalCostUsd: 1.5,
      inputTokens: { total: 12_345, knownRunCount: 3, unknownRunCount: 0 },
      outputTokens: { total: 678, knownRunCount: 2, unknownRunCount: 1 },
      ...overrides,
    });

    it('summarises the run stats with the run-stats helpers', () => {
      // Act
      const r = keyed(buildFacts(issue('review'), null, summaryWith(stats())), 'Runs');

      // Assert
      expect(r).toMatchObject({ type: 'text', value: '3 runs · 1h 4m · 42 turns · $1.50 · 12,345 in / ≥ 678 out' });
    });

    it('reads one run in the singular and leaves out unknown stats', () => {
      // Act
      const r = keyed(
        buildFacts(issue('review'), null, summaryWith(stats({ runCount: 1, durationMs: null, numTurns: null, totalCostUsd: null }))),
        'Runs',
      );

      // Assert
      expect(r).toMatchObject({ value: '1 run · 12,345 in / ≥ 678 out' });
    });

    it.each([
      ['no stats', null],
      ['no runs', stats({ runCount: 0 })],
    ])('shows no Runs row with %s', (_, runStats) => {
      // Act
      const r = keyed(buildFacts(issue('review'), null, summaryWith(runStats)), 'Runs');

      // Assert
      expect(r).toBeUndefined();
    });
  });

  describe('Run', () => {
    it('shows the run role and its 8-character ID, with the full ID', () => {
      // Act
      const r = fact(buildFacts(issue('failed'), runDetail({ role: 'triage' }), null), 'run');

      // Assert
      expect(r).toMatchObject({ role: 'triage', shortId: 'run-0123', id: 'run-0123456789abcdef' });
    });

    it('shows the run ID without a role while the run has not loaded', () => {
      // Act
      const r = fact(buildFacts(issue('failed', { stateDetails: details({ workerRunId: 'feedface-0000' }) }), null, null), 'run');

      // Assert
      expect(r).toMatchObject({ role: null, shortId: 'feedface', id: 'feedface-0000' });
    });

    it('shows no Run row without a run', () => {
      // Act
      const facts = buildFacts(issue('queued'), null, null);

      // Assert
      expect(fact(facts, 'run')).toBeUndefined();
    });
  });

  it.each([
    ['Checks fixes', { checksFixAttempts: 1 }, '1 of 2'],
    ['Conflict fixes', { rebaseConflictAttempts: 2 }, '2 of 2'],
  ])('shows %s against the cap', (key, overrides, expected) => {
    // Act
    const row = keyed(buildFacts(issue('review', { stateDetails: details(overrides) }), null, null), key);

    // Assert
    expect(row).toMatchObject({ type: 'text', value: expected });
  });

  it.each([null, 0])('shows no fix-attempt rows when the count is %s', (count) => {
    // Act
    const facts = buildFacts(
      issue('review', { stateDetails: details({ checksFixAttempts: count, rebaseConflictAttempts: count }) }),
      null,
      null,
    );

    // Assert
    expect(keyed(facts, 'Checks fixes')).toBeUndefined();
    expect(keyed(facts, 'Conflict fixes')).toBeUndefined();
  });

  it.each([
    ['up_to_date', null, 'Up to date'],
    ['skipped', 'provider-error', 'Skipped (provider error)'],
    ['skipped', 'fell-behind', 'Skipped (fell behind again)'],
    ['conflict', null, 'Conflict'],
  ])('shows a Rebase row for %s (reason %s) as "%s"', (outcome, reason, expected) => {
    // Act
    const row = keyed(
      buildFacts(issue('review', { stateDetails: details({ rebaseOutcome: outcome, rebaseSkippedReason: reason }) }), null, null),
      'Rebase',
    );

    // Assert
    expect(row).toMatchObject({ type: 'text', value: expected });
  });

  it('lists each blocker with its number and triage reason', () => {
    // Act
    const b = fact(
      buildFacts(
        issue('blocked', { stateDetails: details({ blockedBy: [{ issueNumber: 12, reason: null }, { issueNumber: 14, reason: 'waits on the schema' }] }) }),
        null,
        null,
      ),
      'blockers',
    );

    // Assert
    expect(b?.blockers).toEqual([
      { number: '#12', reason: null },
      { number: '#14', reason: 'Triage: waits on the schema' },
    ]);
  });

  it.each(['revision_blocked', 'continuation_blocked'] as const)(
    'shows the branch and each blocker of a %s issue, and no not-triaged row',
    (state) => {
      // Act
      const facts = buildFacts(
        issue(state, { stateDetails: details({ branchName: 'feat/42-held', blockedBy: [{ issueNumber: 12, reason: null }] }) }),
        null,
        null,
      );

      // Assert
      expect(keyed(facts, 'Branch')).toMatchObject({ type: 'text', value: 'feat/42-held', mono: true });
      expect(fact(facts, 'blockers')?.blockers).toEqual([{ number: '#12', reason: null }]);
      expect(fact(facts, 'triage')).toBeUndefined();
    },
  );

  it('shows no Blocked by row for an empty blocker list', () => {
    // Act
    const facts = buildFacts(issue('blocked', { stateDetails: details({ blockedBy: [] }) }), null, null);

    // Assert
    expect(fact(facts, 'blockers')).toBeUndefined();
  });

  it('shows each label, and no Labels row without labels', () => {
    // Act
    const withLabels = fact(buildFacts(issue('queued', { labels: ['enhancement', 'ui'] }), null, null), 'labels');
    const without = fact(buildFacts(issue('queued'), null, null), 'labels');

    // Assert
    expect(withLabels?.labels).toEqual(['enhancement', 'ui']);
    expect(without).toBeUndefined();
  });

  it('shows the author when the issue has no state details', () => {
    // Act
    const row = keyed(buildFacts(issue('queued', { stateDetails: null }), null, null), 'Author');

    // Assert
    expect(row).toMatchObject({ type: 'text', value: 'dev', mono: false });
  });

  it.each([
    ['Feedback cutoff', { feedbackCutoffAt: '2026-02-01T10:00:00Z' }],
    ['Failed at', { failedAt: '2026-02-01T11:00:00Z' }],
    ['Completed', { completedAt: '2026-02-01T12:00:00Z' }],
  ])('shows %s as a date', (key, overrides) => {
    // Act
    const row = keyed(buildFacts(issue('completed', { stateDetails: details(overrides) }), null, null), key);

    // Assert
    expect(row).toEqual({ type: 'date', key, iso: Object.values(overrides)[0] });
  });

  describe('Run result', () => {
    it('shows a short result unclamped', () => {
      // Act
      const r = fact(buildFacts(issue('failed'), runDetail({ resultText: 'Partial work done.' }), null), 'result');

      // Assert
      expect(r).toMatchObject({ text: 'Partial work done.', long: false });
    });

    it.each([
      ['more than 4 lines', 'a\nb\nc\nd\ne'],
      ['a long paragraph', 'x'.repeat(400)],
    ])('marks a result of %s as long, so it clamps', (_, text) => {
      // Act
      const r = fact(buildFacts(issue('failed'), runDetail({ resultText: text }), null), 'result');

      // Assert
      expect(r?.long).toBe(true);
    });
  });

  describe('Log', () => {
    it('shows the stored log of a finished run', () => {
      // Act
      const l = fact(buildFacts(issue('review'), runDetail({ workerRunId: 'run-done', hasStoredLog: true }), null), 'log');

      // Assert
      expect(l).toEqual({ type: 'log', key: 'Log', workerRunId: 'run-done' });
    });

    it('shows no Log row for a run without a stored log', () => {
      // Act
      const facts = buildFacts(issue('in_progress'), runDetail({ state: 'running' }), null);

      // Assert
      expect(fact(facts, 'log')).toBeUndefined();
    });

    it.each(['publishing', 'publish_failed', 'publish_blocked'] as const)('shows no Log row for a run in %s', (state) => {
      // Act
      const facts = buildFacts(issue('publish_failed'), runDetail({ state, hasStoredLog: true }), null);

      // Assert
      expect(fact(facts, 'log')).toBeUndefined();
    });
  });
});
