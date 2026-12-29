import { matchesResolvedFilters } from './resolved-filters';

const issue = { title: 'Retry the Webhook', issueNumber: 42, pullRequestMerged: true };

describe('matchesResolvedFilters', () => {
  it('matches everything when the search is blank and the outcome is All', () => {
    expect(matchesResolvedFilters(issue, '   ', 'all')).toBe(true);
  });

  it('matches a title containing the text, ignoring ASCII case', () => {
    expect(matchesResolvedFilters(issue, ' WEBHOOK ', 'all')).toBe(true);
    expect(matchesResolvedFilters(issue, 'missing', 'all')).toBe(false);
  });

  it('keeps the case of letters outside ASCII', () => {
    expect(matchesResolvedFilters({ ...issue, title: 'Ärger' }, 'ärger', 'all')).toBe(false);
    expect(matchesResolvedFilters({ ...issue, title: 'Ärger' }, 'Ärger', 'all')).toBe(true);
  });

  it('matches the issue number with or without one leading #', () => {
    expect(matchesResolvedFilters(issue, '42', 'all')).toBe(true);
    expect(matchesResolvedFilters(issue, '#42', 'all')).toBe(true);
    expect(matchesResolvedFilters(issue, '##42', 'all')).toBe(false);
  });

  it('treats text that is not plain digits as a title search only', () => {
    expect(matchesResolvedFilters(issue, '#42abc', 'all')).toBe(false);
    expect(matchesResolvedFilters(issue, '+42', 'all')).toBe(false);
    expect(matchesResolvedFilters(issue, '4 2', 'all')).toBe(false);
  });

  it('does not match a number above the Int32 range', () => {
    expect(matchesResolvedFilters({ ...issue, issueNumber: 2147483647 }, '2147483648', 'all')).toBe(false);
  });

  it('separates Merged from Closed by pullRequestMerged === true', () => {
    expect(matchesResolvedFilters(issue, '', 'merged')).toBe(true);
    expect(matchesResolvedFilters(issue, '', 'closed')).toBe(false);
    expect(matchesResolvedFilters({ ...issue, pullRequestMerged: false }, '', 'closed')).toBe(true);
    expect(matchesResolvedFilters({ ...issue, pullRequestMerged: null }, '', 'closed')).toBe(true);
    expect(matchesResolvedFilters({ ...issue, pullRequestMerged: false }, '', 'merged')).toBe(false);
  });
});
