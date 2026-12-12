import {
  SeriesSet,
  planRange,
  rangeCaption,
  shareOver,
  startOfIsoWeek,
  sumOver,
  trimLeadingEmpty,
} from './statistics.model';
import { series } from './testing/series.fixture';

// Friday 2026-12-11 15:30 UTC; its ISO week starts Monday 2026-12-07.
const NOW = new Date('2026-12-11T15:30:00Z');
const DAY = 86_400_000;
const WEEK = 7 * DAY;
const MONDAY = Date.parse('2026-12-07T00:00:00Z');
const TODAY = Date.parse('2026-12-11T00:00:00Z');

describe('planRange', () => {
  it('reads 4 weeks as 28 days up to today, compared with the 28 days before', () => {
    // Act
    const plan = planRange('4w', NOW);

    // Assert
    expect(plan.bucket).toBe('day');
    expect(plan.from.getTime()).toBe(TODAY - 55 * DAY);
    expect(plan.to).toBe(NOW);
    expect(plan.range).toHaveLength(28);
    expect(plan.range[27]).toBe(TODAY);
    expect(plan.previous).toHaveLength(28);
    expect(plan.previous?.[27]).toBe(TODAY - 28 * DAY);
  });

  it.each([
    ['12w', 12],
    ['26w', 26],
  ] as const)('reads %s as weeks up to the current one, compared with as many before', (preset, weeks) => {
    // Act
    const plan = planRange(preset, NOW);

    // Assert
    expect(plan.bucket).toBe('week');
    expect(plan.from.getTime()).toBe(MONDAY - (2 * weeks - 1) * WEEK);
    expect(plan.range).toHaveLength(weeks);
    expect(plan.range[weeks - 1]).toBe(MONDAY);
    expect(plan.previous?.[0]).toBe(plan.from.getTime());
    expect(plan.previous?.[weeks - 1]).toBe(plan.range[0] - WEEK);
  });

  it('reads All as the 260 weeks the endpoint allows, with no comparison', () => {
    // Act
    const plan = planRange('all', NOW);

    // Assert
    expect(plan.bucket).toBe('week');
    expect(plan.from.getTime()).toBe(NOW.getTime() - 259 * WEEK);
    expect(plan.previous).toBeNull();
    expect(plan.range).toHaveLength(260);
    expect(plan.range[0]).toBe(startOfIsoWeek(plan.from.getTime()));
    expect(plan.range[259]).toBe(MONDAY);
  });

  it('starts an ISO week on Monday when today is Sunday', () => {
    // Act
    const start = startOfIsoWeek(Date.parse('2026-12-13T23:59:00Z'));

    // Assert
    expect(start).toBe(MONDAY);
  });
});

describe('rangeCaption', () => {
  it.each([
    ['4w', 'Daily · vs the 4 weeks before'],
    ['12w', 'Weekly · vs the 12 weeks before'],
    ['26w', 'Weekly · vs the 26 weeks before'],
    ['all', 'Weekly · no comparison'],
  ] as const)('states the bucket and comparison of %s', (preset, caption) => {
    expect(rangeCaption(planRange(preset, NOW))).toBe(caption);
  });
});

describe('range totals', () => {
  const starts = [MONDAY - WEEK, MONDAY];

  it('sums the values of the points that have data, across a family', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [
        series('workers.cost.by_role.implement', [{ start: starts[0], value: 2 }, { start: starts[1], value: 3 }]),
        series('workers.cost.by_role.review', [{ start: starts[0], noData: true }, { start: starts[1], value: 1.5 }]),
      ],
    });

    // Act
    const total = sumOver(set.family('workers.cost.by_role'), starts);

    // Assert
    expect(total).toBe(6.5);
  });

  it('is no data, not zero, when every point is no data or missing', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [series('workers.cost.by_role.implement', [{ start: starts[0], noData: true }])],
    });

    // Act
    const total = sumOver(set.family('workers.cost.by_role'), starts);

    // Assert
    expect(total).toBeNull();
  });

  it('weights a rate by its denominators', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [
        series('workers.failure_rate', [
          { start: starts[0], value: 1, denominator: 10 },
          { start: starts[1], value: 9, denominator: 10 },
        ]),
      ],
    });

    // Act
    const share = shareOver(set.get('workers.failure_rate'), starts);

    // Assert
    expect(share).toBe(0.5);
  });

  it('leaves a rate as no data when no point has a denominator', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [series('workers.failure_rate', [{ start: starts[0], value: 0, denominator: 0 }])],
    });

    // Act
    const share = shareOver(set.get('workers.failure_rate'), starts);

    // Assert
    expect(share).toBeNull();
  });

  it('reads a numeric string as its number', () => {
    // Arrange
    const wire = series('workers.cost.by_role.implement', [{ start: starts[0], value: 1 }]);
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [{ ...wire, points: [{ ...wire.points[0], value: '2.25' }] }],
    });

    // Act
    const total = sumOver(set.family('workers.cost.by_role'), starts);

    // Assert
    expect(total).toBe(2.25);
  });

  it('selects a family by its exact prefix, not deeper ids', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [
        series('issues.checks_pass.first_push', []),
        series('issues.checks_pass.first_push.0b9c', []),
        series('workers.tokens.input.by_role.implement', []),
      ],
    });

    // Act
    const ids = set.family('workers.tokens.input.by_role').map((s) => s.id);

    // Assert
    expect(ids).toEqual(['workers.tokens.input.by_role.implement']);
    expect(set.get('issues.checks_pass.first_push')?.id).toBe('issues.checks_pass.first_push');
  });

  it('drops the leading buckets no series has data in', () => {
    // Arrange
    const set = SeriesSet.fromResponse({
      bucket: 'week',
      series: [series('workers.failure_rate', [{ start: MONDAY, value: 1, denominator: 2 }])],
    });

    // Act
    const trimmed = trimLeadingEmpty(set.series, [MONDAY - 2 * WEEK, MONDAY - WEEK, MONDAY]);

    // Assert
    expect(trimmed).toEqual([MONDAY]);
  });
});
