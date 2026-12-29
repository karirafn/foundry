import { formatDate } from '@angular/common';
import { ChecksRun, ChecksRunWait, RevertedFileOffer, RevertedFileRestore, IssueDetail, IssueStateDetails, IssueSummary, QUEUED_TIER_STATES } from '../issues/issue.model';
import { PublishHeldBy, SecretFinding, WorkerRunDetail } from '../workers/worker-run.model';
import {
  IssueState,
  MAX_CHECKS_FIX_ATTEMPTS,
  MAX_REBASE_CONFLICT_ATTEMPTS,
  RETRIAGEABLE_STATES,
  RETRYABLE_STATES,
  WORKING_STATES,
} from '../../shared/utils/issue-state';
import { getFailureCategoryDisplay } from '../../shared/utils/failure-category';
import { providerDisplayName, providerTerminology } from '../../shared/utils/provider.util';
import { formatRebaseSkippedReason } from '../issues/rebase-outcome.format';
import { formatReviewSkippedReason } from '../issues/review-outcome.format';
import { formatElapsed } from '../../shared/utils/agent-activity-format';
import { sentenceCase } from '../../shared/components/lifecycle-rail/lifecycle-steps';

export type CalloutTone = 'neutral' | 'working' | 'warning' | 'error' | 'success';

/** An operator action the pane offers beside the callout. */
export type PaneAction =
  | 'stop_worker'
  | 'retry_issue'
  | 'retry_fresh'
  | 'retry_triage'
  | 'skip_triage'
  | 'retry_publish'
  | 'discard_run'
  | 'confirm_false_positives'
  | 'retriage'
  | 'continue_without_answer'
  | 'retry_post'
  | 'retry_review'
  | 'fix_checks'
  | 'run_checks_again'
  | 'allow_reverted_files';

export interface CalloutChip {
  readonly label: string;
  /** Badge modifier class, e.g. `badge--retrying`. */
  readonly cssClass: string;
  readonly ariaLabel: string | null;
}

/**
 * A provider link, opened in a new tab; the href is raw and the template passes it through
 * `safeHref`. A link with a `route` is an in-app link instead, rendered through `routerLink`.
 */
export interface CalloutLink {
  readonly label: string;
  readonly href: string;
  readonly ariaLabel: string;
  readonly route?: readonly string[] | null;
}

export interface CalloutListItem {
  readonly text: string;
  readonly detail: string | null;
  readonly recommendation: string | null;
  /** A short status shown beside the text, e.g. a failing check's conclusion. */
  readonly badge: string | null;
  readonly link: CalloutLink | null;
}

export interface CalloutList {
  readonly heading: string;
  readonly items: readonly CalloutListItem[];
}

/** A fact from a callout that did not win, or a labelled value of the winning one. */
export interface CalloutRow {
  readonly key: string;
  readonly value: string;
  readonly href: string | null;
  readonly ariaLabel: string | null;
  readonly mono: boolean;
}

export interface PaneCallout {
  readonly tone: CalloutTone;
  readonly title: string;
  readonly chip: CalloutChip | null;
  readonly lines: readonly string[];
  readonly list: CalloutList | null;
  readonly secretFindings: readonly SecretFinding[] | null;
  readonly rows: readonly CalloutRow[];
  /** Guidance shown after the list, findings and rows. */
  readonly notes: readonly string[];
  /** The end of a checks run's output, already redacted by the server; shown as a scrollable block. */
  readonly log: string | null;
  readonly links: readonly CalloutLink[];
  /** The callout's main next step as a link, shown before the action buttons; null when an action leads. */
  readonly primaryLink: CalloutLink | null;
  readonly actions: readonly PaneAction[];
}

const INELIGIBLE_LINE =
  'This repository is not dispatchable right now. Check repository settings to make it eligible.';

const CANCEL_NOTE = 'The run finished before the cancel took effect.';

const REBLOCK_LINE = 'Earlier findings on this run were confirmed as false positives. These findings are new.';

/** The count of secret findings as copy reads it: `1 possible secret`, `3 possible secrets`. */
export function possibleSecrets(count: number): string {
  if (count === 0) {
    return 'possible secrets';
  }
  return count === 1 ? '1 possible secret' : `${count} possible secrets`;
}

// Callouts of issues waiting for dispatch: they gain the ineligible-repository line.
const DISPATCH_WAITING_STATES: ReadonlySet<IssueState> = new Set<IssueState>([...QUEUED_TIER_STATES, 'detected']);

const FAILURE_STATES: ReadonlySet<IssueState> = new Set<IssueState>(['failed', 'continuable_failed', 'revision_failed']);

// Run states while a worker can still be stopped; an unloaded run counts, as before.
const STOPPABLE_RUN_STATES: ReadonlySet<string> = new Set<string>(['starting', 'running']);

function medium(value: string): string {
  return formatDate(value, 'medium', 'en-US');
}

/** Everything one callout derives from; built once per call. */
class CalloutSource {
  readonly state: IssueState;
  readonly details: IssueStateDetails | null;
  readonly providerType: string;
  readonly providerName: string;
  readonly pullRequest: string;
  readonly prAbbrev: string;
  readonly pullRequestUrl: string | null;
  readonly publishPhase: 'publishing' | 'retrying' | 'held' | null;

  constructor(
    readonly detail: IssueDetail,
    readonly run: WorkerRunDetail | null,
    readonly summary: IssueSummary | null,
    readonly queuePosition: number | null,
  ) {
    this.state = detail.state;
    this.details = detail.stateDetails;
    this.providerType = summary?.providerType ?? detail.summary.providerType ?? '';
    this.providerName = providerDisplayName(this.providerType) || 'the provider';
    const terms = providerTerminology(this.providerType);
    this.pullRequest = terms.pullRequest.toLowerCase();
    this.prAbbrev = terms.prAbbrev;
    this.pullRequestUrl = summary?.pullRequestUrl ?? detail.summary.pullRequestUrl ?? run?.publish?.pullRequestUrl ?? null;
    this.publishPhase = this._publishPhase();
  }

  get runIsHeld(): boolean {
    return this.run?.state === 'publish_failed' && this.run.publishRetry?.heldBy != null;
  }

  get branchText(): string {
    return this.details?.branchName ?? 'the issue branch';
  }

  get checksStillFailing(): boolean {
    return (this.summary?.checksOutcome ?? this.details?.checksOutcome) === 'still_failing';
  }

  get checksInfrastructureFailed(): boolean {
    return (this.summary?.checksOutcome ?? this.details?.checksOutcome) === 'infrastructure_failed';
  }

  get reviewSkipped(): boolean {
    return (this.summary?.reviewOutcome ?? this.details?.reviewOutcome) === 'skipped';
  }

