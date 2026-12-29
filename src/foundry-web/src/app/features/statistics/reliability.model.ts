import { ChartSeries, RankedBar, RankedChartData, SERIES_COLORS, TableData, TimeChartData } from './chart.model';
import { shareLine } from './quality.model';
import { ROLES } from './spend.model';
import { NO_DATA_TEXT, formatBucket, formatCount, formatShare } from './statistics.format';
import { BucketKind, MetricSeries, SeriesSet, pointAt, sumOver } from './statistics.model';

/** The dead-letter count and its tone: warning while any message is dead-lettered. */
export interface DeadLetters {
  readonly count: number | null;
  readonly tone: 'neutral' | 'warning';
}

export interface ReliabilityCards {
  readonly failureRate: TimeChartData;
  readonly failureRateTable: TableData;
  readonly failuresByCategory: RankedChartData;
  readonly failuresByCategoryTable: TableData;
  readonly failuresByRole: RankedChartData;
  readonly failuresByRoleTable: TableData;
  readonly pausedHours: TimeChartData;
  readonly pausedHoursTable: TableData;
  readonly toolErrors: TimeChartData;
  readonly toolErrorsTable: TableData;
  readonly deadLetters: DeadLetters;
}

/** The pause reasons in their fixed colour order. */
const PAUSE_REASONS: readonly { readonly key: string; readonly label: string }[] = [
  { key: 'operator', label: 'Operator' },
  { key: 'usage_limit', label: 'Usage limit' },
  { key: 'host', label: 'Host' },
  { key: 'package_proxy', label: 'Package proxy' },
];

const BUCKET_HOURS: Readonly<Record<BucketKind, number>> = { day: 24, week: 168 };

/** Categories beyond this many fold into one "Other" bar, since more bars stop being readable at a glance. */
const DRAWN_CATEGORIES = 7;

const OTHER_KEY = '__other';

/** A denominator below this makes a share a small sample. */
const SMALL_SAMPLE = 5;

const HOURS = new Intl.NumberFormat('en-US', { maximumFractionDigits: 1 });

function formatHours(value: number | null): string {
  return value === null ? NO_DATA_TEXT : `${HOURS.format(value)} h`;
}

