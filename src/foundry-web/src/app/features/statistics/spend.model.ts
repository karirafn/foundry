import {
  ChartSeries,
  OTHER_COLOR,
  RankedBar,
  RankedChartData,
  SERIES_COLORS,
  TableData,
  TimeChartData,
} from './chart.model';
import {
  NO_DATA_TEXT,
  formatAxisCost,
  formatBucket,
  formatCost,
  formatCount,
  formatTokens,
  withUnknown,
} from './statistics.format';
import { BucketKind, MetricSeries, SeriesSet, pointAt, sumOver, unknownOver } from './statistics.model';

/** The roles in their fixed colour order; the retrospective is the audit. */
export const ROLES: readonly { readonly key: string; readonly label: string }[] = [
  { key: 'triage', label: 'Triage' },
  { key: 'implement', label: 'Implement' },
  { key: 'review', label: 'Review' },
  { key: 'postmortem', label: 'Post-mortem' },
  { key: 'retrospective', label: 'Audit' },
];

const OTHER_KEY = 'other';

const TOKEN_KINDS: readonly { readonly key: string; readonly label: string }[] = [
  { key: 'input', label: 'Input tokens' },
  { key: 'output', label: 'Output tokens' },
  { key: 'cache_read', label: 'Cache-read tokens' },
  { key: 'cache_creation', label: 'Cache-creation tokens' },
];

type Dimension = 'role' | 'kind';

export interface SpendCards {
  readonly costByRole: TimeChartData;
  readonly costByRoleTable: TableData;
  readonly costPerIssue: TimeChartData;
  readonly costPerIssueTable: TableData;
  readonly costByKind: RankedChartData;
  readonly costByKindTable: TableData;
  readonly costByRepository: RankedChartData;
  readonly costByRepositoryTable: TableData;
}

function cell(value: number | null, format: (v: number | null) => string, unknown = 0): string {
  return value === null ? NO_DATA_TEXT : withUnknown(format(value), unknown);
}

/** The role series grouped into the fixed roles, then every other key folded into one "Other" group. */
function roleGroups(set: SeriesSet): { series: ChartSeries; members: MetricSeries[] }[] {
  const all = set.family('workers.cost.by_role');
  const groups = ROLES.map((role, i) => ({
    series: { key: role.key, label: role.label, color: SERIES_COLORS[i] },
    members: all.filter((s) => s.key === role.key),
  }));
  const others = all.filter((s) => !ROLES.some((r) => r.key === s.key));
  return others.length === 0
    ? groups
    : [...groups, { series: { key: OTHER_KEY, label: 'Other', color: OTHER_COLOR }, members: others }];
}

function costByRole(set: SeriesSet, range: readonly number[], bucket: BucketKind): [TimeChartData, TableData] {
  const groups = roleGroups(set);
  const last = range[range.length - 1];
  const chart: TimeChartData = {
    bucket,
    series: groups.map((g) => g.series),
    points: range.map((start) => ({
      start,
      values: groups.map((g) => sumOver(g.members, [start])),
      unknown: unknownOver(
        groups.flatMap((g) => g.members),
        [start],
      ),
      live: start === last,
    })),
    format: (v) => formatCost(v),
    axisFormat: formatAxisCost,
  };

  const all = groups.flatMap((g) => g.members);
  const extras = extraColumns(set, 'role');
  const table: TableData = {
    rowHeader: bucket === 'day' ? 'Day' : 'Week',
    columns: [...groups.map((g) => g.series.label), 'Total cost', ...extras.map((e) => e.label)],
    rows: range.map((start) => ({
      label: formatBucket(start, bucket) + (start === last ? ' (so far)' : ''),
      cells: [
        ...groups.map((g) => cell(sumOver(g.members, [start]), formatCost)),
        cell(sumOver(all, [start]), formatCost, unknownOver(all, [start])),
        ...extras.map((e) => cell(sumOver(set.family(e.family), [start]), e.format)),
      ],
    })),
  };
  return [chart, table];
}

interface ExtraColumn {
  readonly label: string;
  readonly family: string;
  readonly format: (v: number | null) => string;
}

/**
 * Tokens and turns beside cost, for the dimensions that split them (role and kind; not repository). A column appears
 * when the response holds its family.
 */