  get reviewSkippedReason(): string | null {
    return this.summary?.reviewSkippedReason ?? this.details?.reviewSkippedReason ?? null;
  }

  get mergeSkipped(): boolean {
    return (this.summary?.mergeOutcome ?? this.details?.mergeOutcome) === 'skipped';
  }

  get mergeSkippedReason(): string | null {
    return this.summary?.mergeSkippedReason ?? this.details?.mergeSkippedReason ?? null;
  }

  get rebaseSkippedReason(): string | null {
    return this.summary?.rebaseSkippedReason ?? this.details?.rebaseSkippedReason ?? null;
  }

  // Foundry failed open to review without marking the pull request ready (ADR 0120). An absent field (an older
  // server) reads as marked, so it keeps the earlier copy.
  get pullRequestStillDraft(): boolean {
    return (this.summary?.pullRequestMarkedReady ?? this.detail.summary.pullRequestMarkedReady) === false;
  }

  get rebaseFellBehind(): boolean {
    return (this.summary?.rebaseOutcome ?? this.details?.rebaseOutcome) === 'skipped'
      && this.rebaseSkippedReason === 'fell-behind';
  }

  get checksRun(): ChecksRun | null {
    return this.detail.checksRun ?? null;
  }

  /** The finished checks run's result, or null while it waits, runs, or Foundry does not run the checks. */
  get checksRunResult(): ChecksRun['result'] {
    return this.checksRun?.state === 'finished' ? this.checksRun.result : null;
  }

  get revertedFileOffers(): readonly RevertedFileOffer[] {
    return this.detail.revertedFileOffers ?? [];
  }

  prLink(): CalloutLink | null {
    if (this.pullRequestUrl === null) {
      return null;
    }
    return {
      label: `View ${this.prAbbrev}`,
      href: this.pullRequestUrl,
      ariaLabel: `View ${this.pullRequest} for issue #${this.detail.issueNumber}`,
    };
  }

  // The summary and the run can briefly disagree while a hold starts, so a retry the run reports held is held.
  private _publishPhase(): 'publishing' | 'retrying' | 'held' | null {
    if (!WORKING_STATES.has(this.state)) {
      return null;
    }
    const held = this.runIsHeld;
    const phase = this.summary?.publishPhase ?? this.detail.summary.publishPhase ?? null;
    if (phase !== null) {
      return phase === 'retrying' && held ? 'held' : phase;
    }
    switch (this.run?.state) {
      case 'publishing':
        return 'publishing';
      case 'publish_failed':
        return held ? 'held' : 'retrying';
      default:
        return null;
    }
  }
}

/** A callout under construction: the winning row fills it, then the appends and leftovers run. */
interface Draft {
  tone: CalloutTone;
  title: string;
  chip: CalloutChip | null;
  lines: string[];
  list: CalloutList | null;
  secretFindings: readonly SecretFinding[] | null;
  rows: CalloutRow[];
  notes: string[];
  log: string | null;
  links: CalloutLink[];
  actions: PaneAction[];
  /** Facts the winning row already shows, so the leftovers do not repeat them. */
  shows: Set<'failure_reason' | 'run_failure' | 'failing_checks' | 'revision'>;
}

function draft(tone: CalloutTone, title: string, lines: string[] = []): Draft {
  return {
    tone,
    title,
    chip: null,
    lines,
    list: null,
    secretFindings: null,
    rows: [],
    notes: [],
    log: null,
    links: [],
    actions: [],
    shows: new Set(),
  };
}

function row(key: string, value: string, extra: Partial<Pick<CalloutRow, 'href' | 'ariaLabel' | 'mono'>> = {}): CalloutRow {
  return { key, value, href: extra.href ?? null, ariaLabel: extra.ariaLabel ?? null, mono: extra.mono ?? false };
}

function item(text: string, extra: Partial<Omit<CalloutListItem, 'text'>> = {}): CalloutListItem {
  return {
    text,
    detail: extra.detail ?? null,
    recommendation: extra.recommendation ?? null,
    badge: extra.badge ?? null,
    link: extra.link ?? null,
  };
}

function failingChecksList(src: CalloutSource): CalloutList | null {
  const checks = src.details?.failingChecks ?? [];
  if (!(src.checksStillFailing || src.checksInfrastructureFailed) || checks.length === 0) {
    return null;
  }
  return {
    heading: src.checksInfrastructureFailed ? "Checks that couldn't run" : 'Failing checks',
    items: checks.map((check) =>
      item(check.name, {
        badge: check.conclusion,
        link: check.detailsUrl
          ? { label: 'View details', href: check.detailsUrl, ariaLabel: `View details for failing check ${check.name}` }
          : null,
      })),
  };
}

function runFailureChip(run: WorkerRunDetail | null): CalloutChip | null {
  const category = run?.failureCategory;
  if (!category) {
    return null;
  }
  const display = getFailureCategoryDisplay(category);
  const label = display?.label ?? category.toUpperCase().replace(/_/g, ' ');
  return { label, cssClass: display?.cssClass ?? 'badge--failed', ariaLabel: `Failure category: ${label}` };
}

/** The failure chip, summary, reason and failing checks of a failed run. */
function withFailureBody(d: Draft, src: CalloutSource): Draft {
  d.chip = runFailureChip(src.run);
  if (src.run?.failureSummary) {
    d.lines.push(src.run.failureSummary);
  }
  if (src.details?.failureReason) {
    d.lines.push(src.details.failureReason);
  }
  d.list = failingChecksList(src);
  d.shows.add('run_failure').add('failure_reason').add('failing_checks');
  return d;
}

function revisionTitle(src: CalloutSource): string {
  const s = src.details;
  switch (s?.revisionTriggerKind) {
    case 'failed_checks':
      return `Fixing checks (attempt ${s.checksFixAttempts ?? 1} of ${MAX_CHECKS_FIX_ATTEMPTS})`;
    case 'input_provided':
      return 'Resuming after input';
    case 'rebase_conflict':
      return `Resolving conflicts (attempt ${s.rebaseConflictAttempts ?? 1} of ${MAX_REBASE_CONFLICT_ATTEMPTS})`;
    case 'review_feedback':
      return 'Addressing review';
    case 'review_findings':
      return 'Fixing review findings';
    default:
      return 'Revision';
  }
}

