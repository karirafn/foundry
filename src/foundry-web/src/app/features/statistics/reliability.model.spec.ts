import { buildReliabilityCards } from './reliability.model';
import { SeriesSet, planRange } from './statistics.model';
import { series } from './testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');
const plan = planRange('12w', NOW);
const [first, second, third] = plan.range;

function cards(wire: ReturnType<typeof series>[], range: readonly number[] = plan.range, bucket: 'day' | 'week' = 'week') {
  return buildReliabilityCards(SeriesSet.fromResponse({ bucket, series: wire }), range, bucket);
}

describe('buildReliabilityCards', () => {
  it('plots the run failure rate as each bucket value over its denominator, with gaps for no data', () => {
    const { failureRate, failureRateTable } = cards([
      series('workers.failure_rate', [
        { start: first, value: 2, denominator: 20 },
        { start: second, noData: true },
      ]),
    ]);

    expect(failureRate.points.slice(0, 3).map((p) => p.values)).toEqual([[0.1], [null], [null]]);
    expect(failureRateTable.rows[0].cells).toEqual(['10.0%', '20']);
    expect(failureRateTable.rows[1].cells).toEqual(['no data', 'no data']);
  });

  it('sums failure categories across roles and ranks them over the range', () => {
    const { failuresByCategory, failuresByCategoryTable } = cards([
      series('workers.failures.implement.non_zero_exit', [
        { start: first, value: 2, denominator: 10 },
        { start: second, value: 1, denominator: 10 },
      ]),
      series('workers.failures.review.non_zero_exit', [{ start: first, value: 1, denominator: 4 }]),
      series('workers.failures.review.verdict_invalid', [{ start: first, value: 5, denominator: 4 }]),
    ]);

    expect(failuresByCategory.bars.map((b) => [b.label, b.value])).toEqual([
      ['Verdict invalid', 5],
      ['Non zero exit', 4],
    ]);
    expect(failuresByCategoryTable.rows.map((r) => [r.label, ...r.cells])).toEqual([
      ['Verdict invalid', '5'],
      ['Non zero exit', '4'],
    ]);
  });

  it('draws the seven most frequent categories and folds the rest into Other, while the table lists every one', () => {
    const categories = ['a', 'b', 'c', 'd', 'e', 'f', 'g', 'h', 'i'];
    const { failuresByCategory, failuresByCategoryTable } = cards(
      categories.map((category, i) =>
        series(`workers.failures.implement.${category}`, [{ start: first, value: 20 - i, denominator: 100 }]),
      ),
    );

    expect(failuresByCategory.bars.map((b) => [b.label, b.value])).toEqual([
      ['A', 20],
      ['B', 19],
      ['C', 18],
      ['D', 17],
      ['E', 16],
      ['F', 15],
      ['G', 14],
      ['Other', 13 + 12],
    ]);
    expect(failuresByCategoryTable.rows.map((r) => r.label)).toEqual(['A', 'B', 'C', 'D', 'E', 'F', 'G', 'H', 'I']);
  });

  it('draws no Other bar when there are seven categories or fewer', () => {
    const { failuresByCategory } = cards(
      ['a', 'b', 'c', 'd', 'e', 'f', 'g'].map((category) =>
        series(`workers.failures.implement.${category}`, [{ start: first, value: 1, denominator: 10 }]),
      ),
    );

    expect(failuresByCategory.bars.map((b) => b.label)).not.toContain('Other');
    expect(failuresByCategory.bars).toHaveLength(7);
  });

  it('divides each role failures by that role runs from its verdicts, including buckets with no failure', () => {
    const { failuresByRole, failuresByRoleTable } = cards([
      series('workers.failures.implement.non_zero_exit', [{ start: first, value: 2, denominator: 10 }]),
      series('workers.failures.implement.container_error', [{ start: first, value: 1, denominator: 10 }]),
      series('workers.verdicts.implement.done', [
        { start: first, value: 7, denominator: 10 },
        { start: second, value: 10, denominator: 10 },
      ]),
      series('workers.verdicts.implement.none', [
        { start: first, value: 0, denominator: 10 },
        { start: second, value: 0, denominator: 10 },
      ]),
      series('workers.failures.retrospective.provider_error', [{ start: third, value: 1, denominator: 2 }]),
      series('workers.verdicts.retrospective.done', [{ start: third, value: 1, denominator: 2 }]),
      series('workers.verdicts.review.done', [{ start: first, value: 8, denominator: 8 }]),
    ]);

    expect(failuresByRole.bars.map((b) => [b.label, b.value, b.smallSample])).toEqual([
      ['Audit', 0.5, true],
      ['Implement', 3 / 20, false],
      ['Review', 0, false],
    ]);
    expect(failuresByRoleTable.columns).toEqual(['Failed share', 'Failed runs', 'Runs']);
    expect(failuresByRoleTable.rows.map((r) => [r.label, ...r.cells])).toEqual([
      ['Audit', '50.0%', '1', '2'],
      ['Implement', '15.0%', '3', '20'],
      ['Review', '0.0%', '0', '8'],
    ]);
  });

  it('shows no category or role bars when the range had no failed run', () => {
    const { failuresByCategory, failuresByRole } = cards([
      series('workers.verdicts.implement.done', [{ start: first, value: 7, denominator: 7 }]),
    ]);

    expect(failuresByCategory.bars).toEqual([]);
    expect(failuresByRole.bars).toEqual([]);
  });

  it('stacks pause hours by reason in a fixed colour order and clamps each to the bucket length', () => {
    const { pausedHours, pausedHoursTable } = cards([
      series('workers.dispatch_paused_hours.by_reason.host', [{ start: first, value: 200 }]),
      series('workers.dispatch_paused_hours.by_reason.operator', [{ start: first, value: -3 }]),
      series('workers.dispatch_paused_hours.by_reason.usage_limit', [{ start: first, value: 4.5 }]),
      series('workers.dispatch_paused_hours.by_reason.package_proxy', [{ start: first, value: 1 }]),
    ]);

    expect(pausedHours.series.map((s) => [s.key, s.color])).toEqual([
      ['operator', 'var(--fd-series-1)'],
      ['usage_limit', 'var(--fd-series-2)'],
      ['host', 'var(--fd-series-3)'],
      ['package_proxy', 'var(--fd-series-4)'],
    ]);
    expect(pausedHours.points[0].values).toEqual([0, 4.5, 168, 1]);
    expect(pausedHoursTable.columns).toEqual(['Operator', 'Usage limit', 'Host', 'Package proxy']);
    expect(pausedHoursTable.rows[0].cells).toEqual(['0 h', '4.5 h', '168 h', '1 h']);
  });

  it('clamps pause hours to a day at daily buckets and leaves a no-data bucket as a gap', () => {
    const daily = planRange('4w', NOW);
    const { pausedHours, pausedHoursTable } = cards(
      [
        series('workers.dispatch_paused_hours.by_reason.operator', [
          { start: daily.range[0], value: 30 },
          { start: daily.range[1], noData: true },
        ]),
      ],
      daily.range,
      'day',
    );

    expect(pausedHours.points[0].values[0]).toBe(24);
    expect(pausedHours.points[1].values).toEqual([null, null, null, null]);
    expect(pausedHoursTable.rows[1].cells).toEqual(['no data', 'no data', 'no data', 'no data']);
  });

  it('plots the share of runs with a failed tool call from the all-tools figure', () => {
    const { toolErrors } = cards([
      series('workers.tool_errors.runs_with_failed_call.all', [
        { start: first, value: 3, denominator: 12, unknownCount: 1 },
        { start: second, value: 0, denominator: 10 },
      ]),
      series('workers.tool_errors.runs_with_failed_call.Bash', [{ start: first, value: 3, denominator: 12 }]),
    ]);

    expect(toolErrors.points.slice(0, 3).map((p) => p.values)).toEqual([[0.25], [0], [null]]);
    expect(toolErrors.points[0].unknown).toBe(1);
  });

  it('reads the dead-letter count from the newest stored point, whatever the range', () => {
    const before = plan.previous![0];
    const { deadLetters } = cards([
      series('improvement.outbox_dead_letters', [
        { start: before, value: 9 },
        { start: first, value: 2 },
        { start: third, noData: true },
      ]),
    ]);

    expect(deadLetters).toEqual({ count: 2, tone: 'warning' });
  });

  it('gives no dead letters the neutral tone and a missing figure no count', () => {
    const none = cards([series('improvement.outbox_dead_letters', [{ start: first, value: 0 }])]);
    const missing = cards([]);

    expect(none.deadLetters).toEqual({ count: 0, tone: 'neutral' });
    expect(missing.deadLetters).toEqual({ count: null, tone: 'neutral' });
  });
});