function extraColumns(set: SeriesSet, dimension: Dimension): ExtraColumn[] {
  return [
    ...TOKEN_KINDS.map((kind) => ({
      label: kind.label,
      family: `workers.tokens.${kind.key}.by_${dimension}`,
      format: formatTokens,
    })),
    { label: 'Turns', family: `workers.turns.by_${dimension}`, format: formatCount },
  ].filter((column) => set.family(column.family).length > 0);
}

function costPerIssue(set: SeriesSet, range: readonly number[], bucket: BucketKind): [TimeChartData, TableData] {
  const series = set.get('improvement.cost_per_completed_issue');
  const last = range[range.length - 1];
  const per = (start: number): { cost: number | null; issues: number | null; unknown: number } => {
    const point = series === null ? null : pointAt(series, start);
    if (point === null || point.noData || point.value === null) {
      return { cost: null, issues: point?.denominator ?? null, unknown: point?.unknownCount ?? 0 };
    }
    const issues = point.denominator;
    return {
      cost: issues !== null && issues > 0 ? point.value / issues : null,
      issues,
      unknown: point.unknownCount,
    };
  };

  const chart: TimeChartData = {
    bucket,
    series: [{ key: 'cost_per_issue', label: 'Cost per finished issue', color: SERIES_COLORS[0] }],
    points: range.map((start) => {
      const figure = per(start);
      return { start, values: [figure.cost], unknown: figure.unknown, live: start === last };
    }),
    format: (v) => formatCost(v),
    axisFormat: formatAxisCost,
  };
  const table: TableData = {
    rowHeader: bucket === 'day' ? 'Day' : 'Week',
    columns: ['Cost per issue', 'Issues finished'],
    rows: range.map((start) => {
      const figure = per(start);
      return {
        label: formatBucket(start, bucket) + (start === last ? ' (so far)' : ''),
        cells: [cell(figure.cost, formatCost, figure.unknown), cell(figure.issues, formatCount)],
      };
    }),
  };
  return [chart, table];
}

function ranked(series: MetricSeries[], range: readonly number[], label: (s: MetricSeries) => string): RankedBar[] {
  return series
    .map((s) => ({ key: s.key, label: label(s), value: sumOver([s], range), unknown: unknownOver([s], range) }))
    .filter((bar): bar is RankedBar => bar.value !== null)
    .sort((a, b) => b.value - a.value || a.label.localeCompare(b.label));
}

export function kindLabel(key: string): string {
  if (key === 'none') {
    return 'No issue';
  }
  const words = key.replace(/_/g, ' ');
  return words.charAt(0).toUpperCase() + words.slice(1);
}

function costByKind(set: SeriesSet, range: readonly number[]): [RankedChartData, TableData] {
  const bars = ranked(set.family('workers.cost.by_kind'), range, (s) => kindLabel(s.key));
  const columns = extraColumns(set, 'kind');

  const table: TableData = {
    rowHeader: 'Run kind',
    columns: ['Cost', ...columns.map((c) => c.label)],
    rows: bars.map((bar) => ({
      label: bar.label,
      cells: [
        withUnknown(formatCost(bar.value), bar.unknown),
        ...columns.map((c) => cell(sumOver(set.family(c.family).filter((s) => s.key === bar.key), range), c.format)),
      ],
    })),
  };
  return [{ bars, format: (v) => formatCost(v) }, table];
}

function costByRepository(set: SeriesSet, range: readonly number[]): [RankedChartData, TableData] {
  const bars = ranked(
    set.family('workers.cost.by_repository'),
    range,
    (s) => s.repositorySlug ?? s.repositoryId ?? s.key,
  );
  const table: TableData = {
    rowHeader: 'Repository',
    columns: ['Cost'],
    rows: bars.map((bar) => ({ label: bar.label, cells: [withUnknown(formatCost(bar.value), bar.unknown)] })),
  };
  return [{ bars, format: (v) => formatCost(v) }, table];
}

export function buildSpendCards(set: SeriesSet, range: readonly number[], bucket: BucketKind): SpendCards {
  const [costByRoleChart, costByRoleTable] = costByRole(set, range, bucket);
  const [costPerIssueChart, costPerIssueTable] = costPerIssue(set, range, bucket);
  const [costByKindChart, costByKindTable] = costByKind(set, range);
  const [costByRepositoryChart, costByRepositoryTable] = costByRepository(set, range);
  return {
    costByRole: costByRoleChart,
    costByRoleTable,
    costPerIssue: costPerIssueChart,
    costPerIssueTable,
    costByKind: costByKindChart,
    costByKindTable,
    costByRepository: costByRepositoryChart,
    costByRepositoryTable,
  };
}
