import { components } from '../../api/schema';
import { AgentActivity } from '../models/agent-activity.model';

type Schemas = components['schemas'];

/** The issue whose page shows action buttons (Retry triage and Skip triage); the README names it. */
export const MOCK_ISSUE_WITH_ACTIONS_ID = 'mock-issue-1';

const ACCOUNT_ID = 'mock-account-1';
const REPOSITORY_ID = 'mock-repository-1';
const REPOSITORY_SLUG = 'acme/webhooks';
const SECOND_REPOSITORY_ID = 'mock-repository-2';
const SECOND_REPOSITORY_SLUG = 'acme/docs';

// Times are relative to the page load, so ages read "5 minutes ago" rather than drifting with the calendar.
const loadedAt = Date.now();
const minutesAgo = (minutes: number): string => new Date(loadedAt - minutes * 60_000).toISOString();
const minutesAhead = (minutes: number): string => new Date(loadedAt + minutes * 60_000).toISOString();

const noTokens: Schemas['TokenTotal'] = { total: 0, knownRunCount: 0, unknownRunCount: 0 };

function issueSummary(
  number: number,
  title: string,
  overrides: Partial<Schemas['IssueSummary']>,
): Schemas['IssueSummary'] {
  return {
    id: `mock-issue-${number}`,
    issueNumber: 100 + number,
    title,
    state: 'queued',
    repositorySlug: REPOSITORY_SLUG,
    detectedAt: minutesAgo(180),
    url: `https://github.com/${REPOSITORY_SLUG}/issues/${100 + number}`,
    failureClassification: null,
    repositoryEligibilityStatus: null,
    runStats: null,
    stage: 'implement',
    needsAction: false,
    awaitsDispatch: false,
    repositoryId: REPOSITORY_ID,
    waitsOnBlockers: false,
    enteredStateAt: minutesAgo(60),
    providerType: 'GitHub',
    round: 1,
    holdsSlot: false,
    awaitsPostmortem: false,
    pullRequestMarkedReady: false,
    ...overrides,
  };
}

const finishedRun: Schemas['RunStats'] = {
  runCount: 2,
  durationMs: 1_260_000,
  numTurns: 84,
  totalCostUsd: 3.41,
  inputTokens: { total: 1_840_000, knownRunCount: 2, unknownRunCount: 0 },
  outputTokens: { total: 52_000, knownRunCount: 2, unknownRunCount: 0 },
};

const issueWithActions = issueSummary(1, 'Retry failed webhook deliveries with backoff', {
  state: 'triage_failed',
  stage: 'triage',
  needsAction: true,
  enteredStateAt: minutesAgo(12),
});

