import type { IssueState } from '../../shared/utils/issue-state';
export type { IssueState } from '../../shared/utils/issue-state';
import { WORKING_STATES } from '../../shared/utils/issue-state';
import type { RevisionTriggerKind } from '../../shared/utils/revision-trigger-kind';
import type { RunKind } from '../../shared/utils/run-kind';
import type { LifecycleStep } from './lifecycle.model';

/**
 * A token metric summed across runs. `total` sums only the runs whose figure is known, so it is
 * exact when `unknownRunCount` is 0 and a lower bound otherwise. When `knownRunCount` is 0 and
 * `unknownRunCount` is positive, no figure is known and the total must render as unknown.
 */
export interface TokenTotal {
  readonly total: number;
  readonly knownRunCount: number;
  readonly unknownRunCount: number;
}

export interface RunStats {
  runCount: number;
  durationMs: number | null;
  numTurns: number | null;
  totalCostUsd: number | null;
  /** Billable input, summed over known runs; see TokenTotal for the partial-sum rule. */
  inputTokens: TokenTotal;
  outputTokens: TokenTotal;
}

/** Publish phase of a working issue's run; null while the agent runs or once publishing finished. */
export type PublishPhase = 'publishing' | 'retrying' | 'held';

/**
 * The part of the lifecycle that owns the issue, as the server declares it. `done` is a known value
 * that the board never places.
 */
export type IssueStage = 'triage' | 'implement' | 'review' | 'merge' | 'done';

export interface IssueSummary {
  id: string;
  issueNumber: number;
  title: string;
  state: IssueState;
  repositorySlug: string;
  detectedAt: string;
  url: string;
  failureClassification?: string;
  repositoryEligibilityStatus?: string | null;
  runStats?: RunStats | null;
  checksOutcome?: string | null;
  rebaseOutcome?: string | null;
  rebaseSkippedReason?: string | null;
  /** Set on a review issue Foundry did not merge itself: `disabled` or `skipped` (ADR 0105). */
  mergeOutcome?: string | null;
  /** Set when mergeOutcome is `skipped`: why Foundry did not merge. */
  mergeSkippedReason?: string | null;
  /** Set on a review issue whose review run failed open: `skipped` (ADR 0113). */
  reviewOutcome?: string | null;
  /** Set when reviewOutcome is `skipped`: the review run's failure category, such as `verdict_invalid`. */
  reviewSkippedReason?: string | null;
  pullRequestUrl?: string | null;
  providerType?: string | null;
  revisionTriggerKind?: RevisionTriggerKind | null;
  /**
   * The publish phase of the issue's run, non-null only while the issue is in_progress or
   * revision_in_progress: Foundry is publishing the run's commits, or retrying a failed publish.
   */
  publishPhase?: PublishPhase | null;
  /**
   * Placement on the board, decided by the server (#851). Null when the server sent a stage this
   * dashboard does not know; the board leaves such a card out.
   */
  stage: IssueStage | null;
  /** True when the issue progresses only after a person acts. */
  needsAction: boolean;
  /** True while the issue waits for a worker run to be dispatched. */
  awaitsDispatch: boolean;
  /** True while the issue waits for its open blockers to close (#892). */
  waitsOnBlockers: boolean;
  /**
   * The kind of run that runs (or runs next) for the issue; null when the server sent a kind this
   * dashboard does not know.
   */
  runKind: RunKind | null;
  /** The monitored repository the issue belongs to: the id the repository list and settings route use. */
  repositoryId: string;
  /** When the issue entered its current state (ISO 8601). */
  enteredStateAt: string;
  /** The issue's revision round, starting at 1: each revision trigger starts the next one. */
  round: number;
  /**
   * The issue's whole lifecycle path, every step in order, as the server decides it. Absent when the server sends
   * none. Tokens stay as served, so a step this dashboard does not know yet is kept.
   */
  lifecycle?: readonly LifecycleStep[];
  /** Whether an awaiting-input issue's questions reached the provider; null for any other state. */
  questionPostStatus?: QuestionPostStatus | null;
  /** The posted question comment; null until posted, or when the provider's URL form is unknown. */
  questionCommentUrl?: string | null;
  /** Why the finished issue got no post-mortem; null when it got one, or for a reason this dashboard does not know. */
  postmortemSkippedReason?: PostmortemSkippedReason | null;
  /** The failure category token of the finished issue's failed post-mortem; null otherwise. */
  postmortemFailureCategory?: string | null;
  /** When the issue's first worker run was claimed (ISO 8601); null or absent while it has not started. */
  startedAt?: string | null;
  /** True while the issue has a worker run holding a Worker Slot, a finished issue's post-mortem run included. */
  holdsSlot?: boolean;
  /** Whether a completed issue's pull request was merged; null for any other state. */
  pullRequestMerged?: boolean | null;
  /** The issue numbers blocking a blocked issue, the same the issue pane lists; empty otherwise. */
  blockedBy?: readonly number[];
  /** True while a completed issue's post-mortem is still pending, so the board can keep its row; false otherwise. */
  awaitsPostmortem?: boolean;
  /**
   * The issue number of the pull request whose conflict fix a review issue's own conflict fix waits for; null or
   * absent (an older server) when it waits for none.
   */
  conflictWaitsFor?: number | null;
  /**
   * Whether Foundry marked the issue's current pull request ready for review; absent from an older server, which the
   * dashboard reads as marked so it keeps its earlier copy.
   */
  pullRequestMarkedReady?: boolean;
  /**
   * The distinct names of a review issue's failing checks when its checks still fail or CI couldn't run; null or
   * absent (an older server, or a raw hub payload) otherwise.
   */
  failingCheckNames?: readonly string[] | null;
}

