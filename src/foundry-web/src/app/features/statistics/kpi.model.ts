import { formatCost, formatCount, formatShare } from './statistics.format';
import {
  Direction,
  MetricSeries,
  RangePlan,
  SeriesSet,
  shareOver,
  sumOver,
} from './statistics.model';

export type ChangeTone = 'good' | 'bad' | 'neutral';

export interface KpiChange {
  /** "+12%" for counts and costs, "+1.4 pp" for rates. */
  readonly text: string;
  readonly tone: ChangeTone;
  readonly rising: boolean;
}

export interface Kpi {
  readonly label: string;
  readonly value: string;
  /** Null for `All`, and when the previous range has no data or a total of 0. */
  readonly change: KpiChange | null;
  /** The figure per bucket of the range; null is a gap. */
  readonly sparkline: readonly (number | null)[];
}

type Measure = 'sum' | 'share';

interface KpiDefinition {
  readonly label: string;
  readonly measure: Measure;
  readonly series: (set: SeriesSet) => MetricSeries[];
  readonly format: (value: number | null) => string;
}

const KPIS: readonly KpiDefinition[] = [
  {
    label: 'Cost',
    measure: 'sum',
    series: (set) => set.family('workers.cost.by_role'),
    format: formatCost,
  },
  {
    label: 'Issues finished',
    measure: 'sum',
    series: (set) => set.family('issues.completed.by_outcome'),
    format: formatCount,
  },
  {
    label: 'First-push checks pass rate',
    measure: 'share',
    series: (set) => single(set, 'issues.checks_pass.first_push'),
    format: formatShare,
  },
  {
    label: 'Run failure rate',
    measure: 'share',
    series: (set) => single(set, 'workers.failure_rate'),
    format: formatShare,
  },
];

function single(set: SeriesSet, id: string): MetricSeries[] {
  const series = set.get(id);
  return series === null ? [] : [series];
}

function total(measure: Measure, series: MetricSeries[], starts: readonly number[]): number | null {
  return measure === 'sum' ? sumOver(series, starts) : shareOver(series[0] ?? null, starts);
}

function toneOf(delta: number, direction: Direction): ChangeTone {
  if (delta === 0 || direction === 'none') {
    return 'neutral';
  }
  return (delta > 0) === (direction === 'higher') ? 'good' : 'bad';
}

function signed(n: number, digits: number): string {
  const text = Math.abs(n).toFixed(digits);
  return n > 0 ? `+${text}` : n < 0 ? `−${text}` : text;
}

function changeOf(
  measure: Measure,
  current: number | null,
  previous: number | null,
  direction: Direction,
): KpiChange | null {
  if (current === null || previous === null || previous === 0) {
    return null;
  }
  const delta = current - previous;
  const text = measure === 'sum' ? `${signed((delta / previous) * 100, 0)}%` : `${signed(delta * 100, 1)} pp`;
  return { text, tone: toneOf(delta, direction), rising: delta > 0 };
}

export function buildKpis(set: SeriesSet, plan: RangePlan, range: readonly number[]): Kpi[] {
  return KPIS.map((kpi) => {
    const series = kpi.series(set);
    const current = total(kpi.measure, series, range);
    const previous = plan.previous === null ? null : total(kpi.measure, series, plan.previous);
    const direction = series[0]?.direction ?? 'none';
    return {
      label: kpi.label,
      value: kpi.format(current),
      change: changeOf(kpi.measure, current, previous, direction),
      sparkline: range.map((start) => total(kpi.measure, series, [start])),
    };
  });
}

