import { ImprovementWaitInput, improvementWaitReason } from './improvement-wait-reason';

const NOW = Date.parse('2026-12-07T12:00:00');
const FUTURE = new Date(2026, 11, 7, 14, 5).toISOString();
const PAST = new Date(2026, 11, 7, 9, 5).toISOString();

function input(overrides: Partial<ImprovementWaitInput> = {}): ImprovementWaitInput {
  return {
    selfImprovementEnabled: true,
    dispatchPaused: false,
    usageLimitResetsAt: null,
    pausedHosts: [],
    sourceHost: null,
    waitingSince: null,
    now: NOW,
    ...overrides,
  };
}

const HOST = [{ host: 'GitHub.com', pausedAt: PAST, nextProbeAt: FUTURE, probeAttempts: 1 }];

describe('improvementWaitReason', () => {
  it('names Self-improvement being off', () => {
    expect(improvementWaitReason(input({ selfImprovementEnabled: false }))).toBe('Waiting: Self-improvement is off');
  });

  it('does not name Self-improvement while the settings load', () => {
    expect(improvementWaitReason(input({ selfImprovementEnabled: null }))).toBe('Waiting for a free slot');
  });

  it('names a paused dispatch', () => {
    expect(improvementWaitReason(input({ dispatchPaused: true }))).toBe('Waiting: Dispatch is paused');
  });

  it('names a usage limit with its local resume time', () => {
    expect(improvementWaitReason(input({ usageLimitResetsAt: FUTURE }))).toBe('Waiting: Usage limit · resumes 14:05');
  });

  it('ignores a usage limit time in the past', () => {
    expect(improvementWaitReason(input({ usageLimitResetsAt: PAST }))).toBe('Waiting for a free slot');
  });

  it('names a paused source host', () => {
    expect(improvementWaitReason(input({ sourceHost: 'GitHub.com', pausedHosts: HOST }))).toBe(
      'Waiting: GitHub.com is paused',
    );
  });

  it('matches the source host ignoring case', () => {
    expect(improvementWaitReason(input({ sourceHost: 'github.COM', pausedHosts: HOST }))).toBe(
      'Waiting: GitHub.com is paused',
    );
  });

  it('ignores paused hosts when there is no source host', () => {
    expect(improvementWaitReason(input({ pausedHosts: HOST }))).toBe('Waiting for a free slot');
  });

  it('reads waiting for a free slot with the time waited', () => {
    expect(improvementWaitReason(input({ waitingSince: '2026-12-07T11:52:00' }))).toBe('Waiting for a free slot · 8m');
  });

  it('reads waiting for a free slot with no time without waitingSince', () => {
    expect(improvementWaitReason(input())).toBe('Waiting for a free slot');
  });

  it('puts Self-improvement before dispatch pause, before usage limit, before host pause', () => {
    const all = input({
      selfImprovementEnabled: false,
      dispatchPaused: true,
      usageLimitResetsAt: FUTURE,
      sourceHost: 'github.com',
      pausedHosts: HOST,
    });
    expect(improvementWaitReason(all)).toBe('Waiting: Self-improvement is off');
    expect(improvementWaitReason({ ...all, selfImprovementEnabled: true })).toBe('Waiting: Dispatch is paused');
    expect(improvementWaitReason({ ...all, selfImprovementEnabled: true, dispatchPaused: false })).toBe(
      'Waiting: Usage limit · resumes 14:05',
    );
    expect(
      improvementWaitReason({ ...all, selfImprovementEnabled: true, dispatchPaused: false, usageLimitResetsAt: null }),
    ).toBe('Waiting: GitHub.com is paused');
  });
});
