import { ChecksRun, IssueDetail, IssueStateDetails, IssueSummary } from '../issues/issue.model';
import { PublishHeldBy, WorkerRunDetail } from '../workers/worker-run.model';
import { CalloutLink, PaneCallout, buildCallout, formatChecksDuration } from './pane-callout.model';
import { ACTIVE_STATES, RESOLVED_STATES } from '../issues/issue-lifecycle.model';

// A medium date as DatePipe renders it, in whatever time zone the test runs in.
const MEDIUM_DATE = /[A-Z][a-z]{2} \d{1,2}, 2026, \d{1,2}:\d{2}:\d{2}\s[AP]M/;

function stateDetails(overrides: Partial<IssueStateDetails> = {}): IssueStateDetails {
  return {
    workerRunId: null,
    branchName: 'feat/42-dark-mode',
    feedbackCutoffAt: null,
    failureReason: null,
    failedAt: null,
    completedAt: null,
    blockedBy: null,
    violations: null,
    transientRetry: null,
    ...overrides,
  };
}

function detail(
  state: IssueDetail['state'],
  details: Partial<IssueStateDetails> | null = {},
  summaryOverrides: Partial<IssueSummary> = {},
): IssueDetail {
  return {
    id: 'abc',
    issueNumber: 42,
    title: 'Enable dark mode',
    state,
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/42',
    runKind: null,
    summary: {
      id: 'abc',
      issueNumber: 42,
      title: 'Enable dark mode',
      state,
      repositorySlug: 'acme/api',
      detectedAt: '2026-01-01T00:00:00Z',
      url: 'https://github.com/acme/api/issues/42',
      stage: null,
      needsAction: false,
      awaitsDispatch: false,
      waitsOnBlockers: false,
      runKind: null,
      repositoryId: 'repo-1',
      enteredStateAt: '2026-01-01T00:00:00Z',
      round: 1,
      ...summaryOverrides,
    },
    author: 'dev',
    labels: [],
    stateDetails: details === null ? null : stateDetails(details),
    kind: { source: 'labelled', kind: 'feature', conflictingTriageKind: null },
    triage: null,
    implementDemand: null,
    demandReason: null,
    demandEscalated: false,
    clarifications: [],
  };
}

function summary(overrides: Partial<IssueSummary> = {}): IssueSummary {
  return {
    id: 'abc',
    issueNumber: 42,
    title: 'Enable dark mode',
    state: 'in_progress',
    repositorySlug: 'acme/api',
    detectedAt: '2026-01-01T00:00:00Z',
    url: 'https://github.com/acme/api/issues/42',
    providerType: 'github',
    stage: 'implement',
    needsAction: false,
    awaitsDispatch: false,
    waitsOnBlockers: false,
    runKind: null,
    repositoryId: 'repo-1',
    enteredStateAt: '2026-01-01T00:00:00Z',
    round: 1,
    ...overrides,
  };
}