/** Active issues across the board's three groups: Needs you, Started and Queue. */
export const ACTIVE_ISSUES: readonly Schemas['IssueSummary'][] = [
  issueWithActions,
  issueSummary(2, 'Let operators rename a repository', {
    state: 'awaiting_input',
    stage: 'triage',
    needsAction: true,
    enteredStateAt: minutesAgo(45),
    url: `https://github.com/${REPOSITORY_SLUG}/issues/102`,
  }),
  issueSummary(3, 'Show queue position on the issue page', {
    state: 'in_progress',
    startedAt: minutesAgo(20),
    enteredStateAt: minutesAgo(20),
    holdsSlot: true,
    lifecycle: [
      { step: 'triage', actor: 'claude', status: 'done', phase: null },
      { step: 'implement', actor: 'claude', status: 'current', phase: 'running' },
      { step: 'review', actor: 'claude', status: 'upcoming', phase: null },
    ],
  }),
  issueSummary(4, 'Cache provider rate-limit headers', {
    state: 'review',
    stage: 'review',
    startedAt: minutesAgo(95),
    enteredStateAt: minutesAgo(20),
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/204`,
    pullRequestMarkedReady: true,
    needsAction: true,
    runStats: { ...finishedRun, runCount: 3, totalCostUsd: 4.92 },
  }),
  issueSummary(5, 'Export the board as CSV', { state: 'queued', awaitsDispatch: true }),
  issueSummary(6, 'Warn before a token expires', { state: 'queued', awaitsDispatch: true }),
  issueSummary(9, 'Retry flaky CI uploads', {
    state: 'review',
    stage: 'review',
    needsAction: true,
    startedAt: minutesAgo(130),
    enteredStateAt: minutesAgo(30),
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/209`,
    pullRequestMarkedReady: true,
    mergeOutcome: 'skipped',
    mergeSkippedReason: 'ci_files',
  }),
  issueSummary(12, 'Validate repository settings on save', {
    state: 'review',
    stage: 'review',
    needsAction: true,
    startedAt: minutesAgo(150),
    enteredStateAt: minutesAgo(25),
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/212`,
    pullRequestMarkedReady: true,
    checksOutcome: 'still_failing',
    failingCheckNames: ['lint', 'build', 'test'],
  }),
  issueSummary(10, 'Show the rename in the audit log', {
    state: 'blocked',
    stage: 'implement',
    waitsOnBlockers: true,
    blockedBy: [102],
  }),
  issueSummary(11, 'Redirect old repository URLs after a rename', {
    state: 'blocked',
    stage: 'implement',
    waitsOnBlockers: true,
    blockedBy: [102],
  }),
];

/** Resolved issues, for History. */
export const RESOLVED_ISSUES: readonly Schemas['IssueSummary'][] = [
  issueSummary(7, 'Add a dark theme toggle', {
    state: 'completed',
    stage: 'done',
    startedAt: minutesAgo(600),
    enteredStateAt: minutesAgo(300),
    runStats: finishedRun,
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/198`,
    pullRequestMerged: true,
  }),
  issueSummary(8, 'Paginate the audit log', {
    state: 'completed',
    stage: 'done',
    startedAt: minutesAgo(1500),
    enteredStateAt: minutesAgo(1400),
    runStats: { ...finishedRun, runCount: 1, inputTokens: noTokens, outputTokens: noTokens },
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/190`,
    pullRequestMerged: true,
  }),
  issueSummary(12, 'Document the webhook retry policy', {
    state: 'completed',
    stage: 'done',
    startedAt: minutesAgo(2000),
    enteredStateAt: minutesAgo(1900),
    runStats: finishedRun,
    repositoryId: SECOND_REPOSITORY_ID,
    repositorySlug: SECOND_REPOSITORY_SLUG,
    url: `https://github.com/${SECOND_REPOSITORY_SLUG}/issues/112`,
    pullRequestUrl: `https://github.com/${SECOND_REPOSITORY_SLUG}/pull/31`,
    pullRequestMerged: true,
  }),
  issueSummary(13, 'Drop the retired export endpoint', {
    state: 'completed',
    stage: 'done',
    startedAt: minutesAgo(2600),
    enteredStateAt: minutesAgo(2500),
    runStats: finishedRun,
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/185`,
    pullRequestMerged: false,
  }),
];

export const ISSUE_WITH_ACTIONS_DETAIL: Schemas['IssueDetail'] = {
  id: issueWithActions.id,
  issueNumber: issueWithActions.issueNumber,
  title: issueWithActions.title,
  state: issueWithActions.state,
  repositorySlug: issueWithActions.repositorySlug,
  detectedAt: issueWithActions.detectedAt,
  url: issueWithActions.url,
  author: 'operator',
  labels: ['foundry'],
  stateDetails: {
    workerRunId: null,
    branchName: null,
    feedbackCutoffAt: null,
    failureReason: 'Triage could not read the issue body.',
    failedAt: minutesAgo(12),
    completedAt: null,
    blockedBy: null,
    transientRetry: null,
  },
  kind: { source: 'labelled', kind: 'feature', conflictingTriageKind: null },
  triage: null,
  clarifications: [],
  runKind: null,
  implementDemand: null,
  demandReason: null,
  demandEscalated: false,
  summary: issueWithActions,
  revertedFileOffers: [],
  revertedFileRestore: null,
  checksRun: null,
};

const AWAITING_INPUT_ISSUE_ID = 'mock-issue-2';

const QUESTION: Schemas['InputQuestion'] = {
  $type: 'structured',
  question: 'Should renaming a repository keep its poll history?',
  problem: 'A rename changes the slug the poll history is keyed on.',
  impact: 'Dropping the history resets the polling state for the repository.',
  options: ['Keep the history under the new slug', 'Start a fresh history'],
  recommendedOption: 'a',
  recommendationReason: 'Operators expect a rename to change only the name.',
  evidence: ['src/Modules/Monitoring/RepositoryPoller.cs keys polling state by repository id'],
};

function awaitingInputDetail(summary: Schemas['IssueSummary']): Schemas['IssueDetail'] {
  return {
    ...issueDetailFor(summary),
    stateDetails: {
      ...ISSUE_WITH_ACTIONS_DETAIL.stateDetails!,
      failureReason: null,
      failedAt: null,
      awaitingInput: {
        questions: [QUESTION],
        postStatus: 'posted',
        postedAt: minutesAgo(40),
        commentUrl: `${summary.url}#issuecomment-1001`,
        postFailureReason: null,
        nextPostAttemptAt: null,
        resumeTarget: 'triage',
        reminderSentAt: null,
        reminderDueAt: null,
      },
    },
    clarifications: [{
      questions: [QUESTION],
      input: null,
      askedAt: minutesAgo(40),
      answeredAt: null,
      decisions: [],
      feedback: null,
    }],
  };
}

