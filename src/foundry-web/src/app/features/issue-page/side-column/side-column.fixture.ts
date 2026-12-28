import { IssueDetail, IssueSummary } from '../../issues/issue.model';
import { IssueTimeline, TimelineTimeBuckets } from '../timeline/timeline.model';

export const SUMMARY = {
  id: 'f',
  issueNumber: 142,
  title: 'Add retry',
  state: 'review',
  repositorySlug: 'acme/api',
  detectedAt: '2026-01-01T00:00:00Z',
  url: 'https://github.com/acme/api/issues/142',
  providerType: 'github',
} as unknown as IssueSummary;

export function summaryWith(overrides: Record<string, unknown>): IssueSummary {
  return { ...SUMMARY, ...overrides } as IssueSummary;
}

/** A fresh issue: no run, no pull request, nothing blocking. */
export const FRESH_DETAIL = {
  id: 'f',
  issueNumber: 142,
  state: 'detected',
  author: '',
  labels: [],
  kind: null,
  triage: null,
  implementDemand: null,
  demandEscalated: false,
  demandReason: null,
  stateDetails: null,
} as unknown as IssueDetail;

export function detailWith(overrides: Record<string, unknown>): IssueDetail {
  return { ...FRESH_DETAIL, ...overrides } as IssueDetail;
}

const MIN = 60_000;

export const BUCKETS: TimelineTimeBuckets = {
  claudeWorking: 57 * MIN,
  foundryCode: 106 * MIN,
  waiting: 30_000,
  you: 4 * MIN,
  downtimeExcludedMs: 0,
};

export function timelineWith(timeBuckets: TimelineTimeBuckets | null): IssueTimeline {
  return {
    rounds: [
      {
        number: 2,
        cause: 'failed_checks',
        startedAt: '2026-01-01T02:00:00Z',
        endedAt: null,
        runCount: 1,
        totalCostUsd: 0,
        current: true,
        unrecorded: false,
        entries: [],
      },
      {
        number: 1,
        cause: 'first_run',
        startedAt: '2026-01-01T00:00:00Z',
        endedAt: '2026-01-01T02:00:00Z',
        runCount: 1,
        totalCostUsd: 0,
        current: false,
        unrecorded: false,
        entries: [],
      },
    ],
    recordedSince: null,
    timeBuckets,
    focusRunId: null,
  };
}
