import { ChartSeries, RankedBar, RankedChartData, SERIES_COLORS, TableData, TimeChartData } from './chart.model';
import { ROLES, kindLabel } from './spend.model';
import {
  NO_DATA_TEXT,
  formatBucket,
  formatCount,
  formatDuration,
  formatShare,
  withUnknown,
} from './statistics.format';
import {
  BucketKind,
  MetricSeries,
  SeriesSet,
  latestFinishedPoint,
  pointAt,
  sumOver,
  unknownOver,
  weeklyRange,
} from './statistics.model';

/** The weekly snapshots the percentile cards read, and the weeks they cover. */
export interface WeeklyInput {
  readonly set: SeriesSet;
  readonly range: readonly number[];
}

export interface FlowCards {
  readonly finished: TimeChartData;
  readonly finishedTable: TableData;
  readonly startToFinish: TimeChartData;
  readonly startToFinishTable: TableData;
  readonly waitByQueue: RankedChartData;
  readonly waitByQueueTable: TableData;
  readonly waitByQueueSubtitle: string;
  readonly slotUse: TimeChartData;
  readonly slotUseTable: TableData;
  readonly runPhases: RankedChartData;
  readonly runPhasesTable: TableData;
  readonly runPhasesSubtitle: string;
}

const OUTCOMES: readonly ChartSeries[] = [
  { key: 'merged', label: 'Merged', color: SERIES_COLORS[0] },
  { key: 'closed', label: 'Closed', color: SERIES_COLORS[1] },
];

function rowHeader(bucket: BucketKind): string {
  return bucket === 'day' ? 'Day' : 'Week';
}

function rowLabel(start: number, bucket: BucketKind, last: number): string {
  return formatBucket(start, bucket) + (start === last ? ' (so far)' : '');
}

function cell(value: number | null, format: (v: number | null) => string, unknown = 0): string {
  return value === null ? NO_DATA_TEXT : withUnknown(format(value), unknown);
}

function finished(set: SeriesSet, range: readonly number[], bucket: BucketKind): [TimeChartData, TableData] {
  const last = range[range.length - 1];
  const members = OUTCOMES.map((o) => set.get(`issues.completed.by_outcome.${o.key}`));
  const at = (m: MetricSeries | null, start: number): number | null => (m === null ? null : sumOver([m], [start]));
  const chart: TimeChartData = {
    bucket,
    series: OUTCOMES,
    points: range.map((start) => ({
      start,
      values: members.map((m) => at(m, start)),
      unknown: unknownOver(members.filter((m): m is MetricSeries => m !== null), [start]),
      live: start === last,
    })),
    format: (v) => formatCount(v),
    axisFormat: (v) => formatCount(v),
  };
  const table: TableData = {
    rowHeader: rowHeader(bucket),
    columns: ['Merged', 'Closed', 'Total'],
    rows: range.map((start) => {
      const values = members.map((m) => at(m, start));
      const total = values.some((v) => v !== null) ? values.reduce<number>((a, v) => a + (v ?? 0), 0) : null;
      return {
        label: rowLabel(start, bucket, last),
        cells: [...values.map((v) => cell(v, formatCount)), cell(total, formatCount)],
      };
    }),
  };
  return [chart, table];
}

function startToFinish(set: SeriesSet, weekly: WeeklyInput): [TimeChartData, TableData] {
  const range = weekly.range;
  const last = range[range.length - 1];
  const p50 = weekly.set.get('issues.start_to_finish.p50');
  const p90 = weekly.set.get('issues.start_to_finish.p90');
  const value = (s: MetricSeries | null, start: number): number | null => {
    const point = s === null ? null : pointAt(s, start);
    return point === null || point.noData ? null : point.value;
  };
  const unknown = (start: number): number =>
    Math.max(p50 === null ? 0 : pointAt(p50, start).unknownCount, p90 === null ? 0 : pointAt(p90, start).unknownCount);
  const chart: TimeChartData = {
    bucket: 'week',
    series: [
      { key: 'p50', label: 'p50', color: SERIES_COLORS[0] },
      { key: 'p90', label: 'p90', color: SERIES_COLORS[1] },
    ],
    points: range.map((start) => ({
      start,
      values: [value(p50, start), value(p90, start)],
      unknown: unknown(start),
      live: start === last,
    })),
    format: (v) => formatDuration(v),
    axisFormat: (v) => formatDuration(v),
  };
  const table: TableData = {
    rowHeader: 'Week',
    columns: ['p50', 'p90', 'Issues'],
    rows: range.map((start) => ({
      label: rowLabel(start, 'week', last),
      cells: [
        cell(value(p50, start), formatDuration, unknown(start)),
        cell(value(p90, start), formatDuration),
        cell(p50 === null ? null : pointAt(p50, start).denominator, formatCount),
      ],
    })),
  };
  return [chart, table];
}