/** The Timeline of a fixture issue: the one awaiting an answer shows its open question round, the rest are empty. */
export function timelineFor(summary: Schemas['IssueSummary']): Schemas['IssueTimeline'] {
  if (summary.id !== AWAITING_INPUT_ISSUE_ID) {
    return EMPTY_TIMELINE;
  }
  return {
    ...EMPTY_TIMELINE,
    rounds: [{
      number: 1,
      cause: 'first_run',
      startedAt: minutesAgo(90),
      endedAt: null,
      runCount: 0,
      totalCostUsd: 0,
      current: true,
      unrecorded: false,
      entries: [{
        kind: 'person',
        at: minutesAgo(40),
        action: 'question',
        actor: null,
        state: 'awaiting_input',
        cause: null,
        question: { questions: [QUESTION], askedAt: minutesAgo(40), answeredAt: null, input: null },
        feedback: null,
        decisions: [],
      }],
    }],
  };
}

/** The detail page of a fixture issue: the one with actions or a question has its own, the rest show their summary. */
export function detailFor(summary: Schemas['IssueSummary']): Schemas['IssueDetail'] {
  if (summary.id === ISSUE_WITH_ACTIONS_DETAIL.id) {
    return ISSUE_WITH_ACTIONS_DETAIL;
  }
  return summary.id === AWAITING_INPUT_ISSUE_ID ? awaitingInputDetail(summary) : issueDetailFor(summary);
}

/** Detail pages for the other fixture issues: their summary with no state details. */
export function issueDetailFor(summary: Schemas['IssueSummary']): Schemas['IssueDetail'] {
  return {
    ...ISSUE_WITH_ACTIONS_DETAIL,
    id: summary.id,
    issueNumber: summary.issueNumber,
    title: summary.title,
    state: summary.state,
    detectedAt: summary.detectedAt,
    url: summary.url,
    stateDetails: null,
    summary,
  };
}

export const EMPTY_TIMELINE: Schemas['IssueTimeline'] = {
  rounds: [],
  recordedSince: minutesAgo(180),
  timeBuckets: null,
  focusRunId: null,
};

export const SETTINGS: Schemas['GlobalSettingsSummary'] = {
  maxConcurrent: 2,
  timeoutMinutes: 60,
  probeIntervalMinutes: 15,
  pollIntervalSeconds: 60,
  usageLimitResetsAt: null,
  isDispatchPaused: false,
  autoResumeOnUsageReset: true,
  imageTag: 'foundry-worker:latest',
  buildEnabled: true,
  nestedDockerEnabled: false,
  imageBuildStatus: 'Idle',
  lastImageBuildError: null,
  hasUsableImage: true,
  nextRetryAt: null,
  attempt: 0,
  allowedProviderHosts: [],
  memoryLimitMb: 4096,
  cpuLimit: 2,
  pidsLimit: 512,
  additionalDenyRules: [],
  pausedHosts: [],
  webhookPort: 8081,
  webhookPublicBaseUrl: 'https://foundry.example.com',
  backstopIntervalMinutes: 15,
  awaitingInputReminderDelayHours: 72,
  selfImprovementEnabled: true,
};

