import type { BucketKind } from './statistics.model';

export const NO_DATA_TEXT = 'no data';

const COUNT = new Intl.NumberFormat('en-US', { maximumFractionDigits: 0 });
const COMPACT = new Intl.NumberFormat('en-US', { notation: 'compact', maximumFractionDigits: 1 });
const DAY = new Intl.DateTimeFormat('en-US', { month: 'short', day: 'numeric', timeZone: 'UTC' });
const WEEKDAY = new Intl.DateTimeFormat('en-US', {
  weekday: 'short',
  month: 'short',
  day: 'numeric',
  timeZone: 'UTC',
});

export function formatCost(value: number | null): string {
  if (value === null) {
    return NO_DATA_TEXT;
  }
  const digits = Math.abs(value) >= 100 ? 0 : 2;
  return `$${value.toLocaleString('en-US', { minimumFractionDigits: digits, maximumFractionDigits: digits })}`;
}

export function formatCount(value: number | null): string {
  return value === null ? NO_DATA_TEXT : COUNT.format(value);
}

/** Token counts run into billions; a compact form keeps table columns narrow. */
export function formatTokens(value: number | null): string {
  return value === null ? NO_DATA_TEXT : COMPACT.format(value);
}

export function formatShare(value: number | null): string {
  return value === null ? NO_DATA_TEXT : `${(value * 100).toFixed(1)}%`;
}

/** An axis label: compact, and without cents above one dollar. */
export function formatAxisCost(value: number): string {
  return value >= 1000 ? `$${COMPACT.format(value)}` : `$${value >= 1 ? Math.round(value) : value.toFixed(2)}`;
}

export function formatBucketShort(start: number): string {
  return DAY.format(start);
}

/** Names a bucket in a tooltip or table row: the day, or the week by its Monday. */
export function formatBucket(start: number, bucket: BucketKind): string {
  return bucket === 'day' ? WEEKDAY.format(start) : `Week of ${DAY.format(start)}`;
}

export function withUnknown(text: string, unknown: number): string {
  return unknown > 0 ? `${text} · ${COUNT.format(unknown)} unknown` : text;
}