function revisionMessage(src: CalloutSource): string {
  const running = src.state === 'revision_in_progress';
  switch (src.details?.revisionTriggerKind) {
    case 'failed_checks':
      return running ? 'Fixing checks — a worker is running.' : 'Fix run queued — checks failed on the PR.';
    case 'input_provided':
      return running
        ? 'A worker is applying the answers to the open questions.'
        : 'Queued to apply the answers to the open questions.';
    case 'rebase_conflict':
      return running
        ? 'Resolving conflicts with the default branch — a worker is running.'
        : 'Conflict-resolution run queued — the rebase onto the default branch conflicted.';
    case 'review_feedback':
      return running ? 'A worker is addressing reviewer feedback.' : 'Queued to address reviewer feedback.';
    case 'review_findings':
      return running
        ? "A worker is fixing what Foundry's review found."
        : "Queued to fix what Foundry's review found.";
    default:
      return running ? `A worker is revising the ${src.pullRequest}.` : `Queued to revise the ${src.pullRequest}.`;
  }
}

function revisionFailedTitle(src: CalloutSource): string {
  switch (src.details?.revisionTriggerKind) {
    case 'failed_checks':
      return 'Checks fix failed';
    case 'rebase_conflict':
      return 'Conflict resolution failed';
    case 'input_provided':
      return 'Resume failed';
    case 'review_findings':
      return 'Findings fix failed';
    default:
      return 'Revision failed';
  }
}

/** The issue's place in the dispatch queue, as zero or one line. */
function positionLine(src: CalloutSource): string[] {
  const position = src.queuePosition;
  if (position === null) {
    return [];
  }
  return [position === 1 ? 'Next up.' : `#${position} in the dispatch queue.`];
}

function blockerNumbers(src: CalloutSource): string {
  return (src.details?.blockedBy ?? []).map((b) => `#${b.issueNumber}`).join(', ');
}

function waitingOnBlockers(src: CalloutSource, then: string): string {
  const numbers = blockerNumbers(src);
  return numbers ? `Waiting on ${numbers}. ${then}` : `Waiting on its blockers. ${then}`;
}

// The questions, the post status and the reminder are in the Clarifications section (#757); the callout
// keeps its headline and the link to the posted question.
function awaitingInputCallout(src: CalloutSource): Draft {
  const awaiting = src.details?.awaitingInput ?? null;
  const d = awaiting?.resumeTarget === 'retriage'
    ? draft('warning', 'Triage needs more detail', [
      'The questions are posted on the issue; once a reply settles, Foundry triages again.',
    ])
    : draft('warning', 'Needs answers', [
      'Answer the questions on the issue. Once a reply settles, Foundry resumes the work.',
    ]);
  return d;
}

function publishBlockedCallout(src: CalloutSource): Draft {
  const findings = src.run?.secretFindings ?? [];
  const d = draft('error', 'Push blocked', [
    `The diff gate found ${possibleSecrets(findings.length)} in the run's changes, so nothing was pushed to ${src.branchText}.`,
  ]);
  if (src.run?.falsePositivesConfirmedAt) {
    d.lines.push(REBLOCK_LINE);
  }
  d.secretFindings = findings.length > 0 ? findings : null;
  d.notes.push(
    'Foundry publishes this run only if you confirm that every finding is a false positive. If any finding is a '
      + 'real credential, discard the run and rotate the credential: the worker had it in its workspace. Then retry '
      + 'the issue to start a new worker from the branch.'
      + (src.run?.discardsAt
        ? ` If no one acts, the run is discarded automatically on ${medium(src.run.discardsAt)}.`
        : ''),
  );
  return d;
}

function publishFailedCallout(src: CalloutSource): Draft {
  const retry = src.run?.publishRetry ?? null;
  const d = draft('error', 'Publish failed', [
    retry ? `Publishing failed after ${retry.maxAttempts} attempts: ${retry.reason}.` : 'Publishing failed.',
    'Fix the cause, then use Retry publish.',
  ]);
  if (src.run?.discardsAt) {
    d.lines.push(`Unpublished work is discarded on ${medium(src.run.discardsAt)}.`);
  }
  return d;
}

function branchDivergedCallout(src: CalloutSource): Draft {
  const s = src.details;
  const forcePushProtected = s?.divergenceReason === 'force-push-protected';
  const d = draft('warning', 'Branch diverged', [
    forcePushProtected
      ? `The worker rebased the issue branch onto the default branch, but ${src.providerName} protects the issue `
        + "branch from force pushes. Foundry pushed the run's work to a separate branch instead."
      : "Someone pushed to the issue branch while the worker ran, and the run's work could not join it. Foundry "
        + "pushed the run's work to a separate branch instead.",
  ]);
  const branch = s?.branchName ?? '';
  const sideBranch = s?.sideBranchName ?? '';
  d.rows.push(
    row('Issue branch', branch, {
      href: s?.branchUrl ?? null,
      ariaLabel: `View branch ${branch} on ${src.providerName}`,
      mono: true,
    }),
    row("Run's work", sideBranch, {
      href: s?.sideBranchUrl ?? null,
      ariaLabel: `View the run's branch ${sideBranch} on ${src.providerName}`,
      mono: true,
    }),
  );
  d.notes.push(
    forcePushProtected
      ? `Replace the issue branch with the run's branch on ${src.providerName}, allowing a force push for it. `
        + 'Foundry continues automatically once the issue branch holds the run\'s work, or use Retry issue.'
      : `Merge the run's branch into the issue branch on ${src.providerName}. Foundry continues automatically once `
        + 'the merge lands, or use Retry issue.',
  );
  return d;
}

function publishRetryingCallout(src: CalloutSource): Draft {
  const retry = src.run?.publishRetry ?? null;
  if (retry === null) {
    const d = draft('warning', 'Retrying publish', ['Publishing failed. Next attempt shortly.']);
    d.chip = { label: 'Publish retry', cssClass: 'badge--retrying', ariaLabel: null };
    return d;
  }
  const d = draft('warning', 'Retrying publish', [
    `Publishing failed: ${retry.reason}. `
      + (retry.nextAttemptAt ? `Next attempt at ${medium(retry.nextAttemptAt)}.` : 'Next attempt shortly.'),
  ]);
  d.chip = {
    label: `Publish attempt ${retry.attemptNumber} of ${retry.maxAttempts}`,
    cssClass: 'badge--retrying',
    ariaLabel: null,
  };
  return d;
}

const HELD_LINES: Readonly<Record<PublishHeldBy, string>> = {
  host_paused: 'The provider host is paused. Publishing resumes on its own once a probe reaches it.',
  token_unusable: 'The account token for this repository is not usable. Publishing resumes on its own once the token '
    + 'works again; replace it on the account page.',
  write_access_refused: "The provider refused the account token's access to this repository. Publishing resumes once "
    + 'its write access is confirmed again.',
  write_access_denied: 'The account token cannot write to this repository. Publishing resumes once its write access is '
    + 'granted.',
};

