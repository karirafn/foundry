import type { BucketKind } from './statistics.model';

/** One plotted series: its legend name and the CSS custom property it is drawn in. */
export interface ChartSeries {
  readonly key: string;
  readonly label: string;
  readonly color: string;
}

/** One bucket of a time chart: a value per series in series order, null for a gap. */
export interface TimePoint {
  readonly start: number;
  readonly values: readonly (number | null)[];
  /** Runs or items left out of the bucket's figures because a field was not recorded. */
  readonly unknown: number;
  /** The open bucket: its figures run up to now. */
  readonly live: boolean;
  /** The bucket's denominator is too small for its share to mean much; the point is still drawn. */
  readonly smallSample?: boolean;
}

export interface TimeChartData {
  readonly bucket: BucketKind;
  readonly series: readonly ChartSeries[];
  readonly points: readonly TimePoint[];
  readonly format: (value: number) => string;
  readonly axisFormat: (value: number) => string;
  /** Set for counts: the axis maximum is then chosen so every axis label is a whole number. */
  readonly wholeNumbers?: boolean;
}

export interface RankedBar {
  readonly key: string;
  readonly label: string;
  readonly value: number;
  readonly unknown: number;
  readonly smallSample?: boolean;
}

export interface RankedChartData {
  readonly bars: readonly RankedBar[];
  readonly format: (value: number) => string;
}

export interface TableData {
  readonly rowHeader: string;
  readonly columns: readonly string[];
  readonly rows: readonly { readonly label: string; readonly cells: readonly string[] }[];
}

/** A line of a tooltip: the value first, then the series it belongs to. */
export interface TooltipLine {
  readonly value: string;
  readonly name: string;
  readonly color: string | null;
}

/** The categorical slots, assigned to an entity in a fixed order so it keeps its colour whatever the range. */
export const SERIES_COLORS = [
  'var(--fd-series-1)',
  'var(--fd-series-2)',
  'var(--fd-series-3)',
  'var(--fd-series-4)',
  'var(--fd-series-5)',
] as const;

export const OTHER_COLOR = 'var(--fd-graphic-muted)';

/** Rounds `max` up to 1, 2, 2.5 or 5 times a power of ten, so axis ticks land on round numbers. */
export function niceMax(max: number): number {
  if (max <= 0) {
    return 1;
  }
  const power = Math.pow(10, Math.floor(Math.log10(max)));
  const step = [1, 2, 2.5, 5, 10].find((m) => m * power >= max) ?? 10;
  return step * power;
}

/** Rounds `max` up to 2, 4, 6 or 10 times a power of ten (a power of ten from 10 up counts as 10 times the one below), so the midpoint of a count axis is a whole number. */
export function niceCountMax(max: number): number {
  if (max <= 0) {
    return 2;
  }
  const power = Math.pow(10, Math.floor(Math.log10(max)));
  const steps = power >= 10 ? [1, 2, 4, 6, 10] : [2, 4, 6, 10];
  return steps.map((m) => m * power).find((candidate) => candidate >= max) ?? 20 * power;
}
