import { SuggestionListItem, formatFigure, matchesFilters, stateParams } from './suggestion.model';

const ITEM: SuggestionListItem = {
  id: 's-1',
  title: 'Cache the provider rate budget',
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