function routeLink(label: string, route: readonly string[]): CalloutLink {
  return { label, href: route.join('/'), ariaLabel: label, route };
}

function heldLink(heldBy: PublishHeldBy, repositoryId: string): CalloutLink {
  switch (heldBy) {
    case 'host_paused':
      return routeLink('Open provider hosts', ['/settings/provider-hosts']);
    case 'token_unusable':
      return routeLink('Open accounts', ['/settings/accounts']);
    case 'write_access_refused':
    case 'write_access_denied':
      return routeLink('Open repository', ['/settings/repositories', repositoryId]);
  }
}

// A held publish spends no attempt, so it shows the cause and how it ends rather than an attempt chip.
function publishHeldCallout(src: CalloutSource): Draft {
  const heldBy = src.run?.publishRetry?.heldBy ?? null;
  const d = draft('warning', 'Waiting to publish', [
    heldBy !== null ? HELD_LINES[heldBy] : 'Publishing resumes on its own once the repository can publish again.',
  ]);
  if (src.run?.discardsAt) {
    d.lines.push(`Unpublished work is discarded on ${medium(src.run.discardsAt)}.`);
  }
  if (heldBy !== null) {
    d.links.push(heldLink(heldBy, src.detail.summary.repositoryId));
  }
  return d;
}

/** "round N of M", "round N" when the limit is missing, or null when no catch-up round is set. */
function catchUpRoundText(src: CalloutSource): string | null {
  const round = src.details?.catchUpRound ?? null;
  if (round === null) {
    return null;
  }
  const limit = src.details?.catchUpRoundLimit ?? null;
  return limit === null ? `round ${round}` : `round ${round} of ${limit}`;
}

// A rebase_pending pass with every round spent only reads whether the branch fell behind (ADR 0128).
function beforeReadyCheckOnly(src: CalloutSource): boolean {
  const spent = src.details?.beforeReadyRounds ?? null;
  const limit = src.details?.beforeReadyRoundLimit ?? null;
  return src.state === 'rebase_pending' && spent !== null && limit !== null && spent >= limit;
}

// BeforeReadyRounds counts rounds already spent: a rebase_pending pass is on the next round, and a checks_pending
// pass follows a Rebased that already counted. Null for the check-only pass or when unset.
function beforeReadyRoundText(src: CalloutSource): string | null {
  const spent = src.details?.beforeReadyRounds ?? null;
  if (spent === null || beforeReadyCheckOnly(src)) {
    return null;
  }
  const limit = src.details?.beforeReadyRoundLimit ?? null;
  const round = src.state === 'rebase_pending' ? spent + 1 : spent;
  return limit === null ? `round ${round}` : `round ${round} of ${limit}`;
}

function withRoundText(title: string, roundText: string | null): string {
  return roundText === null ? title : `${title} (${roundText})`;
}

function beforeReadyRebaseCallout(src: CalloutSource): Draft {
  const pr = src.pullRequest;
  if (beforeReadyCheckOnly(src)) {
    return withPrLink(src, draft('working', 'Checking the branch is up to date', [
      `Foundry used all its rebase rounds, so it only checks whether the ${pr} fell behind before marking it ready.`,
    ]));
  }
  return withPrLink(src, draft('working', withRoundText('Rebasing before review', beforeReadyRoundText(src)), [
    `Checks and review passed. Foundry is bringing the ${pr} up to date with the default branch before marking it ready.`,
    'If it rebases, checks run again before it reaches you.',
  ]));
}

function catchUpTitle(src: CalloutSource): string {
  const text = catchUpRoundText(src);
  return text === null ? 'Catching up' : `Catching up (${text})`;
}

function withPrLink(src: CalloutSource, d: Draft): Draft {
  const link = src.prLink();
  if (link !== null) {
    d.links.push(link);
  }
  return d;
}

function rebasePendingCallout(src: CalloutSource): Draft {
  // catch_up and before_ready carry their own copy; after_run, a missing field and a reason a newer backend adds
  // keep the default, which has no link.
  if (src.details?.rebasePendingReason === 'before_ready') {
    return beforeReadyRebaseCallout(src);
  }
  if (src.details?.rebasePendingReason !== 'catch_up') {
    return draft('working', 'Rebasing', ['Foundry is rebasing the branch onto the default branch.']);
  }
  return withPrLink(src, draft('working', catchUpTitle(src), [
    `The ${src.pullRequest} fell behind the default branch, so ${src.providerName} refused the merge.`,
    'Foundry is rebasing it onto the default branch; checks run again before it merges.',
  ]));
}

function mergePendingCallout(src: CalloutSource): Draft {
  const pr = src.pullRequest;
  const wait = src.details?.mergeWait ?? null;
  if (wait !== null) {
    const awaited = wait.waitingForIssueNumber;
    const d = draft('neutral', 'Waiting to catch up', [
      `Checks passed, but the ${pr} fell behind the default branch, so ${src.providerName} refused the merge.`,
      wait.position === 1 ? 'Next to catch up.' : `#${wait.position} in the catch-up queue.`,
      ...(awaited === null
        ? []
        : [`It waits for #${awaited}, whose ${pr} is already up to date, to finish its checks and merge first.`]),
      `Foundry rebases one ${pr} at a time in this repository and reruns its checks before merging.`,
    ]);
    const round = src.details?.catchUpRound ?? null;
    const limit = src.details?.catchUpRoundLimit ?? null;
    if (round !== null && limit !== null) {
      d.rows.push(row('Catch-up rounds', `${round} of ${limit}`));
    }
    return withPrLink(src, d);
  }
  const roundText = catchUpRoundText(src);
  if (roundText !== null) {
    return withPrLink(src, draft('working', 'Merging', [
      `Checks passed after catch-up ${roundText}. Foundry is merging the ${pr} on ${src.providerName}.`,
    ]));
  }
  return draft('working', 'Merging', [`Checks passed. Foundry is merging the ${pr} on ${src.providerName}.`]);
}

// The Checks Script's path and time limit (ADR 0146), as the server's ChecksScript.Path and ChecksRunExecution read them.
const CHECKS_SCRIPT_PATH = '.foundry/checks.sh';
const CHECKS_TIME_LIMIT_MINUTES = 30;

const SHORT_SHA_LENGTH = 7;

/** The fault of a checks run that couldn't run, as the Reason row reads it. */
const CHECKS_FAULT_TEXT: Readonly<Record<string, string>> = {
  command_not_found: 'Command not found (exit 127)',
  out_of_memory: 'Out of memory',
  container_failed: "Docker couldn't start the container",
  bundle_failed: "Foundry couldn't bundle the commit",
  setup_failed: "The container couldn't check out the commit",
  daemon_failed: "Docker inside the container didn't start",
  no_result: 'The container exited without a result',
};