export interface EligibilityViolation {
  rule: string;
  description: string;
}

export interface TransientRetryDetails {
  attemptNumber: number;
  maxAttempts: number;
  isExhausted: boolean;
  nextAttemptDueAt: string | null;
}

export interface FailingCheck {
  name: string;
  conclusion: string;
  detailsUrl?: string | null;
}

export type { RevisionTriggerKind } from '../../shared/utils/revision-trigger-kind';
export type { RunKind } from '../../shared/utils/run-kind';

/** A question a run asked: structured with lettered options, or a legacy free-text question stored before that. */
export type InputQuestion = StructuredInputQuestion | LegacyInputQuestion;

export interface StructuredInputQuestion {
  $type: 'structured';
  question: string;
  problem: string;
  impact: string;
  /** Lettered by position: `a` for the first. */
  options: string[];
  /** The letter of the recommended option. */
  recommendedOption: string;
  recommendationReason: string;
  evidence: string[];
}

export interface LegacyInputQuestion {
  $type: 'legacy';
  question: string;
  context: string;
  recommendation?: string | null;
}

export type QuestionPostStatus = 'pending' | 'posted' | 'failed';

/** Why a finished issue got no post-mortem. */
export type PostmortemSkippedReason = 'no_friction' | 'switched_off' | 'untracked' | 'issue_removed';

/** Where an awaiting-input issue goes once a reply settles; `retriage` means triage asked. */
export type ResumeTarget = 'revision' | 'continuation' | 'fresh' | 'retriage';

export interface AwaitingInputDetails {
  questions: InputQuestion[];
  postStatus: QuestionPostStatus;
  postedAt: string | null;
  commentUrl: string | null;
  postFailureReason: string | null;
  nextPostAttemptAt: string | null;
  resumeTarget: ResumeTarget;
  /** When the round's one reminder was posted; null until then. */
  reminderSentAt: string | null;
  /**
   * When the reminder is due, computed by the server from the reminder delay setting; null while the
   * questions are unposted, once the reminder is sent, and after its post failed permanently.
   */
  reminderDueAt: string | null;
}

/** One part of a clarification round's input (ADR 0096), discriminated by `kind`. */
export type InputPart =
  /** The settled comments' text. Untrusted: render it as text, never as HTML. */
  | { kind: 'comments'; text: string }
  | { kind: 'descriptionEdited' }
  /**
   * Someone moved the branch. `fromSha` is null when the branch did not exist when the question was
   * posted; `compareUrl` is then the new head's commit page.
   */
  | { kind: 'branchUpdated'; fromSha: string | null; toSha: string; compareUrl: string | null }
  | { kind: 'continuedWithoutAnswer' };

/** Why triage could settle a detail itself (ADR 0123). */
export type DecisionGround = 'settled_business' | 'implementation_detail';

/** A detail triage settled itself. Untrusted model output: render it as text, never as HTML. */
export interface ClarificationDecision {
  question: string;
  decision: string;
  /** A newer server may send a ground this dashboard does not know. */
  ground: DecisionGround;
  evidence: string[];
}

/** One review comment of a person's pull request feedback; a general comment has no path or line. */
export interface ReviewComment {
  body: string;
  path: string | null;
  line: number | null;
}

