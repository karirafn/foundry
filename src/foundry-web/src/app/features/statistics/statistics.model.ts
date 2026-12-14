import type { components } from '../../api/schema';

type WireResponse = components['schemas']['GetMetricSeriesResponse'];
type WireSeries = components['schemas']['GetMetricSeriesSeriesResponse'];
type WirePoint = components['schemas']['GetMetricSeriesPointResponse'];

export type RangePreset = '4w' | '12w' | '26w' | 'all';
export type BucketKind = 'day' | 'week';
export type Direction = 'higher' | 'lower' | 'none';

export const RANGE_PRESETS: readonly { readonly value: RangePreset; readonly label: string }[] = [
  { value: '4w', label: '4 weeks' },
  { value: '12w', label: '12 weeks' },
  { value: '26w', label: '26 weeks' },
  { value: 'all', label: 'All' },
];

export const DEFAULT_RANGE: RangePreset = '12w';

/** The figures the Flow percentile cards read from weekly snapshots, since a percentile is never combined across buckets. */
export const WEEKLY_SERIES_IDS: readonly string[] = [
  'issues.start_to_finish.*',
  'improvement.ready_wait.unpaused.p90.*',
  'workers.phases.*',
  'improvement.pull_request_size.p50',
  'improvement.pull_request_size.p90',
];

const PAGE_SERIES_IDS: readonly string[] = [
  'workers.cost.by_role.*',
  'workers.cost.by_kind.*',
  'workers.cost.by_repository.*',
  'workers.tokens.*',
  'workers.turns.*',
  'issues.completed.by_outcome.*',
  'issues.checks_pass.first_push',
  'issues.checks_pass.first_push.*',
  'improvement.feedback_after_approval.all',
  'improvement.bug_fix_follow_up.all',
  'improvement.no_test_lines.*',
  'workers.failure_rate',
  'workers.failures.*',
  'workers.verdicts.*',
  'workers.dispatch_paused_hours.by_reason.*',
  'workers.tool_errors.runs_with_failed_call.all',
  'improvement.outbox_dead_letters',
  'improvement.cost_per_completed_issue',
  'workers.slot_use',
];

/** Every figure the page reads at its own bucket; at daily buckets the percentile figures come from a weekly request. */
export function seriesIds(bucket: BucketKind): readonly string[] {
  return bucket === 'week' ? [...PAGE_SERIES_IDS, ...WEEKLY_SERIES_IDS] : PAGE_SERIES_IDS;
}

const DAY_MS = 86_400_000;
const WEEK_MS = 7 * DAY_MS;

// The series endpoint answers at most 260 weekly buckets.
const ALL_WEEKS = 260;

/**
 * What one range asks the series endpoint for: the range is the latest buckets including the open one, and the
 * comparison the same number of buckets before them. `All` has no comparison.
 */
export interface RangePlan {
  readonly preset: RangePreset;
  readonly bucket: BucketKind;
  readonly from: Date;
  readonly to: Date;
  /** Bucket starts in the range, oldest first, in epoch milliseconds. */
  readonly range: readonly number[];
  /** Bucket starts of the comparison, oldest first; null when the range has none. */
  readonly previous: readonly number[] | null;
}

function startOfUtcDay(ms: number): number {
  return Math.floor(ms / DAY_MS) * DAY_MS;
}

/** Monday 00:00 UTC of the ISO week containing `ms`. */
export function startOfIsoWeek(ms: number): number {
  const day = startOfUtcDay(ms);
  const weekday = (new Date(day).getUTCDay() + 6) % 7;
  return day - weekday * DAY_MS;
}

function steps(last: number, count: number, step: number): number[] {
  return Array.from({ length: count }, (_, i) => last - (count - 1 - i) * step);
}

export function planRange(preset: RangePreset, now: Date): RangePlan {
  const nowMs = now.getTime();
  if (preset === 'all') {
    const from = nowMs - (ALL_WEEKS - 1) * WEEK_MS;
    const first = startOfIsoWeek(from);
    const last = startOfIsoWeek(nowMs);
    return {
      preset,
      bucket: 'week',
      from: new Date(from),
      to: now,
      range: steps(last, (last - first) / WEEK_MS + 1, WEEK_MS),
      previous: null,
    };
  }

  if (preset === '4w') {
    const count = 28;
    const both = steps(startOfUtcDay(nowMs), 2 * count, DAY_MS);
    return { preset, bucket: 'day', from: new Date(both[0]), to: now, range: both.slice(count), previous: both.slice(0, count) };
  }

  const count = preset === '12w' ? 12 : 26;
  const both = steps(startOfIsoWeek(nowMs), 2 * count, WEEK_MS);
  return { preset, bucket: 'week', from: new Date(both[0]), to: now, range: both.slice(count), previous: both.slice(0, count) };
}

/** States the bucket and the comparison, as the filter row's caption. */
export function rangeCaption(plan: RangePlan): string {
  const bucket = plan.bucket === 'day' ? 'Daily' : 'Weekly';
  if (plan.previous === null) {
    return `${bucket} · no comparison`;
  }
  const label = RANGE_PRESETS.find((p) => p.value === plan.preset)?.label ?? '';
  return `${bucket} · vs the ${label} before`;
}

export interface SeriesPoint {
  readonly start: number;
  readonly value: number | null;
  readonly denominator: number | null;
  readonly unknownCount: number;
  /** No data for the bucket: drawn as a gap, never as 0. A bucket with no stored point is no data too. */
  readonly noData: boolean;
  /** The still-open bucket, computed up to now. */
  readonly live: boolean;
}

