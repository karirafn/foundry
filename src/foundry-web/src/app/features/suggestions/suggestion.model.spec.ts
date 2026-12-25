import {
  STATE_FILTERS,
  SuggestionListItem,
  formatFigure,
  leadReason,
  matchesFilters,
  reworkCount,
  stateLabel,
  stateParams,
} from './suggestion.model';
import { buildVersion } from './testing/suggestion.fixture';

const ITEM: SuggestionListItem = {
  id: 's-1',
  title: 'Cache the provider rate budget',
  summary: 'Reads hit the provider on every poll.',
  origin: { role: 'retrospective', at: '2026-11-01T00:00:00Z', workerRunId: null, issueNumber: null },
  state: 'open',
  stateReason: '',
  stateChangedAt: '2026-11-01T00:00:00Z',
  targetRepositoryId: null,
  targetName: 'Foundry',
  type: 'refactor',
  benefit: 4,
  effort: 'M',
  confidence: 'high',
  sightings: 2,
  reRaised: false,
  createdAt: '2026-11-01T00:00:00Z',
  vettingFailure: null,
  stateWorkerRunId: null,
  versions: [],
};

describe('suggestion model', () => {
  it.each([
    ['all', []],
    ['open', ['open']],
    ['withdrawn_stale', ['withdrawn', 'stale']],
  ] as const)('sends the states of the %s filter', (filter, states) => {
    // Assert
    expect(stateParams(filter)).toEqual(states);
  });

  it('offers the Vetting filter right after Open and sends the vetting token', () => {
    // Act
    const values = STATE_FILTERS.map((f) => f.value);

    // Assert
    expect(values.indexOf('vetting')).toBe(values.indexOf('open') + 1);
    expect(STATE_FILTERS.find((f) => f.value === 'vetting')?.label).toBe('Vetting');
    expect(stateParams('vetting')).toEqual(['vetting']);
  });

  it('matches a vetting item to the Vetting filter only', () => {
    // Arrange
    const vetting: SuggestionListItem = { ...ITEM, state: 'vetting' };

    // Assert
    expect(matchesFilters(vetting, 'vetting', 'all')).toBe(true);
    expect(matchesFilters(vetting, 'open', 'all')).toBe(false);
  });

  it('labels a known state and falls back to the raw token for an unknown one', () => {
    // Assert
    expect(stateLabel('vetting')).toBe('Vetting');
    expect(stateLabel('on_hold')).toBe('on_hold');
  });

  it.each([
    [[], 0],
    [[0], 0],
    [[0, 1, 2], 2],
  ] as const)('counts the reworks of versions with rounds %j as %i', (rounds, count) => {
    // Arrange
    const item: SuggestionListItem = { ...ITEM, versions: rounds.map((round) => buildVersion({ round })) };

    // Assert
    expect(reworkCount(item)).toBe(count);
  });

  it('matches withdrawn and stale items to the Withdrawn / Stale view only', () => {
    // Arrange
    const stale: SuggestionListItem = { ...ITEM, state: 'stale' };

    // Assert
    expect(matchesFilters(stale, 'withdrawn_stale', 'all')).toBe(true);
    expect(matchesFilters(stale, 'open', 'all')).toBe(false);
    expect(matchesFilters(stale, 'all', 'all')).toBe(true);
  });

  it('matches Foundry by a null target and a repository by its id', () => {
    // Arrange
    const repoItem: SuggestionListItem = {
      ...ITEM,
      targetRepositoryId: 'repo-1',
      targetName: 'acme/api',
    };

    // Assert
    expect(matchesFilters(ITEM, 'all', 'foundry')).toBe(true);
    expect(matchesFilters(repoItem, 'all', 'foundry')).toBe(false);
    expect(matchesFilters(repoItem, 'all', 'repo-1')).toBe(true);
    expect(matchesFilters(repoItem, 'all', 'repo-2')).toBe(false);
  });

  it('formats a figure with and without its denominator', () => {
    // Assert
    expect(formatFigure(3, 12)).toBe('3 / 12');
    expect(formatFigure(0.25, null)).toBe('0.25');
    expect(formatFigure(null, 12)).toBe('—');
  });
});

describe('leadReason', () => {
  const other: SuggestionListItem = { ...ITEM, id: 's-2' };

  it('is null without a second item', () => {
    expect(leadReason(ITEM, null)).toBeNull();
  });

  it('names the benefit when it differs', () => {
    expect(leadReason({ ...ITEM, benefit: 5 }, other)).toBe('Highest benefit (5/5)');
  });

  it('names the sightings when benefit ties', () => {
    expect(leadReason({ ...ITEM, sightings: 4 }, other)).toBe('Seen most often (4 runs)');
  });

  it('uses the singular for one run', () => {
    expect(leadReason({ ...ITEM, sightings: 1 }, { ...other, sightings: 0 })).toBe(
      'Seen most often (1 run)',
    );
  });

  it('names the effort when benefit and sightings tie', () => {
    expect(leadReason({ ...ITEM, effort: 'S' }, other)).toBe('Smallest effort (S)');
  });

  it('says raised first when every ranking key ties', () => {
    expect(leadReason(ITEM, other)).toBe('Raised first');
  });

  it('says raised first when only age differs and first is older', () => {
    expect(leadReason(ITEM, { ...other, createdAt: '2026-11-02T00:00:00Z' })).toBe('Raised first');
  });

  it('is null when first loses on the deciding key', () => {
    expect(leadReason({ ...ITEM, benefit: 2 }, other)).toBeNull();
    expect(leadReason({ ...ITEM, sightings: 1 }, other)).toBeNull();
    expect(leadReason({ ...ITEM, effort: 'L' }, other)).toBeNull();
    expect(leadReason({ ...ITEM, createdAt: '2026-11-03T00:00:00Z' }, other)).toBeNull();
  });
});