export interface ClarificationFeedback {
  comments: ReviewComment[];
  /** How many comments beyond `comments` the consumption cutoff left out. */
  omittedCommentCount: number;
}

/**
 * One round of the issue's clarification log; `input` and `answeredAt` are null while it is open. A round where
 * triage only decided has no questions and its decision time as `askedAt`. A round that recorded a person's pull
 * request feedback carries `feedback`, has no questions or input, and its newest comment's time as `askedAt`.
 */
export interface Clarification {
  questions: InputQuestion[];
  input: InputPart[] | null;
  askedAt: string;
  answeredAt: string | null;
  /** Absent from a server older than triage decisions. */
  decisions?: ClarificationDecision[];
  /** Set only on a review-feedback round; absent from a server older than such rounds. */
  feedback?: ClarificationFeedback | null;
}

export type IssueKind = 'feature' | 'bug' | 'refactor' | 'documentation';

export interface IssueKindClassification {
  source: 'labelled' | 'triaged' | 'unclassified';
  /** Null only when source is 'unclassified'. */
  kind: IssueKind | null;
  /** Set only when source is 'labelled' and triage judged a different kind. */
  conflictingTriageKind: IssueKind | null;
}

export interface TriageVerdictDetails {
  outcome: 'ready' | 'needs_input' | 'blocked';
  kind: IssueKind;
  questions: string[];
  /** ISO-8601. */
  decidedAt: string;
  /** Whether implement runs owe pull request screenshots; null unless the outcome is ready. */
  screenshots?: 'required' | 'none' | null;
  /** Triage's one-line reason for `screenshots`; null without one, and for a verdict that predates it. */
  screenshotsReason?: string | null;
}

export interface BlockerDetails {
  issueNumber: number;
  reason: string | null;
}

export interface IssueStateDetails {
  workerRunId: string | null;
  branchName: string | null;
  feedbackCutoffAt: string | null;
  failureReason: string | null;
  failedAt: string | null;
  completedAt: string | null;
  blockedBy: BlockerDetails[] | null;
  violations: EligibilityViolation[] | null;
  transientRetry: TransientRetryDetails | null;
  checksOutcome?: string | null;
  failingChecks?: FailingCheck[] | null;
  revisionTriggerKind?: RevisionTriggerKind | null;
  checksFixAttempts?: number | null;
  rebaseConflictAttempts?: number | null;
  rebaseOutcome?: string | null;
  rebaseSkippedReason?: string | null;
  /** Set on a review issue Foundry did not merge itself: `disabled` or `skipped` (ADR 0105). */
  mergeOutcome?: string | null;
  mergeSkippedReason?: string | null;
  /** Set on a review issue whose review run failed open: `skipped` (ADR 0113). */
  reviewOutcome?: string | null;
  reviewSkippedReason?: string | null;
  /** The run of the issue's latest review verdict, in any state, once one was handled (ADR 0113). */
  reviewRunId?: string | null;
  awaitingInput?: AwaitingInputDetails | null;
  /** Set when the state is branch_diverged: the issue branch on the provider (URL built by the API). */
  branchUrl?: string | null;
  /** Set when the state is branch_diverged: the side branch Foundry pushed the run's work to. */
  sideBranchName?: string | null;
  sideBranchUrl?: string | null;
  /** Set when the state is branch_diverged: why the run's work went to the side branch (ADR 0101). */
  divergenceReason?: DivergenceReason | null;
  /** Set when the state is checks_pending: why Foundry is waiting for CI on the PR/MR. */
  checksPendingReason?: ChecksPendingReason | null;
  /** Set when the state is rebase_pending: why Foundry is rebasing the PR/MR onto the default branch. */
  rebasePendingReason?: RebasePendingReason | null;
  /** Set while a catch-up has started (ADR 0111): the catch-up round the PR/MR is on. */
  catchUpRound?: number | null;
  /** Set with catchUpRound: how many catch-up rounds a PR/MR may start. */
  catchUpRoundLimit?: number | null;
  /** Set when the state is rebase_pending or checks_pending with reason before_ready: the Before Ready rounds already spent. */
  beforeReadyRounds?: number | null;
  /** Set with beforeReadyRounds: how many Before Ready rounds a PR/MR may spend before the rebase only checks. */
  beforeReadyRoundLimit?: number | null;
  /** Set when the state is merge_pending and the PR/MR waits in the catch-up queue: its place and what it waits for. */
  mergeWait?: MergeWaitDetails | null;
  /** The head a request to allow reverted files names; a null head never matches on the server. */
  verifiedHeadSha?: string | null;
}

