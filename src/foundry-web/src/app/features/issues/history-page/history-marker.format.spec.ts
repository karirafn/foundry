import { formatHistoryMarker } from './history-marker.format';

const NOW = new Date(2026, 11, 11, 15, 0);

describe('formatHistoryMarker', () => {
  it.each([
    [new Date(2026, 11, 11, 11, 42), 'today 11:42'],
    [new Date(2026, 11, 10, 9, 5), 'yesterday 09:05'],
    [new Date(2026, 11, 3, 14, 5), '3 Dec 14:05'],
    [new Date(2025, 11, 3, 14, 5), '3 Dec 2025'],
  ])('formats %s as %s', (at, expected) => {
    expect(formatHistoryMarker(at.toISOString(), NOW)).toBe(expected);
  });

  it('counts calendar days, not 24-hour spans', () => {
    expect(formatHistoryMarker(new Date(2026, 11, 10, 23, 59).toISOString(), new Date(2026, 11, 11, 0, 1))).toBe(
      'yesterday 23:59',
    );
  });
});