function shortSha(commit: string): string {
  return commit.slice(0, SHORT_SHA_LENGTH);
}

/** A checks run's duration as the callout reads it: `48s`, `2m 14s`, `1h 2m`. */
export function formatChecksDuration(totalSeconds: number): string {
  const seconds = Math.max(0, Math.round(totalSeconds));
  if (seconds < 60) {
    return `${seconds}s`;
  }
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) {
    const rest = seconds % 60;
    return rest === 0 ? `${minutes}m` : `${minutes}m ${rest}s`;
  }
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest === 0 ? `${hours}h` : `${hours}h ${rest}m`;
}

function commitRow(run: ChecksRun): CalloutRow {
  return row('Commit', shortSha(run.commit), { mono: true });
}

function checksWaitLine(wait: ChecksRunWait | null): string {
  switch (wait?.reason) {
    case 'docker':
      return 'Waiting for Docker to be available.';
    case 'worker_image':
      return 'Waiting for the worker image to be ready.';
    case 'provider_host':
      return 'Waiting for the provider host to resume.';
    case 'checks_run': {
      const slug = wait.repositorySlug;
      const name = slug === null ? 'another repository' : slug.slice(slug.lastIndexOf('/') + 1);
      return wait.issueNumber === null
        ? `Waiting for the checks on ${name} to finish.`
        : `Waiting for the checks on ${name} #${wait.issueNumber} to finish.`;
    }
    default:
      return 'Starting shortly.';
  }
}

/** A queued or running checks run; a finished one the checks gate hasn't routed yet still reads as running. */
function checksRunInFlightCallout(run: ChecksRun): Draft {
  let d: Draft;
  if (run.state === 'queued') {
    d = draft('working', 'Checks queued', [
      "Foundry runs this repository's checks itself, one run at a time.",
      checksWaitLine(run.wait),
    ]);
    d.rows.push(commitRow(run));
  } else {
    d = draft('working', 'Foundry is running the checks', [
      `Running ${CHECKS_SCRIPT_PATH}. It stops after ${CHECKS_TIME_LIMIT_MINUTES} minutes.`,
    ]);
    d.rows.push(commitRow(run));
    const started = run.startedAt === null ? Number.NaN : Date.parse(run.startedAt);
    if (!Number.isNaN(started)) {
      d.rows.push(row('Started', `${formatElapsed(Math.max(0, Date.now() - started))} ago`));
    }
  }
  return d;
}

function checksPendingCallout(src: CalloutSource): Draft {
  if (src.checksRun !== null) {
    return withPrLink(src, checksRunInFlightCallout(src.checksRun));
  }
  // head_moved, checks_rerun, catch_up and before_ready carry their own copy; after_run, a missing field and a reason
  // a newer backend adds keep the default.
  let d: Draft;
  switch (src.details?.checksPendingReason) {
    case 'head_moved':
      d = draft('working', 'Checks re-running', [
        `The ${src.pullRequest}'s branch changed on ${src.providerName} after its checks finished, so it left your review.`,
        'Waiting for CI checks on the new commits.',
      ]);
      break;
    case 'checks_rerun':
      d = draft('working', 'Checks passed on a rerun', [
        `The ${src.pullRequest}'s checks ran again on the same commits and passed. Foundry is confirming the result.`,
      ]);
      break;
    case 'catch_up':
      d = draft('working', catchUpTitle(src), [
        `Foundry rebased the ${src.pullRequest} onto the default branch after it fell behind.`,
        'Waiting for CI checks on the rebased commits before merging.',
      ]);
      break;
    case 'before_ready':
      d = draft('working', withRoundText('Checks re-running before review', beforeReadyRoundText(src)), [
        `Foundry rebased the ${src.pullRequest} onto the default branch before marking it ready.`,
        'Waiting for CI checks on the rebased commits.',
      ]);
      break;
    default:
      return draft('working', 'Checks running', [`Waiting for CI checks on the ${src.pullRequest}.`]);
  }
  const link = src.prLink();
  if (link !== null) {
    d.links.push(link);
  }
  return d;
}

function reviewSkippedLine(src: CalloutSource): string {
  const reason = formatReviewSkippedReason(src.reviewSkippedReason);
  return reason === null
    ? "Checks passed, but Foundry's review didn't finish."
    : `Checks passed, but Foundry's review didn't finish: ${reason}.`;
}

function mergeSkippedLine(src: CalloutSource): string {
  const provider = src.providerName;
  const pr = src.pullRequest;
  switch (src.mergeSkippedReason) {
    case 'not_mergeable':
      return `Checks passed, but ${provider} refused the merge: conflicts, a branch rule or missing approvals. `
        + `Resolve it on ${provider} and merge the ${pr} yourself.`;
    case 'unauthorized':
      return `Checks passed, but the account's token isn't allowed to merge on ${provider}. `
        + `Grant it merge access, or merge the ${pr} yourself.`;
    case 'head_moved':
      return `Checks passed, but new commits reached the ${pr} after the checks ran, so Foundry didn't merge `
        + `unchecked work. Review the ${pr} on ${provider}.`;
    case 'provider_error':
      return `Checks passed, but ${provider} kept failing when Foundry tried to merge. `
        + `Merge the ${pr} yourself on ${provider}.`;
    case 'fell_behind':
      return `Checks passed, but the ${pr} kept falling behind the default branch as other merges landed, so `
        + `Foundry stopped catching it up. Update the branch on ${provider} and merge the ${pr} yourself.`;
    case 'catch_up_failed': {
      const rebaseReason = formatRebaseSkippedReason(src.rebaseSkippedReason);
      const reason = rebaseReason === null ? '' : ` (${rebaseReason})`;
      return `Checks passed, but the ${pr} fell behind the default branch and Foundry couldn't rebase it${reason}. `
        + `Update the branch on ${provider} and merge the ${pr} yourself.`;
    }
    case 'ci_files':
      return `Checks passed, but the ${pr} changes CI files, or its full file list couldn't be read. `
        + `Review it on ${provider} and merge it yourself.`;
    case 'agent_files':
      return `Checks passed, but the ${pr} changes files that instruct Claude. `
        + `Review it on ${provider} and merge it yourself.`;
    case 'person_merged_paths':
      return `Checks passed, but the ${pr} changes a path that only you merge in this repository. `
        + `Review it on ${provider} and merge it yourself.`;
    default:
      return `Checks passed, but Foundry didn't merge the ${pr}. Review it on ${provider}.`;
  }
}