export interface MetricSeries {
  readonly id: string;
  readonly key: string;
  readonly repositoryId: string | null;
  readonly repositorySlug: string | null;
  readonly direction: Direction;
  readonly definition: string;
  readonly points: ReadonlyMap<number, SeriesPoint>;
}

const NO_DATA: Omit<SeriesPoint, 'start'> = {
  value: null,
  denominator: null,
  unknownCount: 0,
  noData: true,
  live: false,
};

function toNumber(value: number | string | null | undefined): number | null {
  if (value === null || value === undefined || value === '') {
    return null;
  }
  const n = typeof value === 'number' ? value : Number(value);
  return Number.isFinite(n) ? n : null;
}

function toDirection(token: string): Direction {
  return token === 'higher' || token === 'lower' ? token : 'none';
}

function toPoint(wire: WirePoint): SeriesPoint {
  const value = toNumber(wire.value);
  return {
    start: Date.parse(wire.bucketStart),
    value,
    denominator: toNumber(wire.denominator),
    unknownCount: toNumber(wire.unknownCount) ?? 0,
    noData: wire.noData || value === null,
    live: wire.live,
  };
}

function toSeries(wire: WireSeries): MetricSeries {
  return {
    id: wire.id,
    key: wire.key,
    repositoryId: wire.repositoryId,
    repositorySlug: wire.repositorySlug,
    direction: toDirection(wire.direction),
    definition: wire.definition,
    points: new Map(wire.points.map((p) => [Date.parse(p.bucketStart), toPoint(p)])),
  };
}

/** The series one range read, looked up by id or by family. */
export class SeriesSet {
  private readonly _byId: ReadonlyMap<string, MetricSeries>;

  constructor(readonly series: readonly MetricSeries[]) {
    this._byId = new Map(series.map((s) => [s.id, s]));
  }

  static fromResponse(response: WireResponse): SeriesSet {
    return new SeriesSet(response.series.map(toSeries));
  }

  get(id: string): MetricSeries | null {
    return this._byId.get(id) ?? null;
  }

  /** Every series of `family` (an id without its key), keyed by its key. */
  family(family: string): MetricSeries[] {
    const prefix = `${family}.`;
    return this.series.filter((s) => s.id.startsWith(prefix) && !s.id.slice(prefix.length).includes('.'));
  }

  /**
   * Every series of a two-level family (`<family>.<group>.<key>`), such as `workers.failures.<role>.<category>`: the
   * group is the first segment after the family and the key the rest.
   */
  grouped(family: string): { readonly group: string; readonly key: string; readonly series: MetricSeries }[] {
    const prefix = `${family}.`;
    return this.series.flatMap((s) => {
      if (!s.id.startsWith(prefix)) {
        return [];
      }
      const rest = s.id.slice(prefix.length);
      const dot = rest.indexOf('.');
      return dot <= 0 || dot === rest.length - 1 ? [] : [{ group: rest.slice(0, dot), key: rest.slice(dot + 1), series: s }];
    });
  }
}

export function pointAt(series: MetricSeries, start: number): SeriesPoint {
  return series.points.get(start) ?? { start, ...NO_DATA };
}

/** The sum of the values of points that are not no data; null when every point is no data. */
export function sumOver(series: readonly MetricSeries[], starts: readonly number[]): number | null {
  let total: number | null = null;
  for (const s of series) {
    for (const start of starts) {
      const point = pointAt(s, start);
      if (!point.noData && point.value !== null) {
        total = (total ?? 0) + point.value;
      }
    }
  }
  return total;
}

/** The unknown counts of every series' points at `starts`. */
export function unknownOver(series: readonly MetricSeries[], starts: readonly number[]): number {
  let total = 0;
  for (const s of series) {
    for (const start of starts) {
      total += pointAt(s, start).unknownCount;
    }
  }
  return total;
}

/**
 * A share weighted by its denominator: Σvalue / Σdenominator over the points with a denominator, since a rate entry's
 * value is the numerator count. Null when no point has one.
 */
export function shareOver(series: MetricSeries | null, starts: readonly number[]): number | null {
  if (series === null) {
    return null;
  }
  let value = 0;
  let denominator = 0;
  for (const start of starts) {
    const point = pointAt(series, start);
    if (!point.noData && point.value !== null && point.denominator !== null && point.denominator > 0) {
      value += point.value;
      denominator += point.denominator;
    }
  }
  return denominator > 0 ? value / denominator : null;
}

/** Leaves out the leading buckets where no series has data, so `All` starts where the snapshots do. */
export function trimLeadingEmpty(series: readonly MetricSeries[], starts: readonly number[]): readonly number[] {
  const first = starts.findIndex((start) => series.some((s) => !pointAt(s, start).noData));
  return first <= 0 ? starts : starts.slice(first);
}

/** The ISO weeks a daily range touches, oldest first; a weekly range is its own weeks. */
export function weeklyRange(range: readonly number[]): readonly number[] {
  if (range.length === 0) {
    return range;
  }
  const first = startOfIsoWeek(range[0]);
  const last = startOfIsoWeek(range[range.length - 1]);
  return steps(last, (last - first) / WEEK_MS + 1, WEEK_MS);
}

/**
 * The latest finished week with data: the newest point of `starts` that is neither the open bucket nor no data, with
 * a denominator that is not 0. A percentile is read from one week, never combined across weeks.
 */
export function latestFinishedPoint(series: MetricSeries, starts: readonly number[]): SeriesPoint | null {
  for (let i = starts.length - 1; i >= 0; i--) {
    const point = pointAt(series, starts[i]);
    if (!point.live && !point.noData && point.value !== null && point.denominator !== 0) {
      return point;
    }
  }
  return null;
}