/** A free category token as words: `verdict_invalid` reads "Verdict invalid". */
function tokenLabel(token: string): string {
  const words = token.replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

function roleLabel(role: string): string {
  return ROLES.find((r) => r.key === role)?.label ?? tokenLabel(role);
}

function byValue(a: RankedBar, b: RankedBar): number {
  return b.value - a.value || a.label.localeCompare(b.label);
}

function failuresByCategory(set: SeriesSet, range: readonly number[]): [RankedChartData, TableData] {
  const byCategory = new Map<string, MetricSeries[]>();
  for (const { key, series } of set.grouped('workers.failures')) {
    byCategory.set(key, [...(byCategory.get(key) ?? []), series]);
  }
  const ranked: RankedBar[] = [...byCategory]
    .map(([key, members]) => ({ key, label: tokenLabel(key), value: sumOver(members, range) ?? 0, unknown: 0 }))
    .filter((bar) => bar.value > 0)
    .sort(byValue);

  const folded = ranked.slice(DRAWN_CATEGORIES);
  const bars =
    folded.length === 0
      ? ranked
      : [
          ...ranked.slice(0, DRAWN_CATEGORIES),
          { key: OTHER_KEY, label: 'Other', value: folded.reduce((total, bar) => total + bar.value, 0), unknown: 0 },
        ];
  const table: TableData = {
    rowHeader: 'Category',
    columns: ['Failed runs'],
    rows: ranked.map((bar) => ({ label: bar.label, cells: [formatCount(bar.value)] })),
  };
  return [{ bars, format: (v) => formatCount(v) }, table];
}

/** A bucket's runs of the role: the denominator every verdict and failure entry of the role carries. */
function roleRuns(members: readonly MetricSeries[], start: number): number {
  for (const series of members) {
    const point = pointAt(series, start);
    if (!point.noData && point.denominator !== null) {
      return point.denominator;
    }
  }
  return 0;
}

/**
 * The failed share per role over the range. The runs come from the role's verdict entries, which exist for every
 * bucket the role ran in; its failure entries exist only for buckets with a failure.
 */
function failuresByRole(set: SeriesSet, range: readonly number[]): [RankedChartData, TableData] {
  const failures = set.grouped('workers.failures');
  const verdicts = set.grouped('workers.verdicts');
  const roles = [...new Set([...verdicts, ...failures].map((entry) => entry.group))];
  const inRole = (entries: typeof failures, role: string): MetricSeries[] =>
    entries.filter((entry) => entry.group === role).map((entry) => entry.series);

  const rows = roles
    .map((role) => {
      const failed = sumOver(inRole(failures, role), range) ?? 0;
      const denominators = [...inRole(verdicts, role), ...inRole(failures, role)];
      const runs = range.reduce((total, start) => total + roleRuns(denominators, start), 0);
      return { key: role, label: roleLabel(role), failed, runs, value: runs > 0 ? failed / runs : 0, unknown: 0 };
    })
    .filter((row) => row.runs > 0);

  const anyFailed = rows.some((row) => row.failed > 0);
  const bars = anyFailed
    ? rows.map((row) => ({ ...row, smallSample: row.runs < SMALL_SAMPLE })).sort(byValue)
    : [];
  const table: TableData = {
    rowHeader: 'Role',
    columns: ['Failed share', 'Failed runs', 'Runs'],
    rows: bars.map((bar) => ({
      label: bar.label,
      cells: [formatShare(bar.value), formatCount(bar.failed), formatCount(bar.runs)],
    })),
  };
  return [{ bars, format: (v) => formatShare(v) }, table];
}

/** Hours of one reason in one bucket, kept within the bucket so a stack never shows an impossible bar; null is a gap. */
function pauseHours(series: MetricSeries | null, start: number, bucket: BucketKind): number | null {
  if (series === null) {
    return null;
  }
  const point = pointAt(series, start);
  if (point.noData || point.value === null) {
    return null;
  }
  return Math.min(BUCKET_HOURS[bucket], Math.max(0, point.value));
}

function pausedHours(set: SeriesSet, range: readonly number[], bucket: BucketKind): [TimeChartData, TableData] {
  const reasons = PAUSE_REASONS.map((reason, i) => ({
    chart: { key: reason.key, label: reason.label, color: SERIES_COLORS[i] } satisfies ChartSeries,
    series: set.get(`workers.dispatch_paused_hours.by_reason.${reason.key}`),
  }));
  const last = range[range.length - 1];
  const chart: TimeChartData = {
    bucket,
    series: reasons.map((r) => r.chart),
    points: range.map((start) => ({
      start,
      values: reasons.map((r) => pauseHours(r.series, start, bucket)),
      unknown: 0,
      live: start === last,
    })),
    format: (v) => formatHours(v),
    axisFormat: (v) => `${HOURS.format(v)} h`,
  };
  const table: TableData = {
    rowHeader: bucket === 'day' ? 'Day' : 'Week',
    columns: reasons.map((r) => r.chart.label),
    rows: range.map((start) => ({
      label: formatBucket(start, bucket) + (start === last ? ' (so far)' : ''),
      cells: reasons.map((r) => formatHours(pauseHours(r.series, start, bucket))),
    })),
  };
  return [chart, table];
}

/** The newest stored count: the figure is the number of dead letters at the time of the reading, so the range does not apply. */
function deadLetters(set: SeriesSet): DeadLetters {
  const series = set.get('improvement.outbox_dead_letters');
  const newest = series === null
    ? undefined
    : [...series.points.values()]
        .filter((point) => !point.noData && point.value !== null)
        .sort((a, b) => b.start - a.start)[0];
  const count = newest?.value ?? null;
  return { count, tone: count !== null && count > 0 ? 'warning' : 'neutral' };
}

/** The Reliability section's cards: what breaks. */
export function buildReliabilityCards(set: SeriesSet, range: readonly number[], bucket: BucketKind): ReliabilityCards {
  const [failureRate, failureRateTable] = shareLine(set, 'workers.failure_rate', 'Failure rate', range, bucket);
  const [byCategory, byCategoryTable] = failuresByCategory(set, range);
  const [byRole, byRoleTable] = failuresByRole(set, range);
  const [paused, pausedTable] = pausedHours(set, range, bucket);
  const [toolErrors, toolErrorsTable] = shareLine(
    set,
    'workers.tool_errors.runs_with_failed_call.all',
    'Runs with a failed tool call',
    range,
    bucket,
  );
  return {
    failureRate,
    failureRateTable,
    failuresByCategory: byCategory,
    failuresByCategoryTable: byCategoryTable,
    failuresByRole: byRole,
    failuresByRoleTable: byRoleTable,
    pausedHours: paused,
    pausedHoursTable: pausedTable,
    toolErrors,
    toolErrorsTable,
    deadLetters: deadLetters(set),
  };
}