function run(overrides: Partial<WorkerRunDetail> = {}): WorkerRunDetail {
  return {
    workerRunId: 'run-1',
    issueId: 'abc',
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

describe('buildCallout', () => {
  describe('one callout per row of the Callout model table', () => {
    it('shows a completed issue as a success with its date and pull request link', () => {
      // Act
      const callout = buildCallout(
        detail('completed', { completedAt: '2026-02-01T12:00:00Z' }),
        null,
        summary({ state: 'completed', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('success');
      expect(callout.title).toBe('Completed');
      expect(callout.lines[0]).toMatch(new RegExp(`^Completed ${MEDIUM_DATE.source}\\.$`));
      expect(callout.links).toEqual([
        { label: 'View PR', href: 'https://github.com/acme/api/pull/7', ariaLabel: 'View pull request for issue #42' },
      ]);
      expect(callout.actions).toEqual([]);
    });

    it('adds the cancel note when the run finished before the cancel took effect', () => {
      // Act
      const callout = buildCallout(
        detail('completed'),
        run({ state: 'completed', cancelRequestedAt: '2026-02-01T11:00:00Z' }),
        null,
        null,
      );

      // Assert
      expect(callout.lines).toContain('The run finished before the cancel took effect.');
    });

    it('shows a secret-blocked push with its findings and guidance, offering Discard run then the confirmation', () => {
      // Arrange
      const findings = [{ path: 'a.env', line: 3, commitSha: 'abc', ruleId: 'aws-key' }];

      // Act
      const callout = buildCallout(
        detail('publish_blocked'),
        run({ state: 'publish_blocked', secretFindings: findings, discardsAt: '2026-03-01T12:00:00Z' }),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Push blocked');
      expect(callout.lines).toEqual([
        "The diff gate found 1 possible secret in the run's changes, so nothing was pushed to feat/42-dark-mode.",
      ]);
      expect(callout.secretFindings).toEqual(findings);
      expect(callout.notes).toHaveLength(1);
      expect(callout.notes[0]).toMatch(new RegExp(
        '^Foundry publishes this run only if you confirm that every finding is a false positive\\. If any finding '
          + 'is a real credential, discard the run and rotate the credential: the worker had it in its workspace\\. '
          + 'Then retry the issue to start a new worker from the branch\\. If no one acts, the run is discarded '
          + `automatically on ${MEDIUM_DATE.source}\\.$`,
      ));
      expect(callout.actions).toEqual(['discard_run', 'confirm_false_positives']);
    });

    it('leaves the auto-discard sentence out of the blocked guidance when the run has no discard date', () => {
      // Act
      const callout = buildCallout(detail('publish_blocked'), run({ state: 'publish_blocked', discardsAt: null }), null, null);

      // Assert
      expect(callout.notes[0]).toMatch(/Then retry the issue to start a new worker from the branch\.$/);
      expect(callout.notes[0]).not.toContain('discarded automatically');
    });

    it('tells a blocked run that was confirmed before that its findings are new, above the findings', () => {
      // Act
      const callout = buildCallout(
        detail('publish_blocked'),
        run({
          state: 'publish_blocked',
          secretFindings: [{ path: 'b.env', line: 9, commitSha: 'def', ruleId: 'generic-api-key' }],
          falsePositivesConfirmedAt: '2026-03-01T10:00:00Z',
        }),
        null,
        null,
      );

      // Assert
      expect(callout.lines).toEqual([
        "The diff gate found 1 possible secret in the run's changes, so nothing was pushed to feat/42-dark-mode.",
        'Earlier findings on this run were confirmed as false positives. These findings are new.',
      ]);
    });

    it('has no re-block line for a run blocked for the first time', () => {
      // Act
      const callout = buildCallout(detail('publish_blocked'), run({ state: 'publish_blocked' }), null, null);

      // Assert
      expect(callout.lines.join(' ')).not.toContain('confirmed as false positives');
    });

    it('shows an exhausted publish with its attempts and reason, offering Retry publish then Discard run', () => {
      // Act
      const callout = buildCallout(
        detail('publish_failed'),
        run({
          state: 'publish_failed',
          publishRetry: { attemptNumber: 5, maxAttempts: 5, nextAttemptAt: null, reason: 'remote rejected', heldBy: null },
          discardsAt: '2026-03-01T12:00:00Z',
        }),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Publish failed');
      expect(callout.lines.slice(0, 2)).toEqual([
        'Publishing failed after 5 attempts: remote rejected.',
        'Fix the cause, then use Retry publish.',
      ]);
      expect(callout.lines[2]).toMatch(new RegExp(`^Unpublished work is discarded on ${MEDIUM_DATE.source}\\.$`));
      expect(callout.actions).toEqual(['retry_publish', 'discard_run']);
    });

    it('shows a diverged branch with both branch links and guidance, offering Retry issue', () => {
      // Act
      const callout = buildCallout(
        detail('branch_diverged', {
          branchUrl: 'https://github.com/acme/api/tree/feat/42-dark-mode',
          sideBranchName: 'feat/42-dark-mode-run',
          sideBranchUrl: 'https://github.com/acme/api/tree/feat/42-dark-mode-run',
          divergenceReason: 'branch-moved',
        }),
        null,
        summary({ state: 'branch_diverged' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('Branch diverged');
      expect(callout.lines[0]).toContain('Someone pushed to the issue branch while the worker ran');
      expect(callout.rows).toEqual([
        {
          key: 'Issue branch',
          value: 'feat/42-dark-mode',
          href: 'https://github.com/acme/api/tree/feat/42-dark-mode',
          ariaLabel: 'View branch feat/42-dark-mode on GitHub',
          mono: true,
        },
        {
          key: "Run's work",
          value: 'feat/42-dark-mode-run',
          href: 'https://github.com/acme/api/tree/feat/42-dark-mode-run',
          ariaLabel: "View the run's branch feat/42-dark-mode-run on GitHub",
          mono: true,
        },
      ]);
      expect(callout.notes).toEqual([
        "Merge the run's branch into the issue branch on GitHub. Foundry continues automatically once the merge lands, or use Retry issue.",
      ]);
      expect(callout.actions).toEqual(['retry_issue']);
    });

    it('words a force-push-protected divergence as a replace', () => {
      // Act
      const callout = buildCallout(
        detail('branch_diverged', { divergenceReason: 'force-push-protected' }),
        null,
        summary({ providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.lines[0]).toContain('GitLab protects the issue branch from force pushes');
      expect(callout.notes[0]).toContain("Replace the issue branch with the run's branch on GitLab");
    });

    it('shows a working issue that publishes as Publishing, with no Stop worker', () => {
      // Act
      const callout = buildCallout(
        detail('in_progress', { workerRunId: 'run-1' }),
        run({ state: 'publishing' }),
        summary({ publishPhase: 'publishing' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Publishing');
      expect(callout.lines).toEqual(["Foundry is publishing the run's commits to feat/42-dark-mode."]);
      expect(callout.actions).toEqual([]);
    });

    it('shows a working issue retrying its publish with the attempt chip and next attempt', () => {
      // Act
      const callout = buildCallout(
        detail('in_progress'),
        run({
          state: 'publish_failed',
          publishRetry: { attemptNumber: 2, maxAttempts: 5, nextAttemptAt: '2026-02-01T12:00:00Z', reason: 'timeout', heldBy: null },
        }),
        summary({ publishPhase: 'retrying' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('Retrying publish');
      expect(callout.chip).toEqual({ label: 'Publish attempt 2 of 5', cssClass: 'badge--retrying', ariaLabel: null });
      expect(callout.lines[0]).toMatch(new RegExp(`^Publishing failed: timeout\\. Next attempt at ${MEDIUM_DATE.source}\\.$`));
      expect(callout.actions).toEqual([]);
    });

    describe('a held publish', () => {
      function held(heldBy: PublishHeldBy, publishPhase: IssueSummary['publishPhase'] = 'held') {
        return buildCallout(
          detail('in_progress'),
          run({
            state: 'publish_failed',
            publishRetry: {
              attemptNumber: 2,
              maxAttempts: 5,
              nextAttemptAt: '2026-02-01T12:00:00Z',
              reason: 'Held before publishing: token unusable',
              heldBy,
            },
            discardsAt: '2026-03-01T12:00:00Z',
          }),
          summary({ publishPhase }),
          null,
        );
      }

      it('waits to publish with no attempt chip, ending on the discard date', () => {
        // Act
        const callout = held('token_unusable');

        // Assert
        expect(callout.tone).toBe('warning');
        expect(callout.title).toBe('Waiting to publish');
        expect(callout.chip).toBeNull();
        expect(callout.lines).toHaveLength(2);
        expect(callout.lines[1]).toMatch(new RegExp(`^Unpublished work is discarded on ${MEDIUM_DATE.source}\\.$`));
      });

      it.each<[PublishHeldBy, string, CalloutLink]>([
        [
          'host_paused',
          'The provider host is paused. Publishing resumes on its own once a probe reaches it.',
          { label: 'Open provider hosts', href: '/settings/provider-hosts', ariaLabel: 'Open provider hosts', route: ['/settings/provider-hosts'] },
        ],
        [
          'token_unusable',
          'The account token for this repository is not usable. Publishing resumes on its own once the token works '
            + 'again; replace it on the account page.',
          { label: 'Open accounts', href: '/settings/accounts', ariaLabel: 'Open accounts', route: ['/settings/accounts'] },
        ],
        [
          'write_access_refused',
          "The provider refused the account token's access to this repository. Publishing resumes once its write "
            + 'access is confirmed again.',
          { label: 'Open repository', href: '/settings/repositories/repo-1', ariaLabel: 'Open repository', route: ['/settings/repositories', 'repo-1'] },
        ],
        [
          'write_access_denied',
          'The account token cannot write to this repository. Publishing resumes once its write access is granted.',
          { label: 'Open repository', href: '/settings/repositories/repo-1', ariaLabel: 'Open repository', route: ['/settings/repositories', 'repo-1'] },
        ],
      ])('names the %s cause and links to where it is fixed', (heldBy, line, link) => {
        // Act
        const callout = held(heldBy);

        // Assert
        expect(callout.lines[0]).toBe(line);
        expect(callout.links).toEqual([link]);
      });

      it('offers Discard run and no Retry publish or Stop worker', () => {
        // Act
        const callout = held('write_access_denied');

        // Assert
        expect(callout.actions).toEqual(['discard_run']);
      });

      it('waits to publish while the summary still reads retrying', () => {
        // Act
        const callout = held('host_paused', 'retrying');

        // Assert
        expect(callout.title).toBe('Waiting to publish');
        expect(callout.actions).toEqual(['discard_run']);
      });

      it('waits to publish from the run alone when no summary is loaded', () => {
        // Act
        const callout = buildCallout(
          detail('in_progress'),
          run({
            state: 'publish_failed',
            publishRetry: { attemptNumber: 1, maxAttempts: 5, nextAttemptAt: null, reason: 'held', heldBy: 'host_paused' },
          }),
          null,
          null,
        );

        // Assert
        expect(callout.title).toBe('Waiting to publish');
        expect(callout.lines).toEqual([
          'The provider host is paused. Publishing resumes on its own once a probe reaches it.',
        ]);
      });

      it('keeps Retrying publish for a retry that nothing holds', () => {
        // Act
        const callout = buildCallout(
          detail('in_progress'),
          run({
            state: 'publish_failed',
            publishRetry: { attemptNumber: 2, maxAttempts: 5, nextAttemptAt: null, reason: 'timeout', heldBy: null },
          }),
          summary({ publishPhase: 'retrying' }),
          null,
        );

        // Assert
        expect(callout.title).toBe('Retrying publish');
        expect(callout.actions).toEqual([]);
      });
    });

    it('asks for more triage detail with a link to the posted question, leaving the questions to Clarifications', () => {
      // Act
      const callout = buildCallout(
        detail('awaiting_input', {
          awaitingInput: {
            questions: [{ $type: 'legacy', question: 'Which API?', context: 'Two exist.', recommendation: 'The v2 one.' }],
            postStatus: 'posted',
            postedAt: '2026-02-01T12:00:00Z',
            commentUrl: 'https://github.com/acme/api/issues/42#c1',
            postFailureReason: null,
            nextPostAttemptAt: null,
            reminderSentAt: '2026-02-04T12:00:00Z',
            reminderDueAt: null,
            resumeTarget: 'retriage',
          },
        }, { providerType: 'github' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('Triage needs more detail');
      expect(callout.lines).toEqual([
        'The questions are posted on the issue; once a reply settles, Foundry triages again.',
      ]);
      expect(callout.list).toBeNull();
      expect(callout.notes).toEqual([]);
      expect(callout.links).toEqual([]);
      expect(callout.primaryLink).toEqual({
        label: 'Answer on GitHub',
        href: 'https://github.com/acme/api/issues/42#c1',
        ariaLabel: 'Answer the questions on issue #42 (opens GitHub in a new tab)',
      });
      expect(callout.actions).toEqual(['continue_without_answer']);
    });

    it('links the issue itself when the posted question has no comment URL', () => {
      // Act
      const callout = buildCallout(
        detail('awaiting_input', {
          awaitingInput: {
            questions: [{ $type: 'legacy', question: 'Which API?', context: '' }],
            postStatus: 'posted',
            postedAt: '2026-02-01T12:00:00Z',
            commentUrl: null,
            postFailureReason: null,
            nextPostAttemptAt: null,
            reminderSentAt: null,
            reminderDueAt: null,
            resumeTarget: 'revision',
          },
        }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.primaryLink?.href).toBe('https://github.com/acme/api/issues/42');
    });

    it('has no primary link when posting the questions failed', () => {
      // Act
      const callout = buildCallout(
        detail('awaiting_input', {
          awaitingInput: {
            questions: [{ $type: 'legacy', question: 'Which API?', context: '' }],
            postStatus: 'failed',
            postedAt: null,
            commentUrl: null,
            postFailureReason: 'rate limited',
            nextPostAttemptAt: null,
            reminderSentAt: null,
            reminderDueAt: null,
            resumeTarget: 'revision',
          },
        }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.primaryLink).toBeNull();
      expect(callout.actions).toContain('retry_post');
    });

    it('links the pull request from a review callout with no action', () => {
      // Act
      const callout = buildCallout(
        detail('review', {}, { pullRequestUrl: 'https://github.com/acme/api/pull/7', providerType: 'github' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.actions).toEqual([]);
      expect(callout.primaryLink).toEqual({
        label: 'Open PR',
        href: 'https://github.com/acme/api/pull/7',
        ariaLabel: 'Open the pull request for issue #42 (opens GitHub in a new tab)',
      });
    });

    it('has no primary link in a review callout that offers an action', () => {
      // Act
      const callout = buildCallout(
        detail('review', { reviewOutcome: 'skipped' }, { pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.actions.length).toBeGreaterThan(0);
      expect(callout.primaryLink).toBeNull();
    });

    it('asks for answers to open questions, offering Retry post when posting them failed', () => {
      // Act
      const callout = buildCallout(
        detail('awaiting_input', {
          awaitingInput: {
            questions: [{ $type: 'legacy', question: 'Which API?', context: '' }],
            postStatus: 'failed',
            postedAt: null,
            commentUrl: null,
            postFailureReason: 'rate limited',
            nextPostAttemptAt: null,
            reminderSentAt: null,
            reminderDueAt: null,
            resumeTarget: 'revision',
          },
        }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Needs answers');
      expect(callout.lines).toEqual([
        'Answer the questions on the issue. Once a reply settles, Foundry resumes the work.',
      ]);
      expect(callout.list).toBeNull();
      expect(callout.notes).toEqual([]);
      expect(callout.links).toEqual([]);
      expect(callout.actions).toEqual(['retry_post', 'continue_without_answer']);
    });

    it('shows a failed triage with its failure chip and reason, offering Retry triage and Skip triage', () => {
      // Act
      const callout = buildCallout(
        detail('triage_failed', { failureReason: 'Verdict did not parse' }),
        run({ state: 'failed', failureCategory: 'verdict_invalid', failureSummary: 'Bad JSON' }),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Triage did not finish');
      expect(callout.chip).toEqual({
        label: 'INVALID VERDICT',
        cssClass: 'badge--failure-verdict-invalid',
        ariaLabel: 'Failure category: INVALID VERDICT',
      });
      expect(callout.lines).toEqual([
        'Retry triage to run it again, or skip triage to queue the issue without a readiness check.',
        'Bad JSON',
        'Verdict did not parse',
      ]);
      expect(callout.actions).toEqual(['retry_triage', 'skip_triage']);
    });

    it('shows a failed run with its failure reason, offering Retry issue', () => {
      // Act
      const callout = buildCallout(detail('failed', { failureReason: 'Exit code 1' }), null, null, null);

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Run failed');
      expect(callout.lines).toEqual(['Exit code 1']);
      expect(callout.rows).toEqual([]);
      expect(callout.actions).toEqual(['retry_issue']);
    });

    it('titles a failed run whose checks still fail, listing the failing checks', () => {
      // Act
      const callout = buildCallout(
        detail('failed', {
          checksOutcome: 'still_failing',
          failingChecks: [{ name: 'build', conclusion: 'failure', detailsUrl: 'https://ci/1' }],
        }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Checks still failing');
      expect(callout.list).toEqual({
        heading: 'Failing checks',
        items: [
          {
            text: 'build',
            detail: null,
            recommendation: null,
            badge: 'failure',
            link: { label: 'View details', href: 'https://ci/1', ariaLabel: 'View details for failing check build' },
          },
        ],
      });
    });

    it('shows a continuable failure as work kept, offering Retry issue and Retry fresh', () => {
      // Act
      const callout = buildCallout(
        detail('continuable_failed'),
        run({ state: 'failed', failureCategory: 'cancelled' }),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Run stopped with work kept');
      expect(callout.chip?.label).toBe('CANCELLED');
      expect(callout.lines).toEqual([
        "The branch keeps the run's commits. Retry continues from them; Retry fresh starts over from the default branch.",
      ]);
      expect(callout.actions).toEqual(['retry_issue', 'retry_fresh']);
    });

    it.each([
      ['failed_checks', 'Checks fix failed'],
      ['rebase_conflict', 'Conflict resolution failed'],
      ['input_provided', 'Resume failed'],
      ['review_feedback', 'Revision failed'],
    ] as const)('titles a revision failure triggered by %s "%s", offering Retry issue', (trigger, title) => {
      // Act
      const callout = buildCallout(
        detail('revision_failed', { revisionTriggerKind: trigger, failureReason: 'Exit code 1' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe(title);
      expect(callout.lines).toEqual(['Exit code 1']);
      expect(callout.actions).toEqual(['retry_issue']);
    });

    it('shows an unchanged run as No changes with its reason, offering Retry issue', () => {
      // Act
      const callout = buildCallout(detail('unchanged', { failureReason: 'Nothing to do' }), null, null, null);

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('No changes');
      expect(callout.lines).toEqual(['The run finished without changing any files.', 'Nothing to do']);
      expect(callout.rows).toEqual([]);
      expect(callout.actions).toEqual(['retry_issue']);
    });

    it.each([
      ['failed_checks', { checksFixAttempts: 2 }, 'Fixing checks (attempt 2 of 2)', 'Fixing checks — a worker is running.'],
      ['input_provided', {}, 'Resuming after input', 'A worker is applying the answers to the open questions.'],
      ['rebase_conflict', {}, 'Resolving conflicts (attempt 1 of 2)', 'Resolving conflicts with the default branch — a worker is running.'],
      ['review_feedback', {}, 'Addressing review', 'A worker is addressing reviewer feedback.'],
      ['review_findings', {}, 'Fixing review findings', "A worker is fixing what Foundry's review found."],
    ] as const)('shows a revision in progress for %s with its chip label as title, offering Stop worker', (trigger, extra, title, line) => {
      // Act
      const callout = buildCallout(
        detail('revision_in_progress', { revisionTriggerKind: trigger, ...extra }),
        run(),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe(title);
      expect(callout.lines).toEqual([line]);
      expect(callout.actions).toEqual(['stop_worker']);
    });

    it('shows a queued revision with its queued message and no actions', () => {
      // Act
      const callout = buildCallout(
        detail('revision_queued', { revisionTriggerKind: 'failed_checks' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Fixing checks (attempt 1 of 2)');
      expect(callout.lines).toEqual(['Fix run queued — checks failed on the PR.']);
      expect(callout.actions).toEqual([]);
    });

    it('shows an implementing issue, offering Stop worker', () => {
      // Act
      const callout = buildCallout(detail('in_progress'), run(), summary(), null);

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Implementing');
      expect(callout.lines).toEqual(['A worker is implementing this issue.']);
      expect(callout.actions).toEqual(['stop_worker']);
    });

    it('offers Stop worker before the run detail has loaded', () => {
      // Act
      const callout = buildCallout(detail('in_progress'), null, null, null);

      // Assert
      expect(callout.actions).toEqual(['stop_worker']);
    });

    it('shows a running triage, offering Stop worker', () => {
      // Act
      const callout = buildCallout(detail('triage_in_progress', null), run({ role: 'triage' }), null, null);

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Triaging');
      expect(callout.lines).toEqual(['A triage worker is reading the issue and the repository.']);
      expect(callout.actions).toEqual(['stop_worker']);
    });

    it('shows a pending rebase with no actions', () => {
      // Act
      const callout = buildCallout(detail('rebase_pending'), null, null, null);

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Rebasing');
      expect(callout.lines).toEqual(['Foundry is rebasing the branch onto the default branch.']);
      expect(callout.actions).toEqual([]);
    });

    it('shows pending checks in the provider’s term for a pull request', () => {
      // Act
      const callout = buildCallout(detail('checks_pending'), null, summary({ providerType: 'gitlab' }), null);

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Checks running');
      expect(callout.lines).toEqual(['Waiting for CI checks on the merge request.']);
    });

    it('explains that new commits on GitHub sent the issue back from review, linking the pull request', () => {
      // Act
      const callout = buildCallout(
        detail('checks_pending', { checksPendingReason: 'head_moved' }),
        null,
        summary({ state: 'checks_pending', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Checks re-running');
      expect(callout.lines).toEqual([
        'The pull request\'s branch changed on GitHub after its checks finished, so it left your review.',
        'Waiting for CI checks on the new commits.',
      ]);
      expect(callout.links).toEqual([
        { label: 'View PR', href: 'https://github.com/acme/api/pull/7', ariaLabel: 'View pull request for issue #42' },
      ]);
    });

    it('explains new commits on a merge request in GitLab terms', () => {
      // Act
      const callout = buildCallout(
        detail('checks_pending', { checksPendingReason: 'head_moved' }),
        null,
        summary({ state: 'checks_pending', providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.title).toBe('Checks re-running');
      expect(callout.lines[0]).toBe(
        'The merge request\'s branch changed on GitLab after its checks finished, so it left your review.',
      );
    });

    it('explains that the pull request\'s checks passed on a rerun of the same commits, linking it', () => {
      // Act
      const callout = buildCallout(
        detail('checks_pending', { checksPendingReason: 'checks_rerun' }),
        null,
        summary({ state: 'checks_pending', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Checks passed on a rerun');
      expect(callout.lines).toEqual([
        'The pull request\'s checks ran again on the same commits and passed. Foundry is confirming the result.',
      ]);
      expect(callout.links).toEqual([
        { label: 'View PR', href: 'https://github.com/acme/api/pull/7', ariaLabel: 'View pull request for issue #42' },
      ]);
    });

    it('explains a checks rerun on a merge request without a link when it has none', () => {
      // Act
      const callout = buildCallout(
        detail('checks_pending', { checksPendingReason: 'checks_rerun' }),
        null,
        summary({ state: 'checks_pending', providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.title).toBe('Checks passed on a rerun');
      expect(callout.lines).toEqual([
        'The merge request\'s checks ran again on the same commits and passed. Foundry is confirming the result.',
      ]);
      expect(callout.links).toEqual([]);
    });

    for (const [name, reason] of [
      ['after_run', 'after_run'],
      ['null', null],
      ['an unknown value', 'from_the_future'],
    ] as const) {
      it(`keeps today's pending-checks copy when the reason is ${name}`, () => {
        // Act
        const callout = buildCallout(
          detail('checks_pending', { checksPendingReason: reason as IssueStateDetails['checksPendingReason'] }),
          null,
          summary({ state: 'checks_pending', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
          null,
        );

        // Assert
        expect(callout.title).toBe('Checks running');
        expect(callout.lines).toEqual(['Waiting for CI checks on the pull request.']);
        expect(callout.links).toEqual([]);
      });
    }

    it('keeps today\'s pending-checks copy when the reason is missing', () => {
      // Act
      const callout = buildCallout(
        detail('checks_pending'),
        null,
        summary({ state: 'checks_pending', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.title).toBe('Checks running');
      expect(callout.lines).toEqual(['Waiting for CI checks on the pull request.']);
      expect(callout.links).toEqual([]);
    });

    it('shows a review whose checks failed with no failing check identified', () => {
      // Act
      const callout = buildCallout(
        detail('review', { checksOutcome: 'still_failing', failingChecks: [] }),
        null,
        summary({ state: 'review', checksOutcome: 'still_failing', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Checks failing');
      expect(callout.lines).toEqual([
        "Checks failed, but no failing check could be identified. Open the pull request's checks on GitHub.",
      ]);
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
    });

    it('shows a review whose checks still fail after the fix cap, listing them', () => {
      // Act
      const callout = buildCallout(
        detail('review', { checksOutcome: 'still_failing', failingChecks: [{ name: 'lint', conclusion: 'failure' }] }),
        null,
        summary({ state: 'review', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Checks still failing');
      expect(callout.lines).toEqual(['Foundry stopped fixing checks after 2 attempts. Review the pull request on GitHub.']);
      expect(callout.list?.heading).toBe('Failing checks');
      expect(callout.list?.items.map((i) => i.text)).toEqual(['lint']);
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
      expect(callout.actions).toEqual(['fix_checks']);
    });

    it.each([['passed'], ['infrastructure_failed'], ['unfinished'], ['unreadable'], ['none_detected']] as const)(
      'offers no checks fix for a review whose checks are %s',
      (checksOutcome) => {
        // Act
        const callout = buildCallout(detail('review', { checksOutcome }), null, summary({ state: 'review', checksOutcome }), null);

        // Assert
        expect(callout.actions).not.toContain('fix_checks');
      },
    );

    it('offers no checks fix outside review', () => {
      // Act
      const callout = buildCallout(
        detail('revision_queued', { checksOutcome: 'still_failing' }),
        null,
        summary({ state: 'revision_queued', checksOutcome: 'still_failing' }),
        null,
      );

      // Assert
      expect(callout.actions).not.toContain('fix_checks');
    });

    it("shows a review whose checks failed before running any code as CI couldn't run, listing the checks", () => {
      // Act
      const callout = buildCallout(
        detail('review', {
          checksOutcome: 'infrastructure_failed',
          failingChecks: [
            {
              name: 'build',
              conclusion: 'ci_quota_exceeded',
              detailsUrl: 'https://gitlab.com/acme/api/-/jobs/1',
            },
          ],
        }),
        null,
        summary({
          state: 'review',
          checksOutcome: 'infrastructure_failed',
          providerType: 'gitlab',
          pullRequestUrl: 'https://gitlab.com/acme/api/-/merge_requests/7',
        }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe("CI couldn't run");
      expect(callout.lines).toEqual([
        "The merge request's checks failed before running any code, so Foundry didn't start a fix run.",
        'Retry the failed jobs on GitLab. Foundry picks up the result once they pass.',
      ]);
      expect(callout.list?.heading).toBe("Checks that couldn't run");
      expect(callout.list?.items.map((i) => [i.text, i.badge, i.link?.href, i.link?.ariaLabel])).toEqual([
        ['build', 'ci_quota_exceeded', 'https://gitlab.com/acme/api/-/jobs/1', 'View details for failing check build'],
      ]);
      expect(callout.links.map((l) => l.label)).toEqual(['View MR']);
    });

    it("keeps the CI couldn't run title when no check that couldn't run was identified", () => {
      // Act
      const callout = buildCallout(
        detail('review', { checksOutcome: 'infrastructure_failed', failingChecks: [] }),
        null,
        summary({ state: 'review', checksOutcome: 'infrastructure_failed', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe("CI couldn't run");
      expect(callout.lines).toEqual([
        "CI failed before running any code, but no job could be identified. Open the pull request's checks on GitHub.",
        'Retry the failed jobs on GitHub. Foundry picks up the result once they pass.',
      ]);
      expect(callout.list).toBeNull();
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
    });

    it("shows CI couldn't run rather than a skipped merge", () => {
      // Act
      const callout = buildCallout(
        detail('review', {
          checksOutcome: 'infrastructure_failed',
          failingChecks: [{ name: 'build', conclusion: 'ci_quota_exceeded' }],
        }),
        null,
        summary({ state: 'review', checksOutcome: 'infrastructure_failed', mergeOutcome: 'skipped' }),
        null,
      );

      // Assert
      expect(callout.title).toBe("CI couldn't run");
    });

    it('shows Foundry merging a pull request whose checks passed', () => {
      // Act
      const callout = buildCallout(detail('merge_pending'), null, summary({ state: 'merge_pending' }), null);

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Merging');
      expect(callout.lines).toEqual(['Checks passed. Foundry is merging the pull request on GitHub.']);
    });

    it('shows Foundry merging a merge request in GitLab terms', () => {
      // Act
      const callout = buildCallout(
        detail('merge_pending'),
        null,
        summary({ state: 'merge_pending', providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.lines).toEqual(['Checks passed. Foundry is merging the merge request on GitLab.']);
    });

    for (const [reason, line] of [
      [
        'not_mergeable',
        'Checks passed, but GitHub refused the merge: conflicts, a branch rule or missing approvals. '
          + 'Resolve it on GitHub and merge the pull request yourself.',
      ],
      [
        'unauthorized',
        "Checks passed, but the account's token isn't allowed to merge on GitHub. "
          + 'Grant it merge access, or merge the pull request yourself.',
      ],
      [
        'head_moved',
        "Checks passed, but new commits reached the pull request after the checks ran, so Foundry didn't merge "
          + 'unchecked work. Review the pull request on GitHub.',
      ],
      [
        'provider_error',
        'Checks passed, but GitHub kept failing when Foundry tried to merge. Merge the pull request yourself on GitHub.',
      ],
      ['from_the_future', "Checks passed, but Foundry didn't merge the pull request. Review it on GitHub."],
      [null, "Checks passed, but Foundry didn't merge the pull request. Review it on GitHub."],
    ] as const) {
      it(`explains a skipped merge (${reason ?? 'no reason'}) and links the pull request`, () => {
        // Act
        const callout = buildCallout(
          detail('review', { checksOutcome: 'passed', mergeOutcome: 'skipped', mergeSkippedReason: reason }),
          null,
          summary({
            state: 'review',
            checksOutcome: 'passed',
            mergeOutcome: 'skipped',
            mergeSkippedReason: reason,
            pullRequestUrl: 'https://github.com/acme/api/pull/7',
          }),
          null,
        );

        // Assert
        expect(callout.tone).toBe('warning');
        expect(callout.title).toBe('Merge skipped');
        expect(callout.lines).toEqual([line, 'Foundry addresses review comments in a revision run.']);
        expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
      });
    }

    it('explains a skipped merge on GitLab in merge-request terms', () => {
      // Act
      const callout = buildCallout(
        detail('review', { mergeOutcome: 'skipped', mergeSkippedReason: 'head_moved' }),
        null,
        summary({ state: 'review', providerType: 'gitlab', mergeOutcome: 'skipped', mergeSkippedReason: 'head_moved' }),
        null,
      );

      // Assert
      expect(callout.lines[0]).toBe(
        "Checks passed, but new commits reached the merge request after the checks ran, so Foundry didn't merge "
          + 'unchecked work. Review the merge request on GitLab.',
      );
    });

    it('shows a review whose merge setting was off as ready for review', () => {
      // Act
      const callout = buildCallout(
        detail('review', { mergeOutcome: 'disabled' }),
        null,
        summary({ state: 'review', mergeOutcome: 'disabled' }),
        null,
      );

      // Assert
      expect(callout.title).toBe('PR ready for review');
    });

    it('shows a merge request ready for review on GitLab', () => {
      // Act
      const callout = buildCallout(
        detail('review'),
        null,
        summary({ state: 'review', providerType: 'gitlab', pullRequestUrl: 'https://gitlab.com/acme/api/-/merge_requests/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('success');
      expect(callout.title).toBe('MR ready for review');
      expect(callout.lines).toEqual([
        'Review the merge request on GitLab. Foundry addresses review comments in a revision run.',
      ]);
      expect(callout.links).toEqual([
        {
          label: 'View MR',
          href: 'https://gitlab.com/acme/api/-/merge_requests/7',
          ariaLabel: 'View merge request for issue #42',
        },
      ]);
      expect(callout.actions).toEqual([]);
    });

    it.each(['detected', 'triage_queued'] as const)('shows %s as waiting for triage with its queue position', (state) => {
      // Act
      const callout = buildCallout(detail(state, null), null, null, 3);

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Waiting for triage');
      expect(callout.lines).toEqual(['Waiting for a worker to triage this issue.', '#3 in the dispatch queue.']);
      expect(callout.actions).toEqual([]);
    });

    it('shows a queued issue first in line as Next up, offering Re-triage', () => {
      // Act
      const callout = buildCallout(detail('queued', null), null, null, 1);

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Queued');
      expect(callout.lines).toEqual(['Next up.']);
      expect(callout.actions).toEqual(['retriage']);
    });

    it('shows a queued continuation continuing from the issue branch, with no actions', () => {
      // Act
      const callout = buildCallout(detail('continuation_queued'), null, null, 2);

      // Assert
      expect(callout.title).toBe('Queued');
      expect(callout.lines).toEqual(['#2 in the dispatch queue.', 'Continues from the issue branch.']);
      expect(callout.actions).toEqual([]);
    });

    it('shows a blocked issue naming its blockers, offering Re-triage', () => {
      // Act
      const callout = buildCallout(
        detail('blocked', { blockedBy: [{ issueNumber: 12, reason: null }, { issueNumber: 14, reason: 'API first' }] }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Blocked');
      expect(callout.lines).toEqual(['Waiting on #12, #14. It queues once they close.']);
      expect(callout.actions).toEqual(['retriage']);
    });

    it('shows a triage-blocked issue waiting for its blockers, listing them with no actions', () => {
      // Act
      const callout = buildCallout(
        detail('triage_blocked', { blockedBy: [{ issueNumber: 12, reason: 'Needs the schema' }, { issueNumber: 14, reason: null }] }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Waiting for blockers');
      expect(callout.lines).toEqual(['Waiting for its blockers to close. Triage runs once they do.']);
      expect(callout.list).toEqual({
        heading: 'Blocked by',
        items: [
          { text: '#12', detail: 'Triage: Needs the schema', recommendation: null, badge: null, link: null },
          { text: '#14', detail: null, recommendation: null, badge: null, link: null },
        ],
      });
      expect(callout.actions).toEqual([]);
    });
  });

  describe('held revisions and continuations', () => {
    it('shows a blocked revision naming its blockers, linking its pull request, with no actions', () => {
      // Act
      const callout = buildCallout(
        detail('revision_blocked', { blockedBy: [{ issueNumber: 12, reason: null }, { issueNumber: 15, reason: null }] }),
        null,
        summary({ state: 'revision_blocked', pullRequestUrl: 'https://github.com/acme/api/pull/7' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Revision blocked');
      expect(callout.lines).toEqual([
        'Waiting on #12, #15. The revision runs once they close, or the pull request closes.',
      ]);
      expect(callout.links).toEqual([
        { label: 'View PR', href: 'https://github.com/acme/api/pull/7', ariaLabel: 'View pull request for issue #42' },
      ]);
      expect(callout.actions).toEqual([]);
    });

    it('shows a blocked revision whose blockers are not listed as waiting on its blockers', () => {
      // Act
      const callout = buildCallout(detail('revision_blocked', { blockedBy: [] }), null, null, null);

      // Assert
      expect(callout.lines).toEqual([
        'Waiting on its blockers. The revision runs once they close, or the pull request closes.',
      ]);
    });

    it('shows a blocked continuation naming its blockers, with no pull request link and no actions', () => {
      // Act
      const callout = buildCallout(
        detail('continuation_blocked', { blockedBy: [{ issueNumber: 12, reason: null }] }),
        null,
        summary({ state: 'continuation_blocked', pullRequestUrl: null }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Continuation blocked');
      expect(callout.lines).toEqual(['Waiting on #12. It continues from the issue branch once they close.']);
      expect(callout.links).toEqual([]);
      expect(callout.actions).toEqual([]);
    });

    it('shows a blocked continuation whose blockers are not listed as waiting on its blockers', () => {
      // Act
      const callout = buildCallout(detail('continuation_blocked', { blockedBy: [] }), null, null, null);

      // Assert
      expect(callout.lines).toEqual(['Waiting on its blockers. It continues from the issue branch once they close.']);
    });
  });

  describe('every known state', () => {
    it.each([...ACTIVE_STATES, ...RESOLVED_STATES])('gives %s its own callout rather than the raw state name', (state) => {
      // Act
      const callout = buildCallout(detail(state), null, null, null);

      // Assert
      expect(callout.title).not.toBe(state);
    });
  });

  describe('review step (ADR 0113)', () => {
    it('shows a queued review with its queue position and no actions', () => {
      // Act
      const callout = buildCallout(detail('review_queued'), null, summary({ state: 'review_queued' }), 2);

      // Assert
      expect(callout.tone).toBe('neutral');
      expect(callout.title).toBe('Waiting for review');
      expect(callout.lines).toEqual([
        'Checks passed. Waiting for a worker to review the pull request.',
        '#2 in the dispatch queue.',
      ]);
      expect(callout.actions).toEqual([]);
    });

    it('shows a running review in merge-request terms, offering Stop worker', () => {
      // Act
      const callout = buildCallout(
        detail('review_in_progress'),
        run({ role: 'review' }),
        summary({ state: 'review_in_progress', providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Reviewing');
      expect(callout.lines).toEqual(['A review worker is checking the merge request against the issue.']);
      expect(callout.actions).toEqual(['stop_worker']);
    });

    it('shows a failed review run with its failure and the pending automatic retry', () => {
      // Act
      const callout = buildCallout(
        detail('review_failed', {
          failureReason: 'API overloaded',
          transientRetry: { attemptNumber: 1, maxAttempts: 3, isExhausted: false, nextAttemptDueAt: null },
        }),
        run({ role: 'review', state: 'failed', failureCategory: 'transient_api_error' }),
        null,
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('Review run failed');
      expect(callout.chip?.label).toBe('CLAUDE API ERROR');
      expect(callout.lines).toEqual([
        'API overloaded',
        'Attempt 1 of 3. Automatic retry pending — next attempt shortly.',
      ]);
      expect(callout.actions).toEqual([]);
    });

    it('shows a skipped review with its reason, offering Retry review', () => {
      // Act
      const callout = buildCallout(
        detail('review', { checksOutcome: 'passed', reviewOutcome: 'skipped', reviewSkippedReason: 'verdict_invalid' }),
        null,
        summary({
          state: 'review',
          checksOutcome: 'passed',
          reviewOutcome: 'skipped',
          reviewSkippedReason: 'verdict_invalid',
          pullRequestUrl: 'https://github.com/acme/api/pull/7',
        }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('Review skipped');
      expect(callout.lines).toEqual([
        "Checks passed, but Foundry's review didn't finish: invalid verdict.",
        'Review the pull request on GitHub, or retry the review.',
      ]);
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
      expect(callout.actions).toEqual(['retry_review']);
    });

    it('reads the skipped review from the detail on a deep link without a summary', () => {
      // Act
      const callout = buildCallout(
        detail('review', { reviewOutcome: 'skipped', reviewSkippedReason: null }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Review skipped');
      expect(callout.lines[0]).toBe("Checks passed, but Foundry's review didn't finish.");
      expect(callout.actions).toEqual(['retry_review']);
    });

    it('puts CI that could not run ahead of a skipped review', () => {
      // Act
      const callout = buildCallout(
        detail('review', { checksOutcome: 'infrastructure_failed', reviewOutcome: 'skipped' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe("CI couldn't run");
      expect(callout.actions).toEqual(['retry_review']);
    });

    it('puts a skipped review ahead of a skipped merge', () => {
      // Act
      const callout = buildCallout(
        detail('review', { reviewOutcome: 'skipped', mergeOutcome: 'skipped', mergeSkippedReason: 'head_moved' }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Review skipped');
    });

    it('offers no Retry review when the review was not skipped', () => {
      // Act
      const callout = buildCallout(detail('review', { checksOutcome: 'passed' }), null, null, null);

      // Assert
      expect(callout.actions).toEqual([]);
    });

    it.each([
      ['revision_queued', 'neutral', "Queued to fix what Foundry's review found."],
      ['revision_in_progress', 'working', "A worker is fixing what Foundry's review found."],
    ] as const)('titles a %s findings fix apart from addressing review', (state, tone, line) => {
      // Act
      const callout = buildCallout(detail(state, { revisionTriggerKind: 'review_findings' }), null, null, null);

      // Assert
      expect(callout.tone).toBe(tone);
      expect(callout.title).toBe('Fixing review findings');
      expect(callout.lines).toEqual([line]);
    });

    it('titles a failed findings fix', () => {
      // Act
      const callout = buildCallout(detail('revision_failed', { revisionTriggerKind: 'review_findings' }), null, null, null);

      // Assert
      expect(callout.title).toBe('Findings fix failed');
    });
  });

  describe('before-ready rebase', () => {
    const PR_URL = 'https://github.com/acme/api/pull/7';
    const PR_LINK = { label: 'View PR', href: PR_URL, ariaLabel: 'View pull request for issue #42' };

    function beforeReady(
      state: IssueDetail['state'],
      details: Partial<IssueStateDetails>,
      providerType = 'github',
      pullRequestUrl: string | null = PR_URL,
    ) {
      return buildCallout(detail(state, details), null, summary({ state, providerType, pullRequestUrl }), null);
    }

    describe('rebase_pending', () => {
      it.each([
        [0, 'Rebasing before review (round 1 of 3)'],
        [2, 'Rebasing before review (round 3 of 3)'],
      ])('titles a before-ready rebase with %s rounds spent as "%s"', (spent, title) => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: spent,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.title).toBe(title);
      });

      it('explains a before-ready rebase, linking the pull request', () => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: 0,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.lines).toEqual([
          'Checks and review passed. Foundry is bringing the pull request up to date with the default branch before '
            + 'marking it ready.',
          'If it rebases, checks run again before it reaches you.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
        expect(callout.chip).toBeNull();
        expect(callout.rows).toEqual([]);
      });

      it('shows the round without a limit when the limit is missing', () => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: 1,
          beforeReadyRoundLimit: null,
        });

        // Assert
        expect(callout.title).toBe('Rebasing before review (round 2)');
      });

      it('drops the round when the spent rounds are missing', () => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: null,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.title).toBe('Rebasing before review');
      });

      it('explains the check-only pass once every round is spent', () => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: 3,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.title).toBe('Checking the branch is up to date');
        expect(callout.lines).toEqual([
          'Foundry used all its rebase rounds, so it only checks whether the pull request fell behind before marking '
            + 'it ready.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
      });

      it('carries no catch-up copy', () => {
        // Act
        const callout = beforeReady('rebase_pending', {
          rebasePendingReason: 'before_ready',
          beforeReadyRounds: 0,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.title).not.toContain('Catching up');
        expect(callout.lines.join(' ')).not.toContain('catch');
      });
    });

    describe('checks_pending', () => {
      it.each([
        [1, 'Checks re-running before review (round 1 of 3)'],
        [3, 'Checks re-running before review (round 3 of 3)'],
      ])('titles checks after a before-ready rebase with %s rounds spent as "%s"', (spent, title) => {
        // Act
        const callout = beforeReady('checks_pending', {
          checksPendingReason: 'before_ready',
          beforeReadyRounds: spent,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.title).toBe(title);
      });

      it('explains checks on the rebased commits, linking the pull request', () => {
        // Act
        const callout = beforeReady('checks_pending', {
          checksPendingReason: 'before_ready',
          beforeReadyRounds: 1,
          beforeReadyRoundLimit: 3,
        });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.lines).toEqual([
          'Foundry rebased the pull request onto the default branch before marking it ready.',
          'Waiting for CI checks on the rebased commits.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
      });

      it('shows the round without a limit on GitLab in merge-request terms', () => {
        // Act
        const callout = beforeReady(
          'checks_pending',
          { checksPendingReason: 'before_ready', beforeReadyRounds: 2, beforeReadyRoundLimit: null },
          'gitlab',
          null,
        );

        // Assert
        expect(callout.title).toBe('Checks re-running before review (round 2)');
        expect(callout.lines[0]).toBe('Foundry rebased the merge request onto the default branch before marking it ready.');
        expect(callout.links).toEqual([]);
      });

      it('drops the round when the spent rounds are missing', () => {
        // Act
        const callout = beforeReady('checks_pending', { checksPendingReason: 'before_ready', beforeReadyRounds: null });

        // Assert
        expect(callout.title).toBe('Checks re-running before review');
      });
    });

    describe('review, fell behind', () => {
      function fellBehind(overrides: Partial<IssueSummary> = {}, providerType = 'github') {
        return buildCallout(
          detail('review', { rebaseOutcome: 'skipped', rebaseSkippedReason: 'fell-behind' }),
          null,
          summary({
            state: 'review',
            providerType,
            pullRequestUrl: PR_URL,
            rebaseOutcome: 'skipped',
            rebaseSkippedReason: 'fell-behind',
            ...overrides,
          }),
          null,
        );
      }

      it('warns that the pull request is ready but behind', () => {
        // Act
        const callout = fellBehind();

        // Assert
        expect(callout.tone).toBe('warning');
        expect(callout.title).toBe('PR ready, but behind');
        expect(callout.lines).toEqual([
          'Foundry used all its rebase rounds and the pull request fell behind the default branch again.',
          'Rebase it on GitHub before merging. Foundry addresses review comments in a revision run.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
      });

      it('names a merge request on GitLab', () => {
        // Act
        const callout = fellBehind({}, 'gitlab');

        // Assert
        expect(callout.title).toBe('MR ready, but behind');
        expect(callout.lines[1]).toBe(
          'Rebase it on GitLab before merging. Foundry addresses review comments in a revision run.',
        );
      });

      it('keeps the review skipped callout ahead of falling behind', () => {
        // Act
        const callout = fellBehind({ reviewOutcome: 'skipped' });

        // Assert
        expect(callout.title).toBe('Review skipped');
      });

      it('keeps the merge skipped callout ahead of falling behind', () => {
        // Act
        const callout = fellBehind({ mergeOutcome: 'skipped' });

        // Assert
        expect(callout.title).toBe('Merge skipped');
      });

      it('keeps the checks failing callout ahead of falling behind', () => {
        // Act
        const callout = fellBehind({ checksOutcome: 'still_failing' });

        // Assert
        expect(callout.tone).toBe('error');
      });

      it('shows a review whose rebase was skipped for another reason as ready for review', () => {
        // Act
        const callout = fellBehind({ rebaseSkippedReason: 'provider-error' });

        // Assert
        expect(callout.title).toBe('PR ready for review');
      });
    });
  });

  describe('marking the pull request ready (ADR 0120)', () => {
    const PR_URL = 'https://github.com/acme/api/pull/7';
    const PR_LINK = { label: 'View PR', href: PR_URL, ariaLabel: 'View pull request for issue #42' };

    function unmarkedReview(overrides: Partial<IssueSummary> = {}, providerType = 'github') {
      return buildCallout(
        detail('review'),
        null,
        summary({ state: 'review', providerType, pullRequestUrl: PR_URL, pullRequestMarkedReady: false, ...overrides }),
        null,
      );
    }

    it('shows a review whose pull request Foundry marked ready as ready for review', () => {
      // Act
      const callout = unmarkedReview({ pullRequestMarkedReady: true });

      // Assert
      expect(callout.tone).toBe('success');
      expect(callout.title).toBe('PR ready for review');
    });

    it('warns that a review whose pull request was never marked ready is still a draft', () => {
      // Act
      const callout = unmarkedReview();

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('PR still a draft');
      expect(callout.lines).toEqual(['Foundry could not mark it ready. Mark it ready on GitHub.']);
      expect(callout.links).toEqual([PR_LINK]);
    });

    it('names a merge request still a draft on GitLab', () => {
      // Act
      const callout = unmarkedReview({}, 'gitlab');

      // Assert
      expect(callout.title).toBe('MR still a draft');
      expect(callout.lines).toEqual(['Foundry could not mark it ready. Mark it ready on GitLab.']);
    });

    it('reads the mark from the detail when the board summary has not landed', () => {
      // Act
      const callout = buildCallout(
        detail('review', {}, { pullRequestMarkedReady: false }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('PR still a draft');
    });

    it.each([
      [{ checksOutcome: 'still_failing' }, 'Checks failing'],
      [{ checksOutcome: 'infrastructure_failed' }, "CI couldn't run"],
      [{ reviewOutcome: 'skipped' }, 'Review skipped'],
      [{ mergeOutcome: 'skipped' }, 'Merge skipped'],
    ] as [Partial<IssueSummary>, string][])('keeps %o ahead of a draft pull request', (overrides, title) => {
      // Act
      const callout = unmarkedReview(overrides);

      // Assert
      expect(callout.title).toBe(title);
    });

    it('keeps a draft pull request ahead of falling behind, whose title says ready', () => {
      // Act
      const callout = unmarkedReview({ rebaseOutcome: 'skipped', rebaseSkippedReason: 'fell-behind' });

      // Assert
      expect(callout.title).toBe('PR still a draft');
    });

    it('shows Foundry marking the pull request ready while mark_ready_pending', () => {
      // Act
      const callout = buildCallout(
        detail('mark_ready_pending'),
        null,
        summary({ state: 'mark_ready_pending', pullRequestUrl: PR_URL }),
        null,
      );

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Marking ready');
      expect(callout.lines).toEqual(['Marking the pull request ready.']);
      expect(callout.links).toEqual([PR_LINK]);
      expect(callout.actions).toEqual([]);
      expect(`${callout.title} ${callout.lines.join(' ')}`).not.toContain('ready for review');
    });

    it('names a merge request while marking it ready on GitLab', () => {
      // Act
      const callout = buildCallout(
        detail('mark_ready_pending'),
        null,
        summary({ state: 'mark_ready_pending', providerType: 'gitlab' }),
        null,
      );

      // Assert
      expect(callout.lines).toEqual(['Marking the merge request ready.']);
    });
  });

  describe('catch-up queue (ADR 0111)', () => {
    const PR_URL = 'https://github.com/acme/api/pull/7';
    const PR_LINK = { label: 'View PR', href: PR_URL, ariaLabel: 'View pull request for issue #42' };

    function catchUp(
      state: IssueDetail['state'],
      details: Partial<IssueStateDetails>,
      providerType = 'github',
      pullRequestUrl: string | null = PR_URL,
    ) {
      return buildCallout(detail(state, details), null, summary({ state, providerType, pullRequestUrl }), null);
    }

    describe('rebase_pending', () => {
      it('explains a catch-up rebase with its round, linking the pull request', () => {
        // Act
        const callout = catchUp('rebase_pending', {
          rebasePendingReason: 'catch_up',
          catchUpRound: 1,
          catchUpRoundLimit: 3,
        });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.title).toBe('Catching up (round 1 of 3)');
        expect(callout.lines).toEqual([
          'The pull request fell behind the default branch, so GitHub refused the merge.',
          'Foundry is rebasing it onto the default branch; checks run again before it merges.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
        expect(callout.chip).toBeNull();
        expect(callout.rows).toEqual([]);
      });

      it('titles a catch-up rebase without a round as catching up', () => {
        // Act
        const callout = catchUp('rebase_pending', { rebasePendingReason: 'catch_up', catchUpRound: null });

        // Assert
        expect(callout.title).toBe('Catching up');
      });

      for (const [name, reason] of [
        ['after_run', 'after_run'],
        ['null', null],
        ['an unknown value', 'from_the_future'],
      ] as const) {
        it(`keeps today's rebasing copy when the reason is ${name}`, () => {
          // Act
          const callout = catchUp('rebase_pending', {
            rebasePendingReason: reason as IssueStateDetails['rebasePendingReason'],
          });

          // Assert
          expect(callout.tone).toBe('working');
          expect(callout.title).toBe('Rebasing');
          expect(callout.lines).toEqual(['Foundry is rebasing the branch onto the default branch.']);
          expect(callout.links).toEqual([]);
        });
      }
    });

    describe('checks_pending', () => {
      it('explains checks on the rebased commits of a catch-up, linking the pull request', () => {
        // Act
        const callout = catchUp('checks_pending', {
          checksPendingReason: 'catch_up',
          catchUpRound: 2,
          catchUpRoundLimit: 3,
        });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.title).toBe('Catching up (round 2 of 3)');
        expect(callout.lines).toEqual([
          'Foundry rebased the pull request onto the default branch after it fell behind.',
          'Waiting for CI checks on the rebased commits before merging.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
      });

      it('explains a catch-up on GitLab in merge-request terms', () => {
        // Act
        const callout = catchUp('checks_pending', { checksPendingReason: 'catch_up', catchUpRound: 1 }, 'gitlab', null);

        // Assert
        expect(callout.title).toBe('Catching up (round 1)');
        expect(callout.lines[0]).toBe('Foundry rebased the merge request onto the default branch after it fell behind.');
        expect(callout.links).toEqual([]);
      });
    });

    describe('merge_pending', () => {
      it('explains a pull request next in the catch-up queue', () => {
        // Act
        const callout = catchUp('merge_pending', { mergeWait: { position: 1, waitingForIssueNumber: null } });

        // Assert
        expect(callout.tone).toBe('neutral');
        expect(callout.title).toBe('Waiting to catch up');
        expect(callout.lines).toEqual([
          'Checks passed, but the pull request fell behind the default branch, so GitHub refused the merge.',
          'Next to catch up.',
          'Foundry rebases one pull request at a time in this repository and reruns its checks before merging.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
        expect(callout.rows).toEqual([]);
      });

      it('names a later place in the catch-up queue', () => {
        // Act
        const callout = catchUp('merge_pending', { mergeWait: { position: 3, waitingForIssueNumber: null } });

        // Assert
        expect(callout.lines[1]).toBe('#3 in the catch-up queue.');
      });

      it('names the up-to-date issue the queue head waits for', () => {
        // Act
        const callout = catchUp('merge_pending', { mergeWait: { position: 1, waitingForIssueNumber: 57 } });

        // Assert
        expect(callout.lines).toEqual([
          'Checks passed, but the pull request fell behind the default branch, so GitHub refused the merge.',
          'Next to catch up.',
          'It waits for #57, whose pull request is already up to date, to finish its checks and merge first.',
          'Foundry rebases one pull request at a time in this repository and reruns its checks before merging.',
        ]);
      });

      it('shows the rounds a waiting pull request has used', () => {
        // Act
        const callout = catchUp('merge_pending', {
          mergeWait: { position: 2, waitingForIssueNumber: null },
          catchUpRound: 1,
          catchUpRoundLimit: 3,
        });

        // Assert
        expect(callout.rows).toEqual([
          { key: 'Catch-up rounds', value: '1 of 3', href: null, ariaLabel: null, mono: false },
        ]);
      });

      it('shows no rounds for a waiting pull request with no round', () => {
        // Act
        const callout = catchUp('merge_pending', {
          mergeWait: { position: 2, waitingForIssueNumber: null },
          catchUpRound: null,
          catchUpRoundLimit: 3,
        });

        // Assert
        expect(callout.rows).toEqual([]);
      });

      it('explains a merge after a catch-up round', () => {
        // Act
        const callout = catchUp('merge_pending', { mergeWait: null, catchUpRound: 1, catchUpRoundLimit: 3 });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.title).toBe('Merging');
        expect(callout.lines).toEqual([
          'Checks passed after catch-up round 1 of 3. Foundry is merging the pull request on GitHub.',
        ]);
        expect(callout.links).toEqual([PR_LINK]);
      });

      it('names the round alone when the limit is missing', () => {
        // Act
        const callout = catchUp('merge_pending', { catchUpRound: 1, catchUpRoundLimit: null });

        // Assert
        expect(callout.lines).toEqual([
          'Checks passed after catch-up round 1. Foundry is merging the pull request on GitHub.',
        ]);
      });

      it("keeps today's merging copy with no wait and no round", () => {
        // Act
        const callout = catchUp('merge_pending', { mergeWait: null, catchUpRound: null });

        // Assert
        expect(callout.tone).toBe('working');
        expect(callout.title).toBe('Merging');
        expect(callout.lines).toEqual(['Checks passed. Foundry is merging the pull request on GitHub.']);
        expect(callout.links).toEqual([]);
      });
    });

    describe('review, merge skipped', () => {
      function skipped(reason: string, rebaseSkippedReason: string | null) {
        return buildCallout(
          detail('review', { mergeOutcome: 'skipped', mergeSkippedReason: reason, rebaseSkippedReason }),
          null,
          summary({
            state: 'review',
            mergeOutcome: 'skipped',
            mergeSkippedReason: reason,
            rebaseSkippedReason,
            pullRequestUrl: PR_URL,
          }),
          null,
        );
      }

      for (const [reason, rebaseSkippedReason, line] of [
        [
          'ci_files',
          null,
          "Checks passed, but the pull request changes CI files, or its full file list couldn't be read. "
            + 'Review it on GitHub and merge it yourself.',
        ],
        [
          'agent_files',
          null,
          'Checks passed, but the pull request changes files that instruct Claude. '
            + 'Review it on GitHub and merge it yourself.',
        ],
        [
          'person_merged_paths',
          null,
          'Checks passed, but the pull request changes a path that only you merge in this repository. '
            + 'Review it on GitHub and merge it yourself.',
        ],
        [
          'fell_behind',
          null,
          'Checks passed, but the pull request kept falling behind the default branch as other merges landed, so '
            + 'Foundry stopped catching it up. Update the branch on GitHub and merge the pull request yourself.',
        ],
        [
          'catch_up_failed',
          'force-push-protected',
          "Checks passed, but the pull request fell behind the default branch and Foundry couldn't rebase it "
            + '(force-push protected). Update the branch on GitHub and merge the pull request yourself.',
        ],
        [
          'catch_up_failed',
          null,
          "Checks passed, but the pull request fell behind the default branch and Foundry couldn't rebase it. "
            + 'Update the branch on GitHub and merge the pull request yourself.',
        ],
        [
          'catch_up_failed',
          'from_the_future',
          "Checks passed, but the pull request fell behind the default branch and Foundry couldn't rebase it "
            + '(from_the_future). Update the branch on GitHub and merge the pull request yourself.',
        ],
      ] as const) {
        it(`explains a skipped merge (${reason}, rebase ${rebaseSkippedReason ?? 'no reason'}) and links the pull request`, () => {
          // Act
          const callout = skipped(reason, rebaseSkippedReason);

          // Assert
          expect(callout.tone).toBe('warning');
          expect(callout.title).toBe('Merge skipped');
          expect(callout.lines).toEqual([line, 'Foundry addresses review comments in a revision run.']);
          expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
        });
      }
    });
  });

  describe('priority', () => {
    it('lets publishing win over a revision in progress and keeps the revision as a row', () => {
      // Act
      const callout = buildCallout(
        detail('revision_in_progress', { revisionTriggerKind: 'review_feedback' }),
        run({ state: 'publishing' }),
        summary({ publishPhase: 'publishing' }),
        null,
      );

      // Assert
      expect(callout.title).toBe('Publishing');
      expect(callout.rows).toEqual([
        { key: 'Revision', value: 'Addressing review', href: null, ariaLabel: null, mono: false },
      ]);
    });

    it('keeps a failure reason the winning callout does not show as a row', () => {
      // Act
      const callout = buildCallout(detail('queued', { failureReason: 'Previous run timed out' }), null, null, null);

      // Assert
      expect(callout.title).toBe('Queued');
      expect(callout.rows).toEqual([
        { key: 'Failure reason', value: 'Previous run timed out', href: null, ariaLabel: null, mono: false },
      ]);
    });

    it('keeps the failing checks of a revision fixing them as the callout list', () => {
      // Act
      const callout = buildCallout(
        detail('revision_in_progress', {
          revisionTriggerKind: 'failed_checks',
          checksOutcome: 'still_failing',
          failingChecks: [{ name: 'build', conclusion: 'failure' }],
        }),
        run(),
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Fixing checks (attempt 1 of 2)');
      expect(callout.list?.heading).toBe('Failing checks');
    });
  });

  describe('appends', () => {
    it.each(['queued', 'triage_queued', 'continuation_queued', 'revision_queued', 'detected'] as const)(
      'tells a %s issue of an ineligible repository that it is not dispatchable',
      (state) => {
        // Act
        const callout = buildCallout(detail(state), null, summary({ state, repositoryEligibilityStatus: 'ineligible' }), null);

        // Assert
        expect(callout.lines.at(-1)).toBe(
          'This repository is not dispatchable right now. Check repository settings to make it eligible.',
        );
      },
    );

    it('does not add the ineligible line outside the queue', () => {
      // Act
      const callout = buildCallout(detail('failed'), null, summary({ repositoryEligibilityStatus: 'ineligible' }), null);

      // Assert
      expect(callout.lines.join(' ')).not.toContain('not dispatchable');
    });

    it('appends a pending automatic retry with its attempt and next time to any callout', () => {
      // Act
      const callout = buildCallout(
        detail('in_progress', {
          transientRetry: { attemptNumber: 2, maxAttempts: 3, isExhausted: false, nextAttemptDueAt: '2026-02-01T12:00:00Z' },
        }),
        run(),
        null,
        null,
      );

      // Assert
      expect(callout.title).toBe('Implementing');
      expect(callout.lines.at(-1)).toMatch(
        new RegExp(`^Attempt 2 of 3\\. Automatic retry pending — next attempt at ${MEDIUM_DATE.source}\\.$`),
      );
    });

    it('says the next automatic retry comes shortly when it has no time', () => {
      // Act
      const callout = buildCallout(
        detail('queued', { transientRetry: { attemptNumber: 1, maxAttempts: 3, isExhausted: false, nextAttemptDueAt: null } }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.lines.at(-1)).toBe('Attempt 1 of 3. Automatic retry pending — next attempt shortly.');
    });

    it.each([
      ['failed', 'Automatic retries exhausted after 3 attempts. Use Retry issue to try again manually.'],
      ['triage_failed', 'Automatic retries exhausted after 3 attempts. Use Retry triage to run it again.'],
      ['unchanged', 'Automatic retries exhausted after 3 attempts.'],
    ] as const)('tells a %s issue what to do once automatic retries are exhausted', (state, line) => {
      // Act
      const callout = buildCallout(
        detail(state, { transientRetry: { attemptNumber: 3, maxAttempts: 3, isExhausted: true, nextAttemptDueAt: null } }),
        null,
        null,
        null,
      );

      // Assert
      expect(callout.lines.at(-1)).toBe(line);
    });
  });
});

describe('buildCallout, reverted files', () => {
  const offers = [
    { path: 'docs/login.png', reason: 'binary', sizeBytes: 162_000, sha256: 'a'.repeat(64), fileUrl: null },
  ];

  function reviewDetail(extra: Partial<IssueDetail>, details: Partial<IssueStateDetails> = {}): IssueDetail {
    return {
      ...detail('review', { checksOutcome: 'passed', verifiedHeadSha: 'head-1', ...details }),
      revertedFileOffers: offers,
      ...extra,
    };
  }

  it('says the pull request waits for the reverted file and offers the action', () => {
    // Act
    const callout = buildCallout(reviewDetail({}), null, summary({ state: 'review', providerType: 'gitlab' }), null);

    // Assert
    expect(callout.title).toBe('MR waits for 1 reverted file');
    expect(callout.tone).toBe('warning');
    expect(callout.actions).toEqual(['allow_reverted_files']);
  });

  it('pluralises for several files', () => {
    // Act
    const callout = buildCallout(
      reviewDetail({ revertedFileOffers: [...offers, { ...offers[0], path: 'b.png' }] }),
      null,
      summary({ state: 'review', providerType: 'github' }),
      null,
    );

    // Assert
    expect(callout.title).toBe('PR waits for 2 reverted files');
  });

  it('keeps a more serious row and still offers the action', () => {
    // Act
    const callout = buildCallout(
      reviewDetail({}, { reviewOutcome: 'skipped', reviewSkippedReason: 'verdict_invalid' }),
      null,
      summary({ state: 'review', reviewOutcome: 'skipped', reviewSkippedReason: 'verdict_invalid' }),
      null,
    );

    // Assert
    expect(callout.title).toBe('Review skipped');
    expect(callout.actions).toContain('allow_reverted_files');
  });

  it('offers nothing without a verified head', () => {
    // Act
    const callout = buildCallout(reviewDetail({}, { verifiedHeadSha: null }), null, null, null);

    // Assert
    expect(callout.actions).not.toContain('allow_reverted_files');
  });

  it('shows a pending restore as working, without the action', () => {
    // Arrange
    const requestedAt = new Date(Date.now() - 12_000).toISOString();

    // Act
    const callout = buildCallout(
      reviewDetail({ revertedFileRestore: { status: 'pending', requestedAt, files: 2 } }),
      null,
      null,
      null,
    );

    // Assert
    expect(callout.title).toBe('Restoring 2 files');
    expect(callout.tone).toBe('working');
    expect(callout.lines.some((l) => /^Started \d+s ago$/.test(l))).toBe(true);
    expect(callout.actions).toEqual([]);
  });

  it('lists each refusal reason with its path and offers the action again', () => {
    // Act
    const callout = buildCallout(
      reviewDetail({
        revertedFileRestore: {
          status: 'refused',
          reasons: [
            { reason: 'path_changed', path: 'docs/login.png' },
            { reason: 'stale_head', path: null },
            { reason: 'something_new', path: null },
          ],
        },
      }),
      null,
      null,
      null,
    );

    // Assert
    expect(callout.title).toBe("Couldn't restore the files");
    expect(callout.tone).toBe('error');
    expect(callout.lines).toEqual([
      'Foundry pushed nothing.',
      'docs/login.png: changed on the branch since it was reverted',
      'the branch moved since you opened this page',
      'Something new',
    ]);
    expect(callout.actions).toEqual(['allow_reverted_files']);
  });

  it('says a failed restore could not reach the provider', () => {
    // Act
    const callout = buildCallout(reviewDetail({ revertedFileRestore: { status: 'failed', reasons: [] } }), null, null, null);

    // Assert
    expect(callout.lines).toEqual(['Foundry pushed nothing.', "Foundry couldn't reach the provider; try again"]);
  });

  it('shows plain ready-for-review without offers', () => {
    // Act
    const callout = buildCallout(reviewDetail({ revertedFileOffers: [] }), null, null, null);

    // Assert
    expect(callout.title).toBe('PR ready for review');
    expect(callout.actions).toEqual([]);
  });
});

describe('buildCallout, checks run by Foundry (ADR 0146)', () => {
  const PR = 'https://github.com/acme/api/pull/7';
  const COMMIT = '4f1c9e2a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e';

  function checksRun(overrides: Partial<ChecksRun> = {}): ChecksRun {
    return {
      commit: COMMIT,
      state: 'finished',
      startedAt: '2026-12-22T09:00:00Z',
      result: 'passed',
      exitCode: null,
      fault: null,
      durationSeconds: 134,
      logTail: null,
      wait: null,
      ...overrides,
    };
  }

  function withRun(
    state: IssueDetail['state'],
    run: ChecksRun | null,
    details: Partial<IssueStateDetails> = {},
  ): PaneCallout {
    return buildCallout(
      { ...detail(state, details), checksRun: run },
      null,
      summary({ state, checksOutcome: details.checksOutcome ?? null, pullRequestUrl: PR }),
      null,
    );
  }

  afterEach(() => {
    vi.useRealTimers();
  });

  describe('checks pending', () => {
    it('shows a queued run as Checks queued with the run it waits for and the commit', () => {
      // Act
      const callout = withRun('checks_pending', checksRun({
        state: 'queued',
        startedAt: null,
        result: null,
        durationSeconds: null,
        wait: { reason: 'checks_run', repositorySlug: 'acme/other-app', issueNumber: 12 },
      }));

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Checks queued');
      expect(callout.lines).toEqual([
        "Foundry runs this repository's checks itself, one run at a time.",
        'Waiting for the checks on other-app #12 to finish.',
      ]);
      expect(callout.rows).toEqual([{ key: 'Commit', value: '4f1c9e2', href: null, ariaLabel: null, mono: true }]);
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
    });

    it.each([
      ['docker', 'Waiting for Docker to be available.'],
      ['worker_image', 'Waiting for the worker image to be ready.'],
      ['provider_host', 'Waiting for the provider host to resume.'],
      ['starting_shortly', 'Starting shortly.'],
    ] as const)('names what a queued run waits for when no run is ahead: %s', (reason, line) => {
      // Act
      const callout = withRun('checks_pending', checksRun({
        state: 'queued',
        result: null,
        wait: { reason, repositorySlug: null, issueNumber: null },
      }));

      // Assert
      expect(callout.lines[1]).toBe(line);
    });

    it('shows a running run with the commit, when it started and the 30-minute limit', () => {
      // Arrange
      vi.useFakeTimers();
      vi.setSystemTime(new Date('2026-12-22T09:03:00Z'));

      // Act
      const callout = withRun('checks_pending', checksRun({ state: 'running', result: null, durationSeconds: null }));

      // Assert
      expect(callout.tone).toBe('working');
      expect(callout.title).toBe('Foundry is running the checks');
      expect(callout.lines).toEqual(['Running .foundry/checks.sh. It stops after 30 minutes.']);
      expect(callout.rows.map((r) => [r.key, r.value, r.mono])).toEqual([
        ['Commit', '4f1c9e2', true],
        ['Started', '3m ago', false],
      ]);
    });

    it('keeps a finished run the checks gate has not routed yet as running', () => {
      // Act
      const callout = withRun('checks_pending', checksRun({ result: 'failed', exitCode: 1 }));

      // Assert
      expect(callout.title).toBe('Foundry is running the checks');
    });

    it('keeps the CI copy for a repository whose provider runs the checks', () => {
      // Act
      const callout = withRun('checks_pending', null);

      // Assert
      expect(callout.title).toBe('Checks running');
      expect(callout.lines).toEqual(['Waiting for CI checks on the pull request.']);
    });
  });

  describe('review', () => {
    const couldNotRun = { checksOutcome: 'infrastructure_failed' } as const;

    it.each([
      ['command_not_found', 'Command not found (exit 127)'],
      ['out_of_memory', 'Out of memory'],
      ['container_failed', "Docker couldn't start the container"],
      ['bundle_failed', "Foundry couldn't bundle the commit"],
      ['setup_failed', "The container couldn't check out the commit"],
      ['daemon_failed', "Docker inside the container didn't start"],
      ['no_result', 'The container exited without a result'],
      ['disk_full', 'Disk full'],
    ])('names the cause of checks that could not run: %s', (fault, reason) => {
      // Act
      const callout = withRun('review', checksRun({ result: 'could_not_run', fault }), couldNotRun);

      // Assert
      expect(callout.rows.find((r) => r.key === 'Reason')?.value).toBe(reason);
    });

    it("shows checks that could not run with the commit, the log and Run checks again", () => {
      // Act
      const callout = withRun(
        'review',
        checksRun({ result: 'could_not_run', fault: 'command_not_found', logTail: 'godot: command not found' }),
        couldNotRun,
      );

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe("Checks couldn't run");
      expect(callout.lines).toEqual([
        "A command the checks need isn't available, so Foundry didn't start a fix run.",
        'Add the missing tool and run the checks again, or review the pull request on GitHub.',
      ]);
      expect(callout.rows.map((r) => [r.key, r.value])).toEqual([
        ['Commit', '4f1c9e2'],
        ['Reason', 'Command not found (exit 127)'],
      ]);
      expect(callout.log).toBe('godot: command not found');
      expect(callout.list).toBeNull();
      expect(callout.actions).toEqual(['run_checks_again']);
      expect(callout.links.map((l) => l.label)).toEqual(['View PR']);
    });

    it('shows a run a person ran again as queued, without the button', () => {
      // Act
      const callout = withRun(
        'review',
        checksRun({ state: 'queued', result: null, wait: { reason: 'starting_shortly', repositorySlug: null, issueNumber: null } }),
        couldNotRun,
      );

      // Assert
      expect(callout.title).toBe('Checks queued');
      expect(callout.actions).toEqual([]);
    });

    it('shows checks still failing after the last fix run with the exit code, duration and log', () => {
      // Act
      const callout = withRun(
        'review',
        checksRun({ result: 'failed', exitCode: 1, logTail: '142 tests, 1 failure' }),
        { checksOutcome: 'still_failing', failingChecks: [{ name: '.foundry/checks.sh', conclusion: 'failure', detailsUrl: null }] },
      );

      // Assert
      expect(callout.tone).toBe('error');
      expect(callout.title).toBe('Checks still failing');
      expect(callout.lines).toEqual(['Foundry stopped fixing checks after 2 attempts. Review the pull request on GitHub.']);
      expect(callout.rows.map((r) => [r.key, r.value])).toEqual([
        ['Commit', '4f1c9e2'],
        ['Reason', 'Exit 1 after 2m 14s'],
      ]);
      expect(callout.log).toBe('142 tests, 1 failure');
      expect(callout.list).toBeNull();
      expect(callout.actions).toEqual(['fix_checks']);
    });

    it('names the 30-minute limit when a failed run has no exit code', () => {
      // Act
      const callout = withRun(
        'review',
        checksRun({ result: 'failed', exitCode: null, durationSeconds: 1800 }),
        { checksOutcome: 'still_failing' },
      );

      // Assert
      expect(callout.rows.find((r) => r.key === 'Reason')?.value).toBe('Stopped at the 30-minute limit after 30m');
    });

    it("shows a commit with no checks script as No checks to run, saying Foundry won't merge", () => {
      // Act
      const callout = withRun('review', checksRun({ result: 'no_checks_script' }), { checksOutcome: 'none_detected' });

      // Assert
      expect(callout.tone).toBe('warning');
      expect(callout.title).toBe('No checks to run');
      expect(callout.lines).toEqual([
        "This repository has no .foundry/checks.sh, so nothing was tested and Foundry won't merge the pull request.",
        'Review it on GitHub.',
      ]);
      expect(callout.rows.map((r) => [r.key, r.value])).toEqual([['Commit', '4f1c9e2']]);
    });

    it('adds a Checks row to a ready pull request whose checks Foundry passed', () => {
      // Act
      const callout = withRun('review', checksRun(), { checksOutcome: 'passed' });

      // Assert
      expect(callout.tone).toBe('success');
      expect(callout.title).toBe('PR ready for review');
      expect(callout.rows.map((r) => [r.key, r.value])).toEqual([
        ['Checks', 'Passed, run by Foundry on 4f1c9e2 in 2m 14s'],
      ]);
    });

    it('keeps the CI copy for a repository whose provider runs the checks', () => {
      // Act
      const callout = withRun('review', null, couldNotRun);

      // Assert
      expect(callout.title).toBe("CI couldn't run");
      expect(callout.log).toBeNull();
      expect(callout.actions).toEqual([]);
    });
  });
});

describe('formatChecksDuration', () => {
  it.each([
    [0, '0s'],
    [48, '48s'],
    [120, '2m'],
    [134, '2m 14s'],
    [3600, '1h'],
    [3720, '1h 2m'],
  ])('reads %d seconds as %s', (seconds, text) => {
    expect(formatChecksDuration(seconds)).toBe(text);
  });
});