function slotUse(set: SeriesSet, range: readonly number[], bucket: BucketKind): [TimeChartData, TableData] {
  const last = range[range.length - 1];
  const series = set.get('workers.slot_use');
  const value = (start: number): number | null => {
    const point = series === null ? null : pointAt(series, start);
    return point === null || point.noData ? null : point.value;
  };
  const unknown = (start: number): number => (series === null ? 0 : pointAt(series, start).unknownCount);
  const chart: TimeChartData = {
    bucket,
    series: [{ key: 'slot_use', label: 'Slot use', color: SERIES_COLORS[0] }],
    points: range.map((start) => ({ start, values: [value(start)], unknown: unknown(start), live: start === last })),
    format: (v) => formatShare(v),
    axisFormat: (v) => formatShare(v),
  };
  const table: TableData = {
    rowHeader: rowHeader(bucket),
    columns: ['Slot use'],
    rows: range.map((start) => ({
      label: rowLabel(start, bucket, last),
      cells: [cell(value(start), formatShare, unknown(start))],
    })),
  };
  return [chart, table];
}

interface Entry {
  readonly label: string;
  readonly series: MetricSeries;
}

/** One bar per entry from its latest finished week with data; an entry with none gets no bar. */
function latestWeekBars(
  entries: readonly Entry[],
  weeks: readonly number[],
  format: (v: number) => string,
): [RankedChartData, TableData, number | null] {
  const found = entries
    .map((e) => ({ label: e.label, key: e.series.id, point: latestFinishedPoint(e.series, weeks) }))
    .filter((e): e is { label: string; key: string; point: NonNullable<typeof e.point> } => e.point !== null);
  const bars: RankedBar[] = found
    .map((e) => ({ key: e.key, label: e.label, value: e.point.value as number, unknown: e.point.unknownCount }))
    .sort((a, b) => b.value - a.value || a.label.localeCompare(b.label));
  const week = new Map(found.map((e) => [e.key, e.point.start]));
  const denominator = new Map(found.map((e) => [e.key, e.point.denominator]));
  const table: TableData = {
    rowHeader: 'Entry',
    columns: ['Value', 'Week', 'Count'],
    rows: bars.map((bar) => ({
      label: bar.label,
      cells: [
        withUnknown(format(bar.value), bar.unknown),
        formatBucket(week.get(bar.key) as number, 'week'),
        cell(denominator.get(bar.key) ?? null, formatCount),
      ],
    })),
  };
  const latest = found.length === 0 ? null : Math.max(...found.map((e) => e.point.start));
  return [{ bars, format }, table, latest];
}

function weekSubtitle(prefix: string, latest: number | null): string {
  return latest === null ? prefix : `${prefix}; latest week ${formatBucket(latest, 'week')}`;
}

const QUEUES = ['triage', 'implement', 'review'];

function waitByQueue(weekly: WeeklyInput): [RankedChartData, TableData, string] {
  const entries = weekly.set
    .family('improvement.ready_wait.unpaused.p90')
    .filter((s) => QUEUES.includes(s.key))
    .map((series) => ({ label: kindLabel(series.key), series }));
  const [chart, table, latest] = latestWeekBars(entries, weekly.range, formatDuration);
  return [chart, table, weekSubtitle('p90 in the latest finished week with data', latest)];
}

const SINGLE_PHASES: readonly { readonly key: string; readonly label: string }[] = [
  { key: 'claim', label: 'Claim' },
  { key: 'start', label: 'Start' },
  { key: 'publish', label: 'Publish' },
  { key: 'settle', label: 'Settle' },
];

function runPhases(weekly: WeeklyInput): [RankedChartData, TableData, string] {
  const entries: Entry[] = [];
  for (const phase of SINGLE_PHASES) {
    const series = weekly.set.get(`workers.phases.${phase.key}.p50`);
    if (series !== null) {
      entries.push({ label: phase.label, series });
    }
  }
  for (const series of weekly.set.family('workers.phases.agent.p50')) {
    const role = ROLES.find((r) => r.key === series.key)?.label ?? kindLabel(series.key);
    entries.push({ label: `Agent · ${role}`, series });
  }
  const [chart, table, latest] = latestWeekBars(entries, weekly.range, formatDuration);
  return [chart, table, weekSubtitle('p50 in the latest finished week with data', latest)];
}

/**
 * The Flow section's cards. Percentile cards read `weekly` (a percentile is never combined across buckets); when the
 * page buckets by week that is the page's own response.
 */
export function buildFlowCards(
  set: SeriesSet,
  range: readonly number[],
  bucket: BucketKind,
  weekly: WeeklyInput = { set, range: bucket === 'week' ? range : weeklyRange(range) },
): FlowCards {
  const [finishedChart, finishedTable] = finished(set, range, bucket);
  const [startToFinishChart, startToFinishTable] = startToFinish(set, weekly);
  const [waitChart, waitTable, waitSubtitle] = waitByQueue(weekly);
  const [slotChart, slotTable] = slotUse(set, range, bucket);
  const [phasesChart, phasesTable, phasesSubtitle] = runPhases(weekly);
  return {
    finished: finishedChart,
    finishedTable,
    startToFinish: startToFinishChart,
    startToFinishTable,
    waitByQueue: waitChart,
    waitByQueueTable: waitTable,
    waitByQueueSubtitle: waitSubtitle,
    slotUse: slotChart,
    slotUseTable: slotTable,
    runPhases: phasesChart,
    runPhasesTable: phasesTable,
    runPhasesSubtitle: phasesSubtitle,
  };
}
