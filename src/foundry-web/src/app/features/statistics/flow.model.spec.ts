import { buildFlowCards } from './flow.model';
import { formatBucketShort, formatDuration } from './statistics.format';
import { SeriesSet, planRange, weeklyRange } from './statistics.model';
import { series } from './testing/series.fixture';

const NOW = new Date('2026-12-11T15:30:00Z');
const plan = planRange('12w', NOW);
const [first, second] = plan.range;
const last = plan.range[11];
const beforeLast = plan.range[10];

function cards(wire: ReturnType<typeof series>[]) {
  const set = SeriesSet.fromResponse({ bucket: 'week', series: wire });
  return buildFlowCards(set, plan.range, 'week', { set, range: plan.range });
}

describe('buildFlowCards', () => {
  it('colours Merged green-teal and Closed grey, and counts whole numbers', () => {
    const { finished } = cards([series('issues.completed.by_outcome.merged', [{ start: first, value: 3 }])]);

    expect(finished.series.map((s) => s.color)).toEqual(['var(--fd-series-2)', 'var(--fd-graphic-muted)']);
    expect(finished.wholeNumbers).toBe(true);
  });

  it('stacks finished issues by outcome with a gap for no data', () => {
    const { finished, finishedTable } = cards([
      series('issues.completed.by_outcome.merged', [{ start: first, value: 3 }]),
      series('issues.completed.by_outcome.closed', [{ start: first, value: 1 }]),
    ]);

    expect(finished.series.map((s) => s.label)).toEqual(['Merged', 'Closed']);
    expect(finished.points[0].values).toEqual([3, 1]);
    expect(finished.points[1].values).toEqual([null, null]);
    expect(finishedTable.rows[0].cells).toEqual(['3', '1', '4']);
    expect(finishedTable.rows[1].cells).toEqual(['no data', 'no data', 'no data']);
  });

  it('draws p50 and p90 as two lines and shows no data, never 0, in the table', () => {
    const { startToFinish, startToFinishTable } = cards([
      series('issues.start_to_finish.p50', [{ start: first, value: 3600, denominator: 4 }]),
      series('issues.start_to_finish.p90', [{ start: first, value: 7200, denominator: 4 }]),
    ]);

    expect(startToFinish.points[0].values).toEqual([3600, 7200]);
    expect(startToFinish.points[1].values).toEqual([null, null]);
    expect(startToFinishTable.rows[0].cells).toEqual(['1h', '2h', '4']);
    expect(startToFinishTable.rows[1].cells).toEqual(['no data', 'no data', 'no data']);
  });

  it('ranks each queue by its latest finished week and never combines weeks', () => {
    const { waitByQueue, waitByQueueSubtitle } = cards([
      series('improvement.ready_wait.unpaused.p90.triage', [
        { start: first, value: 900, denominator: 2 },
        { start: second, value: 60, denominator: 2 },
      ]),
      series('improvement.ready_wait.unpaused.p90.implement', [{ start: beforeLast, value: 300, denominator: 1 }]),
      series('improvement.ready_wait.unpaused.p90.review', [{ start: last, value: 5000, denominator: 1, live: true }]),
    ]);

    expect(waitByQueue.bars.map((b) => [b.label, b.value])).toEqual([
      ['Implement', 300],
      ['Triage', 60],
    ]);
    expect(waitByQueueSubtitle).toBe(`p90 in the latest finished week with data (${formatBucketShort(beforeLast)})`);
  });

  it('omits a phase whose denominator is 0 and labels agent bars by role', () => {
    const { runPhases } = cards([
      series('workers.phases.claim.p50', [{ start: first, value: 5, denominator: 3 }]),
      series('workers.phases.settle.p50', [{ start: first, value: 9, denominator: 0 }]),
      series('workers.phases.agent.p50.implement', [{ start: first, value: 1200, denominator: 2 }]),
      series('workers.phases.publish.p50', [{ start: first, noData: true }]),
    ]);

    expect(runPhases.bars.map((b) => b.label)).toEqual(['Agent · Implement', 'Claim']);
  });

  it('reads the percentile cards from the weekly set when given one', () => {
    const daily = planRange('4w', NOW);
    const weekly = SeriesSet.fromResponse({
      bucket: 'week',
      series: [series('improvement.ready_wait.unpaused.p90.review', [{ start: weeklyRange(daily.range)[0], value: 42, denominator: 1 }])],
    });

    const { waitByQueue } = buildFlowCards(SeriesSet.fromResponse({ bucket: 'day', series: [] }), daily.range, 'day', {
      set: weekly,
      range: weeklyRange(daily.range),
    });

    expect(waitByQueue.bars.map((b) => b.value)).toEqual([42]);
  });

  it('draws slot use as slot-hours held over available slot-hours, with gaps', () => {
    // workers.slot_use carries the hours held as its value and MaxConcurrent x running hours as its denominator.
    const { slotUse, slotUseTable } = cards([
      series('workers.slot_use', [{ start: second, value: 12, denominator: 40 }]),
    ]);

    expect(slotUse.points[0].values).toEqual([null]);
    expect(slotUse.points[1].values).toEqual([0.3]);
    expect(slotUseTable.rows[0].cells).toEqual(['no data']);
    expect(slotUseTable.rows[1].cells).toEqual(['30.0%']);
  });
});

describe('formatDuration', () => {
  it.each([
    [45, '45s'],
    [720, '12m'],
    [12_000, '3h 20m'],
    [100_800, '1d 4h'],
    [null, 'no data'],
  ])('formats %s as %s', (seconds, text) => {
    expect(formatDuration(seconds)).toBe(text);
  });
});