export const CLAUDE_ACCOUNT: Schemas['ClaudeAccountSummary'] = {
  accountId: 'mock-claude-account',
  authMode: 'oauth',
  oAuthStatus: 'Present',
  apiKeyStatus: 'NotConfigured',
  subscriptionType: 'max',
  oAuthAccountEmail: 'operator@example.com',
  oAuthAccountOrgName: 'Example',
  nextProbeAt: minutesAhead(15),
};

/** One account, so the setup guard lets the dashboard through. */
export const ACCOUNTS: readonly Schemas['CredentialSummary'][] = [
  {
    id: ACCOUNT_ID,
    name: 'Acme GitHub',
    providerType: 'GitHub',
    baseUrl: 'https://github.com',
    hasToken: true,
    tokenStatus: 'present',
    namespaces: ['acme'],
    tokenInvalidSince: null,
    tokenExpiry: { status: 'never', expiresAt: null },
    deniedRepositories: [],
    nonConformingToken: null,
  },
];

export const REPOSITORIES: readonly Schemas['RepositorySummary'][] = [
  {
    id: REPOSITORY_ID,
    slug: REPOSITORY_SLUG,
    accountId: ACCOUNT_ID,
    accountName: 'Acme GitHub',
    providerType: 'GitHub',
    pollIntervalSeconds: null,
    isActive: true,
    position: 0,
    maxConcurrentWorkers: 2,
    effectivePollIntervalSeconds: 60,
    pollIntervalIsDefault: true,
    lastPolledAt: minutesAgo(1),
    webhookStatus: 'not-configured',
    rebaseAfterRun: true,
    mergeWhenChecksPass: false,
    reviewPullRequests: true,
    personMergedPaths: [],
    branchRulesUnavailableOnPlan: false,
    eligibility: { status: 'eligible', violations: [], reason: null, warnings: [] },
  },
];

export const SYSTEM_STATUS: Schemas['SystemStatus'] = {
  dockerAvailable: true,
  invalidTokenAccountCount: 0,
  accountTokenMessage: null,
  expiringTokenAccountCount: 0,
  expiredTokenAccountCount: 0,
  accountTokenExpiryMessage: null,
  databaseBackupMessage: null,
  deadLetterCount: 0,
  deadLetterMessage: null,
};

export const USAGE: Schemas['UsageSnapshotResponse'] = {
  limits: [
    { kind: 'session', percent: 34, resetsAt: minutesAhead(140), modelDisplayName: null, severity: 'normal', isActive: true },
    { kind: 'weekly_all', percent: 61, resetsAt: minutesAhead(4000), modelDisplayName: null, severity: 'normal', isActive: true },
  ],
  extraUsage: null,
  capturedAt: minutesAgo(2),
  accountEmail: 'operator@example.com',
  lastRefreshFailedAt: null,
  source: null,
};

export const RATE_BUDGET: Schemas['RateBudgetSnapshot'] = { budgets: [] };

export const CAPACITY: Schemas['DispatchCapacity'] = { maxConcurrent: 2, occupiedSlots: 1, freeSlots: 1 };

export const RETROSPECTIVE_SCHEDULE: Schemas['RetrospectiveScheduleResponse'] = {
  lastAuditAt: null,
  running: false,
  nextDueAt: null,
  issuesFinishedSince: 2,
  waitingForQuietQueue: false,
  lastAudit: null,
};

export function problem(status: number, title: string): Schemas['ProblemDetails'] {
  return { type: null, title, status, detail: 'Served by the foundry-web mock mode.', instance: null };
}

const SUGGESTION_ORIGIN: Schemas['SuggestionOrigin'] = { role: 'retrospective', at: minutesAgo(1440), workerRunId: null, issueNumber: null };

function suggestion(n: number, title: string, summary: string, type: string): Schemas['SuggestionSummary'] {
  return {
    id: `00000000-0000-4000-8000-00000000050${n}`,
    title,
    state: 'open',
    stateReason: 'Raised by the retrospective',
    stateWorkerRunId: null,
    stateChangedAt: minutesAgo(1440),
    targetRepositoryId: null,
    targetName: 'Foundry',
    type,
    benefit: 3 + (n % 2),
    effort: 'M',
    confidence: 'high',
    sightings: n,
    reRaised: false,
    createdAt: minutesAgo(1440),
    summary,
    origin: SUGGESTION_ORIGIN,
    vettingFailure: null,
    versions: [],
  };
}

