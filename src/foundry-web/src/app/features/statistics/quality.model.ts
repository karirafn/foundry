import { ChartSeries, RankedBar, RankedChartData, SERIES_COLORS, TableData, TimeChartData } from './chart.model';
import {
  NO_DATA_TEXT,
  formatBucket,
  formatCount,
  formatShare,
  withUnknown,
} from './statistics.format';
import { WeeklyInput } from './flow.model';
import { BucketKind, MetricSeries, SeriesSet, pointAt, shareOver, unknownOver } from './statistics.model';

export interface QualityCards {
  readonly checksPass: TimeChartData;
  readonly checksPassTable: TableData;
  readonly feedbackAfterApproval: TimeChartData;
  readonly feedbackAfterApprovalTable: TableData;
  readonly bugFixFollowUp: TimeChartData;
  readonly bugFixFollowUpTable: TableData;
  readonly prSize: TimeChartData;
  readonly prSizeTable: TableData;
  readonly checksPassByRepository: RankedChartData;
  readonly checksPassByRepositoryTable: TableData;
  readonly noTestLines: RankedChartData;
  readonly noTestLinesTable: TableData;
}

/** A denominator below this makes a share a small sample. */
const SMALL_SAMPLE = 5;

function isSmall(denominator: number | null): boolean {
  return denominator !== null && denominator > 0 && denominator < SMALL_SAMPLE;
}

function rowLabel(start: number, bucket: BucketKind, last: number): string {
  return formatBucket(start, bucket) + (start === last ? ' (so far)' : '');
}

function bucketDenominator(series: MetricSeries | null, start: number): number | null {
  if (series === null) {
    return null;
  }
  const point = pointAt(series, start);
  return point.noData ? null : point.denominator;
}

/** One share line: each bucket's value over its denominator, marked a small sample under 5. */
export function shareLine(
  set: SeriesSet,
  id: string,
  label: string,
  range: readonly number[],
  bucket: BucketKind,
): [TimeChartData, TableData] {
  const series = set.get(id);
  const last = range[range.length - 1];
  const unknown = (start: number): number => (series === null ? 0 : pointAt(series, start).unknownCount);
  const chart: TimeChartData = {
    bucket,
    series: [{ key: id, label, color: SERIES_COLORS[0] }],
    points: range.map((start) => ({
      start,
      values: [shareOver(series, [start])],
      unknown: unknown(start),
      live: start === last,
      smallSample: isSmall(bucketDenominator(series, start)),
    })),
    format: (v) => formatShare(v),
    axisFormat: (v) => formatShare(v),
  };
  const table: TableData = {
    rowHeader: bucket === 'day' ? 'Day' : 'Week',
    columns: [label, 'Denominator'],
    rows: range.map((start) => {
      const share = shareOver(series, [start]);
      return {
        label: rowLabel(start, bucket, last),
        cells: [
          share === null ? NO_DATA_TEXT : withUnknown(formatShare(share), unknown(start)),
          share === null ? NO_DATA_TEXT : formatCount(bucketDenominator(series, start)),
        ],
      };
    }),
  };
  return [chart, table];
}