// Warning, not error: no job ran the code, so nothing is known to be wrong with it. The review pass picks up a
// green retry on the same head (ADR 0108), which is the exit the second line promises.
function infrastructureFailedCallout(src: CalloutSource): Draft {
  const list = failingChecksList(src);
  const d = draft('warning', "CI couldn't run", [
    list === null
      ? `CI failed before running any code, but no job could be identified. Open the ${src.pullRequest}'s checks on `
        + `${src.providerName}.`
      : `The ${src.pullRequest}'s checks failed before running any code, so Foundry didn't start a fix run.`,
    `Retry the failed jobs on ${src.providerName}. Foundry picks up the result once they pass.`,
  ]);
  d.list = list;
  d.shows.add('failing_checks');
  return d;
}

const RESTORE_REASON_TEXT: Readonly<Record<string, string>> = {
  blob_unreachable: "the file's bytes are no longer on the branch",
  path_changed: 'changed on the branch since it was reverted',
  stale_head: 'the branch moved since you opened this page',
};

const RESTORE_FAILED_LINE = "Foundry couldn't reach the provider; try again";

function restoringCallout(restore: Extract<RevertedFileRestore, { status: 'pending' }>): Draft {
  const files = `${restore.files} ${restore.files === 1 ? 'file' : 'files'}`;
  const started = Date.parse(restore.requestedAt);
  const d = draft('working', `Restoring ${files}`, [
    'Foundry is committing the files to the branch. Checks and review start once it lands.',
  ]);
  if (!Number.isNaN(started)) {
    d.lines.push(`Started ${formatElapsed(Math.max(0, Date.now() - started))} ago`);
  }
  return d;
}

function restoreRefusedCallout(restore: Extract<RevertedFileRestore, { status: 'refused' | 'failed' }>): Draft {
  const reasons = restore.status === 'failed' || restore.reasons.length === 0
    ? [RESTORE_FAILED_LINE]
    : restore.reasons.map((r) => {
      const text = Object.hasOwn(RESTORE_REASON_TEXT, r.reason) ? RESTORE_REASON_TEXT[r.reason] : sentenceCase(r.reason);
      return r.path === null ? text : `${r.path}: ${text}`;
    });
  return draft('error', "Couldn't restore the files", ['Foundry pushed nothing.', ...reasons]);
}

function checksStillFailingByFoundryCallout(src: CalloutSource, run: ChecksRun): Draft {
  const d = draft('error', 'Checks still failing', [
    `Foundry stopped fixing checks after ${MAX_CHECKS_FIX_ATTEMPTS} attempts. Review the ${src.pullRequest} on `
      + `${src.providerName}.`,
  ]);
  const duration = formatChecksDuration(run.durationSeconds ?? 0);
  d.rows.push(
    commitRow(run),
    row('Reason', run.exitCode === null
      ? `Stopped at the ${CHECKS_TIME_LIMIT_MINUTES}-minute limit after ${duration}`
      : `Exit ${run.exitCode} after ${duration}`),
  );
  d.log = run.logTail;
  d.shows.add('failing_checks');
  return d;
}

function checksCouldNotRunCallout(src: CalloutSource, run: ChecksRun): Draft {
  const missingCommand = run.fault === 'command_not_found';
  const d = draft('warning', "Checks couldn't run", [
    missingCommand
      ? "A command the checks need isn't available, so Foundry didn't start a fix run."
      : "The checks couldn't run, so Foundry didn't start a fix run.",
    missingCommand
      ? `Add the missing tool and run the checks again, or review the ${src.pullRequest} on ${src.providerName}.`
      : `Run the checks again, or review the ${src.pullRequest} on ${src.providerName}.`,
  ]);
  const fault = run.fault ?? '';
  d.rows.push(
    commitRow(run),
    row('Reason', Object.hasOwn(CHECKS_FAULT_TEXT, fault) ? CHECKS_FAULT_TEXT[fault] : sentenceCase(fault)),
  );
  d.log = run.logTail;
  d.shows.add('failing_checks');
  return d;
}

function noChecksToRunCallout(src: CalloutSource, run: ChecksRun): Draft {
  const d = draft('warning', 'No checks to run', [
    `This repository has no ${CHECKS_SCRIPT_PATH}, so nothing was tested and Foundry won't merge the `
      + `${src.pullRequest}.`,
    `Review it on ${src.providerName}.`,
  ]);
  d.rows.push(commitRow(run));
  return d;
}

/** The callout of a review issue whose checks Foundry ran itself; null when another callout applies. */
function foundryChecksReviewCallout(src: CalloutSource): Draft | null {
  const run = src.checksRun;
  if (run === null) {
    return null;
  }
  // A run a person asked to run again waits or runs while the issue stays in review.
  if (src.checksInfrastructureFailed && run.state !== 'finished') {
    return checksRunInFlightCallout(run);
  }
  switch (src.checksRunResult) {
    case 'failed':
      return src.checksStillFailing ? checksStillFailingByFoundryCallout(src, run) : null;
    case 'could_not_run':
      return src.checksInfrastructureFailed ? checksCouldNotRunCallout(src, run) : null;
    case 'no_checks_script':
      return noChecksToRunCallout(src, run);
    default:
      return null;
  }
}