/** A file the diff gate reverted that a person can allow. */
export interface RevertedFileOffer {
  path: string;
  reason: string;
  sizeBytes: number;
  sha256: string;
  fileUrl: string | null;
}

export interface RevertedFileRestoreReason {
  reason: string;
  path: string | null;
}

/** The newest request to allow reverted files: running, or ended without a push. */
export type RevertedFileRestore =
  | { status: 'pending'; requestedAt: string; files: number }
  | { status: 'refused' | 'failed'; reasons: RevertedFileRestoreReason[] };

/** Why the Publisher pushed a run's work to a side branch: the branch moved during the run, or it is protected from force pushes. */
export type DivergenceReason = 'branch-moved' | 'force-push-protected';

/** Why an issue is in checks_pending: a run left an open PR/MR, new commits reached it after its checks resolved, its checks passed on a rerun of the same commits, or it was rebased for a catch-up or before it is marked ready. */
export type ChecksPendingReason = 'after_run' | 'head_moved' | 'checks_rerun' | 'catch_up' | 'before_ready';

/** Why an issue is in rebase_pending: a run left an open PR/MR, its merge was refused because it fell behind the default branch (ADR 0111), or it is about to be marked ready (ADR 0128). */
export type RebasePendingReason = 'after_run' | 'catch_up' | 'before_ready';

/** A merge-pending PR/MR's place in the catch-up queue: position 1 is next to catch up; waitingForIssueNumber is the issue whose up-to-date PR/MR merges first. */
export interface MergeWaitDetails {
  position: number;
  waitingForIssueNumber: number | null;
}

/** What a queued checks run waits for; `checks_run` names the run ahead of it. */
export interface ChecksRunWait {
  reason: 'docker' | 'worker_image' | 'provider_host' | 'checks_run' | 'starting_shortly';
  repositorySlug: string | null;
  issueNumber: number | null;
}

/**
 * The checks run Foundry ran itself for a repository whose plan offers no branch rules (ADR 0146). `result`,
 * `durationSeconds` and `logTail` are set once it finished; `exitCode` only for `failed` (null there at the 30-minute
 * limit); `fault` only for `could_not_run`; `wait` only while queued.
 */
export interface ChecksRun {
  commit: string;
  state: 'queued' | 'running' | 'finished';
  startedAt: string | null;
  result: 'passed' | 'failed' | 'could_not_run' | 'no_checks_script' | null;
  exitCode: number | null;
  fault: string | null;
  durationSeconds: number | null;
  logTail: string | null;
  wait: ChecksRunWait | null;
}

export interface IssueDetail {
  id: string;
  issueNumber: number;
  title: string;
  state: IssueState;
  repositorySlug: string;
  detectedAt: string;
  url: string;
  runKind: RunKind | null;
  author: string;
  labels: string[];
  stateDetails: IssueStateDetails | null;
  kind: IssueKindClassification;
  /** The latest triage verdict; null if the issue was never triaged. */
  triage: TriageVerdictDetails | null;
  /** The Implement Demand the issue's implement runs use; null unless the issue holds a ready triage verdict. */
  implementDemand: 'routine' | 'demanding' | null;
  /** The ready verdict's one-line reason; null without one, and for a verdict that predates it. */
  demandReason: string | null;
  /** True once a review-findings or failed-checks revision raised the issue to demanding. */
  demandEscalated: boolean;
  /** The clarification log, oldest round first; empty when no run asked. */
  clarifications: Clarification[];
  /** The issue as the board lists it, so a detail loaded without the board's lists still has its lifecycle and PR/MR. */
  summary: IssueSummary;
  /** Files a person can allow; empty unless the issue is in review. */
  revertedFileOffers?: RevertedFileOffer[];
  revertedFileRestore?: RevertedFileRestore | null;
  /** Foundry's own checks run behind the checks verdict; null for a repository whose provider runs the checks. */
  checksRun?: ChecksRun | null;
}

// Live states: a worker is running: implementing, revising, triaging or reviewing.
// continuation_queued is intentionally excluded: it is a queued tier, not an active worker state.
export const LIVE_STATES: ReadonlySet<IssueState> = WORKING_STATES;

// The five queued tiers dispatched in Dispatch Order: revision > review > continuation > triage > fresh.
export const QUEUED_TIER_STATES: ReadonlySet<IssueState> = new Set<IssueState>([
  'revision_queued',
  'review_queued',
  'continuation_queued',
  'triage_queued',
  'queued',
]);