function prSize(weekly: WeeklyInput): [TimeChartData, TableData] {
  const range = weekly.range;
  const last = range[range.length - 1];
  const p50 = weekly.set.get('improvement.pull_request_size.p50');
  const p90 = weekly.set.get('improvement.pull_request_size.p90');
  const value = (s: MetricSeries | null, start: number): number | null => {
    const point = s === null ? null : pointAt(s, start);
    return point === null || point.noData ? null : point.value;
  };
  const unknownAt = (start: number): number =>
    Math.max(p50 === null ? 0 : pointAt(p50, start).unknownCount, p90 === null ? 0 : pointAt(p90, start).unknownCount);
  const lines: readonly ChartSeries[] = [
    { key: 'p50', label: 'p50', color: SERIES_COLORS[0] },
    { key: 'p90', label: 'p90', color: SERIES_COLORS[1] },
  ];
  const chart: TimeChartData = {
    bucket: 'week',
    series: lines,
    points: range.map((start) => ({
      start,
      values: [value(p50, start), value(p90, start)],
      unknown: unknownAt(start),
      live: start === last,
    })),
    format: (v) => `${formatCount(v)} lines`,
    axisFormat: (v) => formatCount(v),
    wholeNumbers: true,
  };
  const lineCell = (v: number | null, unk = 0): string => (v === null ? NO_DATA_TEXT : withUnknown(formatCount(v), unk));
  const table: TableData = {
    rowHeader: 'Week',
    columns: ['p50', 'p90', 'Pull requests'],
    rows: range.map((start) => ({
      label: rowLabel(start, 'week', last),
      cells: [
        lineCell(value(p50, start), unknownAt(start)),
        lineCell(value(p90, start)),
        p50 === null ? NO_DATA_TEXT : formatCount(pointAt(p50, start).denominator),
      ],
    })),
  };
  return [chart, table];
}

function shareBars(
  family: readonly MetricSeries[],
  range: readonly number[],
  rowHeader: string,
): [RankedChartData, TableData] {
  const bars: (RankedBar & { denominator: number })[] = [];
  for (const s of family) {
    const share = shareOver(s, range);
    if (share === null) {
      continue;
    }
    const denominator = range.reduce((total, start) => {
      const point = pointAt(s, start);
      return !point.noData && point.value !== null && (point.denominator ?? 0) > 0 ? total + point.denominator! : total;
    }, 0);
    bars.push({
      key: s.key,
      label: s.repositorySlug ?? s.repositoryId ?? s.key,
      value: share,
      unknown: unknownOver([s], range),
      smallSample: isSmall(denominator),
      denominator,
    });
  }
  bars.sort((a, b) => b.value - a.value || a.label.localeCompare(b.label));
  const table: TableData = {
    rowHeader,
    columns: ['Share', 'Denominator'],
    rows: bars.map((bar) => ({
      label: bar.label,
      cells: [withUnknown(formatShare(bar.value), bar.unknown), formatCount(bar.denominator)],
    })),
  };
  return [{ bars, format: (v) => formatShare(v) }, table];
}

/**
 * The Quality section's cards. The share lines plot each bucket's value over its denominator; the by-repository bars
 * weight the share across the range. PR size is a percentile, so it reads `weekly`.
 */
export function buildQualityCards(
  set: SeriesSet,
  range: readonly number[],
  bucket: BucketKind,
  weekly: WeeklyInput,
): QualityCards {
  const [checksPass, checksPassTable] = shareLine(set, 'issues.checks_pass.first_push', 'Pass rate', range, bucket);
  const [feedback, feedbackTable] = shareLine(
    set,
    'improvement.feedback_after_approval.all',
    'Feedback after approval',
    range,
    bucket,
  );
  const [bugFix, bugFixTable] = shareLine(set, 'improvement.bug_fix_follow_up.all', 'Bug-fix follow-ups', range, bucket);
  const [size, sizeTable] = prSize(weekly);
  const [checksBars, checksBarsTable] = shareBars(set.family('issues.checks_pass.first_push'), range, 'Repository');
  const [noTest, noTestTable] = shareBars(set.family('improvement.no_test_lines'), range, 'Repository');
  return {
    checksPass,
    checksPassTable,
    feedbackAfterApproval: feedback,
    feedbackAfterApprovalTable: feedbackTable,
    bugFixFollowUp: bugFix,
    bugFixFollowUpTable: bugFixTable,
    prSize: size,
    prSizeTable: sizeTable,
    checksPassByRepository: checksBars,
    checksPassByRepositoryTable: checksBarsTable,
    noTestLines: noTest,
    noTestLinesTable: noTestTable,
  };
}