function reviewCallout(src: CalloutSource): Draft {
  const foundryChecks = foundryChecksReviewCallout(src);
  if (foundryChecks !== null) {
    return withPrLink(src, foundryChecks);
  }
  const link = src.prLink();
  let d: Draft;
  if (src.checksStillFailing) {
    const list = failingChecksList(src);
    if (list === null) {
      d = draft('error', 'Checks failing', [
        `Checks failed, but no failing check could be identified. Open the ${src.pullRequest}'s checks on `
          + `${src.providerName}.`,
      ]);
    } else {
      d = draft('error', 'Checks still failing', [
        `Foundry stopped fixing checks after ${MAX_CHECKS_FIX_ATTEMPTS} attempts. Review the ${src.pullRequest} on `
          + `${src.providerName}.`,
      ]);
      d.list = list;
    }
    d.shows.add('failing_checks');
  } else if (src.checksInfrastructureFailed) {
    d = infrastructureFailedCallout(src);
  } else if (src.reviewSkipped) {
    d = draft('warning', 'Review skipped', [
      reviewSkippedLine(src),
      `Review the ${src.pullRequest} on ${src.providerName}, or retry the review.`,
    ]);
  } else if (src.mergeSkipped) {
    d = draft('warning', 'Merge skipped', [
      mergeSkippedLine(src),
      'Foundry addresses review comments in a revision run.',
    ]);
  } else if (src.pullRequestStillDraft) {
    // Ahead of falling behind, whose title calls the pull request ready.
    d = draft('warning', `${src.prAbbrev} still a draft`, [
      `Foundry could not mark it ready. Mark it ready on ${src.providerName}.`,
    ]);
  } else if (src.rebaseFellBehind) {
    d = draft('warning', `${src.prAbbrev} ready, but behind`, [
      `Foundry used all its rebase rounds and the ${src.pullRequest} fell behind the default branch again.`,
      `Rebase it on ${src.providerName} before merging. Foundry addresses review comments in a revision run.`,
    ]);
  } else if (src.detail.revertedFileRestore?.status === 'pending') {
    d = restoringCallout(src.detail.revertedFileRestore);
  } else if (src.detail.revertedFileRestore !== null && src.detail.revertedFileRestore !== undefined) {
    d = restoreRefusedCallout(src.detail.revertedFileRestore);
  } else if (src.revertedFileOffers.length > 0) {
    const count = src.revertedFileOffers.length;
    d = draft('warning', `${src.prAbbrev} waits for ${count} reverted ${count === 1 ? 'file' : 'files'}`, [
      "Foundry's diff gate reverted files that its runs can't commit. "
        + `Check them, then allow them, or commit them yourself on ${src.providerName}.`,
    ]);
  } else {
    d = draft('success', `${src.prAbbrev} ready for review`, [
      `Review the ${src.pullRequest} on ${src.providerName}. Foundry addresses review comments in a revision run.`,
    ]);
    const run = src.checksRun;
    if (run !== null && src.checksRunResult === 'passed') {
      d.rows.push(row(
        'Checks',
        `Passed, run by Foundry on ${shortSha(run.commit)} in ${formatChecksDuration(run.durationSeconds ?? 0)}`,
      ));
    }
  }
  if (link !== null) {
    d.links.push(link);
  }
  return d;
}

/** The first row of the Callout model table (#862) that matches the issue. */
function winningCallout(src: CalloutSource): Draft {
  const state = src.state;
  const s = src.details;
  switch (state) {
    case 'completed': {
      const d = draft('success', 'Completed', [s?.completedAt ? `Completed ${medium(s.completedAt)}.` : 'Completed.']);
      const link = src.prLink();
      if (link !== null) {
        d.links.push(link);
      }
      return d;
    }
    case 'publish_blocked':
      return publishBlockedCallout(src);
    case 'publish_failed':
      return publishFailedCallout(src);
    case 'branch_diverged':
      return branchDivergedCallout(src);
  }
  if (src.publishPhase === 'publishing') {
    return draft('working', 'Publishing', [`Foundry is publishing the run's commits to ${src.branchText}.`]);
  }
  if (src.publishPhase === 'retrying') {
    return publishRetryingCallout(src);
  }
  if (src.publishPhase === 'held') {
    return publishHeldCallout(src);
  }
  switch (state) {
    case 'awaiting_input':
      return awaitingInputCallout(src);
    case 'triage_failed':
      return withFailureBody(
        draft('error', 'Triage did not finish', [
          'Retry triage to run it again, or skip triage to queue the issue without a readiness check.',
        ]),
        src,
      );
    case 'failed':
      return withFailureBody(draft('error', src.checksStillFailing ? 'Checks still failing' : 'Run failed'), src);
    case 'continuable_failed': {
      const d = withFailureBody(draft('error', 'Run stopped with work kept'), src);
      d.lines.push(
        "The branch keeps the run's commits. Retry continues from them; Retry fresh starts over from the default branch.",
      );
      return d;
    }
    case 'revision_failed':
      return withFailureBody(draft('error', revisionFailedTitle(src)), src);
    case 'unchanged': {
      const d = draft('neutral', 'No changes', ['The run finished without changing any files.']);
      if (s?.failureReason) {
        d.lines.push(s.failureReason);
      }
      d.shows.add('failure_reason');
      return d;
    }
    case 'revision_in_progress':
    case 'revision_queued': {
      const d = draft(
        state === 'revision_in_progress' ? 'working' : 'neutral',
        revisionTitle(src),
        [revisionMessage(src), ...positionLine(src)],
      );
      d.shows.add('revision');
      return d;
    }
    case 'in_progress':
      return draft('working', 'Implementing', ['A worker is implementing this issue.']);
    case 'triage_in_progress':
      return draft('working', 'Triaging', ['A triage worker is reading the issue and the repository.']);
    case 'rebase_pending':
      return rebasePendingCallout(src);
    case 'checks_pending':
      return checksPendingCallout(src);
    case 'merge_pending':
      return mergePendingCallout(src);
    case 'mark_ready_pending':
      return withPrLink(src, draft('working', 'Marking ready', [`Marking the ${src.pullRequest} ready.`]));
    case 'review':
      return reviewCallout(src);
    case 'review_queued':
      return draft('neutral', 'Waiting for review', [
        `Checks passed. Waiting for a worker to review the ${src.pullRequest}.`,
        ...positionLine(src),
      ]);
    case 'review_in_progress':
      return draft('working', 'Reviewing', [`A review worker is checking the ${src.pullRequest} against the issue.`]);
    case 'review_failed':
      return withFailureBody(draft('warning', 'Review run failed'), src);
    case 'detected':
    case 'triage_queued':
      return draft('neutral', 'Waiting for triage', ['Waiting for a worker to triage this issue.', ...positionLine(src)]);
    case 'queued':
      return draft('neutral', 'Queued', positionLine(src));
    case 'continuation_queued':
      return draft('neutral', 'Queued', [...positionLine(src), 'Continues from the issue branch.']);
    case 'blocked':
      return draft('neutral', 'Blocked', [waitingOnBlockers(src, 'It queues once they close.')]);
    case 'revision_blocked':
      return withPrLink(src, draft('neutral', 'Revision blocked', [
        waitingOnBlockers(src, `The revision runs once they close, or the ${src.pullRequest} closes.`),
      ]));
    case 'continuation_blocked':
      return draft('neutral', 'Continuation blocked', [
        waitingOnBlockers(src, 'It continues from the issue branch once they close.'),
      ]);
    case 'triage_blocked': {
      const d = draft('neutral', 'Waiting for blockers', ['Waiting for its blockers to close. Triage runs once they do.']);
      const blockers = s?.blockedBy ?? [];
      if (blockers.length > 0) {
        d.list = {
          heading: 'Blocked by',
          items: blockers.map((b) => item(`#${b.issueNumber}`, { detail: b.reason ? `Triage: ${b.reason}` : null })),
        };
      }
      return d;
    }
  }
  // An issue state this dashboard does not know yet renders as itself.
  return draft('neutral', state);
}

