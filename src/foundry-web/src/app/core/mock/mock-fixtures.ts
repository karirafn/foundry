import { components } from '../../api/schema';

type Schemas = components['schemas'];

/** The issue whose page shows action buttons (Retry triage and Skip triage); the README names it. */
export const MOCK_ISSUE_WITH_ACTIONS_ID = 'mock-issue-1';

const ACCOUNT_ID = 'mock-account-1';
const REPOSITORY_ID = 'mock-repository-1';
const REPOSITORY_SLUG = 'acme/webhooks';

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
  }),
  issueSummary(3, 'Show queue position on the issue page', {
    state: 'in_progress',
    startedAt: minutesAgo(8),
    enteredStateAt: minutesAgo(8),
    holdsSlot: true,
  }),
  issueSummary(4, 'Cache provider rate-limit headers', {
    state: 'review',
    stage: 'review',
    startedAt: minutesAgo(95),
    enteredStateAt: minutesAgo(20),
    pullRequestUrl: `https://github.com/${REPOSITORY_SLUG}/pull/204`,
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

const finishedRun: Schemas['RunStats'] = {
  runCount: 2,
  durationMs: 1_260_000,
  numTurns: 84,
  totalCostUsd: 3.41,
  inputTokens: { total: 1_840_000, knownRunCount: 2, unknownRunCount: 0 },
  outputTokens: { total: 52_000, knownRunCount: 2, unknownRunCount: 0 },
};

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
    branchRulesUnavailableOnPlan: false,
  },
];

export const SYSTEM_STATUS: Schemas['SystemStatus'] = {
  dockerAvailable: true,
  invalidTokenAccountCount: 0,
  accountTokenMessage: null,
  expiringTokenAccountCount: 0,
  expiredTokenAccountCount: 0,
  accountTokenExpiryMessage: null,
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

/** No open suggestions, so the header's suggestion count stays hidden. */
export const NO_SUGGESTIONS: Schemas['ListSuggestionsResponse'] = { items: [], nextCursor: null, total: 0 };
