import { SuggestionDetail, SuggestionListItem, SuggestionVersionItem } from '../suggestion.model';

export function buildVersion(overrides: Partial<SuggestionVersionItem> = {}): SuggestionVersionItem {
  return {
    round: 0,
    title: 'Cache the provider rate budget',
    summary: 'Rate budget reads hit the provider on every poll.',
    vetterReason: null,
    vettingRunId: null,
    createdAt: '2026-11-01T10:00:00Z',
    ...overrides,
  };
}

export function buildItem(overrides: Partial<SuggestionListItem> = {}): SuggestionListItem {
  return {
    id: 's-1',
    title: 'Cache the provider rate budget',
    summary: 'Rate budget reads hit the provider on every poll.',
    origin: {
      role: 'retrospective',
      at: '2026-11-01T10:00:00Z',
      workerRunId: 'run-1',
      issueNumber: null,
    },
    state: 'open',
    stateReason: 'Raised by the retrospective',
    stateChangedAt: '2026-11-01T10:00:00Z',
    targetRepositoryId: null,
    targetName: 'Foundry',
    type: 'refactor',
    benefit: 4,
    effort: 'M',
    confidence: 'high',
    sightings: 2,
    reRaised: false,
    createdAt: '2026-11-01T10:00:00Z',
    vettingFailure: null,
    stateWorkerRunId: null,
    versions: [buildVersion()],
    ...overrides,
  };
}

export function buildDetail(overrides: Partial<SuggestionDetail> = {}): SuggestionDetail {
  return {
    ...buildItem(),
    change: 'Cache the budget for one poll interval.',
    acceptanceCriteria: [
      'A poll reads the budget at most once',
      'The cache expires after the interval',
    ],
    files: ['src/Modules/Monitoring/RateBudget.cs'],
    revertOf: null,
    citedMetrics: [
      {
        label: 'Rate-limited polls',
        definition: 'Polls that hit the rate limit',
        value: 3,
        denominator: 120,
      },
      {
        label: 'Median poll latency (s)',
        definition: 'Median seconds per poll',
        value: 1.5,
        denominator: null,
      },
    ],
    sightingHistory: [
      {
        recordedAt: '2026-11-01T10:00:00Z',
        role: 'retrospective',
        workerRunId: 'run-1',
        counted: true,
      },
      { recordedAt: '2026-11-08T10:00:00Z', role: 'postmortem', workerRunId: null, counted: false },
    ],
    measurement: null,
    filedIssueUrl: null,
    ...overrides,
  };
}