function actionsFor(src: CalloutSource): PaneAction[] {
  const state = src.state;
  const actions: PaneAction[] = [];
  // Stop worker is hidden while the run publishes, so a push is never cut off mid-way.
  if (
    WORKING_STATES.has(state)
    && src.publishPhase === null
    && (src.run === null || STOPPABLE_RUN_STATES.has(src.run.state))
  ) {
    actions.push('stop_worker');
  }
  if (state === 'publish_failed') {
    actions.push('retry_publish');
  }
  // A held run waits on its repository, not on an operator, so it offers Discard run but never Retry publish.
  if (state === 'publish_failed' || state === 'publish_blocked' || src.runIsHeld) {
    actions.push('discard_run');
  }
  // After Discard run: the outcome that cannot leak anything comes first.
  if (state === 'publish_blocked') {
    actions.push('confirm_false_positives');
  }
  if (RETRYABLE_STATES.has(state)) {
    actions.push('retry_issue');
  }
  if (state === 'continuable_failed') {
    actions.push('retry_fresh');
  }
  if (state === 'triage_failed') {
    actions.push('retry_triage', 'skip_triage');
  }
  if (RETRIAGEABLE_STATES.has(state)) {
    actions.push('retriage');
  }
  if (state === 'review' && src.reviewSkipped) {
    actions.push('retry_review');
  }
  if (state === 'review' && src.checksStillFailing) {
    actions.push('fix_checks');
  }
  if (state === 'review' && src.checksInfrastructureFailed && src.checksRunResult === 'could_not_run') {
    actions.push('run_checks_again');
  }
  // A null verified head never matches on the server, so there is nothing to offer against.
  if (
    state === 'review'
    && src.revertedFileOffers.length > 0
    && (src.details?.verifiedHeadSha ?? null) !== null
    && src.detail.revertedFileRestore?.status !== 'pending'
  ) {
    actions.push('allow_reverted_files');
  }
  if (state === 'awaiting_input') {
    // A failed post is fixed by posting again; continuing gives up on the answer, so it comes second.
    if (src.details?.awaitingInput?.postStatus === 'failed') {
      actions.push('retry_post');
    }
    actions.push('continue_without_answer');
  }
  return actions;
}

function transientRetryLine(src: CalloutSource): string | null {
  const retry = src.details?.transientRetry ?? null;
  if (retry === null) {
    return null;
  }
  if (retry.isExhausted) {
    let hint = '';
    if (src.state === 'triage_failed') {
      hint = ' Use Retry triage to run it again.';
    } else if (FAILURE_STATES.has(src.state)) {
      hint = ' Use Retry issue to try again manually.';
    }
    return `Automatic retries exhausted after ${retry.maxAttempts} attempts.${hint}`;
  }
  const next = retry.nextAttemptDueAt
    ? `Automatic retry pending — next attempt at ${medium(retry.nextAttemptDueAt)}.`
    : 'Automatic retry pending — next attempt shortly.';
  return `Attempt ${retry.attemptNumber} of ${retry.maxAttempts}. ${next}`;
}

/** The facts of callouts that did not win, kept as rows so the priority hides nothing. */
function addLeftovers(d: Draft, src: CalloutSource): void {
  const s = src.details;
  if (!d.shows.has('revision') && s?.revisionTriggerKind && (src.state === 'revision_in_progress' || src.state === 'revision_queued')) {
    d.rows.push(row('Revision', revisionTitle(src)));
  }
  const chip = runFailureChip(src.run);
  if (!d.shows.has('run_failure') && chip !== null) {
    d.rows.push(row('Run failure', src.run?.failureSummary ? `${chip.label} — ${src.run.failureSummary}` : chip.label));
  }
  if (!d.shows.has('failure_reason') && s?.failureReason) {
    d.rows.push(row('Failure reason', s.failureReason));
  }
  const checks = d.shows.has('failing_checks') ? null : failingChecksList(src);
  if (checks !== null) {
    if (d.list === null) {
      d.list = checks;
    } else {
      d.rows.push(row('Failing checks', checks.items.map((c) => `${c.text} (${c.badge})`).join(', ')));
    }
  }
}

/**
 * The one callout the issue pane leads with, chosen by the fixed priority of the Callout model
 * table (#862): the first matching row wins, the facts of the rows that did not win become rows,
 * and the cancel note, ineligible-repository and transient-retry lines are appended.
 *
 * `summary` carries what the detail does not (provider, pull request, publish phase); null on a
 * deep link the page holds no summary for. `queuePosition` is the issue's 1-based dispatch position.
 */
function primaryLinkFor(src: CalloutSource, actions: readonly PaneAction[]): CalloutLink | null {
  if (src.state === 'awaiting_input') {
    const awaiting = src.details?.awaitingInput ?? null;
    if (awaiting?.postStatus !== 'posted') {
      return null;
    }
    // Without a comment URL the issue itself is where the question was posted.
    return {
      label: `Answer on ${src.providerName}`,
      href: awaiting.commentUrl || src.detail.url,
      ariaLabel: `Answer the questions on issue #${src.detail.issueNumber} (opens ${src.providerName} in a new tab)`,
    };
  }
  if (src.state === 'review' && src.pullRequestUrl !== null && actions.length === 0) {
    return {
      label: `Open ${src.prAbbrev}`,
      href: src.pullRequestUrl,
      ariaLabel: `Open the ${src.pullRequest} for issue #${src.detail.issueNumber} (opens ${src.providerName} in a new tab)`,
    };
  }
  return null;
}

export function buildCallout(
  detail: IssueDetail,
  run: WorkerRunDetail | null,
  summary: IssueSummary | null,
  queuePosition: number | null,
): PaneCallout {
  const src = new CalloutSource(detail, run, summary, queuePosition);
  const d = winningCallout(src);
  d.actions = actionsFor(src);

  addLeftovers(d, src);

  if (run !== null && run.state === 'completed' && run.cancelRequestedAt !== null) {
    d.lines.push(CANCEL_NOTE);
  }
  const eligibility = summary?.repositoryEligibilityStatus ?? detail.summary.repositoryEligibilityStatus;
  if (DISPATCH_WAITING_STATES.has(src.state) && (eligibility === 'ineligible' || eligibility === 'unreachable')) {
    d.lines.push(INELIGIBLE_LINE);
  }
  const retryLine = transientRetryLine(src);
  if (retryLine !== null) {
    d.lines.push(retryLine);
  }

  return {
    tone: d.tone,
    primaryLink: primaryLinkFor(src, d.actions),
    title: d.title,
    chip: d.chip,
    lines: d.lines,
    list: d.list,
    secretFindings: d.secretFindings,
    rows: d.rows,
    notes: d.notes,
    log: d.log,
    links: d.links,
    actions: d.actions,
  };
}