/** Three open suggestions: the list shows them and the header badge counts them. */
export const SUGGESTIONS: readonly Schemas['SuggestionSummary'][] = [
  suggestion(1, 'Cache the provider rate budget', 'Rate budget reads hit the provider on every poll.', 'refactor'),
  suggestion(2, 'Name the failing check on the Board row', 'Operators open each pull request to learn which check failed.', 'feature'),
  suggestion(3, 'Retry a dependency scan after a stalled restore', 'A stalled restore fails the whole scan with no retry.', 'bug'),
];

const DAY_MS = 86_400_000;
const WEEK_MS = 7 * DAY_MS;

/** Fixture values per series id, one entry per bucket counted back from the open bucket. */
const SERIES_VALUES: Readonly<Record<string, readonly number[]>> = {
  'issues.completed.by_outcome.merged': [1, 2, 0, 3, 1, 5, 2, 0, 1, 2, 4, 1],
  'issues.completed.by_outcome.closed': [0, 0, 1, 0, 0, 0, 1, 0, 0, 0, 0, 1],
};

function bucketStart(at: number, bucket: string): number {
  const day = Math.floor(at / DAY_MS) * DAY_MS;
  if (bucket !== 'week') {
    return day;
  }
  // The epoch day is a Thursday, so Monday sits three days before it.
  return day - ((((day / DAY_MS) + 3) % 7 + 7) % 7) * DAY_MS;
}

function seriesFor(id: string, bucket: string, from: number, to: number, empty: boolean): Schemas['GetMetricSeriesSeriesResponse'] {
  const values = SERIES_VALUES[id] ?? [];
  const step = bucket === 'week' ? WEEK_MS : DAY_MS;
  const last = bucketStart(to, bucket);
  const points: Schemas['GetMetricSeriesPointResponse'][] = [];
  if (!empty && values.length > 0) {
    for (let start = bucketStart(from, bucket); start <= last; start += step) {
      // Counted back from the open bucket, so the peak stays in range whatever the range length.
      const age = Math.round((last - start) / step);
      points.push({
        bucketStart: new Date(start).toISOString(),
        value: values[age] ?? 0,
        denominator: null,
        unknownCount: 0,
        noData: false,
        live: start === last,
        definition: null,
      });
    }
  }
  return {
    id,
    key: id.slice(id.lastIndexOf('.') + 1),
    repositoryId: null,
    repositorySlug: null,
    direction: 'none',
    definition: 'Issues that reached this outcome in the bucket.',
    points,
  };
}

/** Answers the requested ids as the real endpoint does: a `.*` id selects its family, a literal id with no fixture has no points. */
export function metricSeries(ids: readonly string[], bucket: string, from: number, to: number, empty: boolean): Schemas['GetMetricSeriesResponse'] {
  const series: Schemas['GetMetricSeriesSeriesResponse'][] = [];
  for (const id of ids) {
    if (id.endsWith('.*')) {
      const prefix = id.slice(0, -1);
      series.push(...Object.keys(SERIES_VALUES).filter((known) => known.startsWith(prefix)).map((known) => seriesFor(known, bucket, from, to, empty)));
    } else {
      series.push(seriesFor(id, bucket, from, to, empty));
    }
  }
  return { bucket, series };
}

/** The silent run of `mock-issue-3`: its last event was 11 minutes before the page load, a Bash tool in flight. */
export const MOCK_SILENT_AGENT_ACTIVITY: AgentActivity = {
  workerRunId: 'mock-run-3',
  issueId: 'mock-issue-3',
  role: 'implement',
  createdAt: minutesAgo(20),
  lastEventAt: minutesAgo(11),
  tasks: [],
  currentTask: null,
  completedTaskCount: 0,
  subagents: [],
  inFlightTool: { name: 'Bash', target: null },
  tokens: { inputTokens: 0, outputTokens: null },
  backgroundTasks: [],
};
