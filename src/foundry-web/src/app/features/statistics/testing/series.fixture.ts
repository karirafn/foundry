import type { components } from '../../../api/schema';

type WireSeries = components['schemas']['GetMetricSeriesSeriesResponse'];
type WirePoint = components['schemas']['GetMetricSeriesPointResponse'];

export interface PointSpec {
  readonly start: number;
  readonly value?: number | null;
  readonly denominator?: number | null;
  readonly unknownCount?: number;
  readonly noData?: boolean;
  readonly live?: boolean;
}

export function point(spec: PointSpec): WirePoint {
  const value = spec.value === undefined ? null : spec.value;
  return {
    bucketStart: new Date(spec.start).toISOString(),
    value,
    denominator: spec.denominator ?? null,
    unknownCount: spec.unknownCount ?? 0,
    noData: spec.noData ?? value === null,
    live: spec.live ?? false,
    definition: null,
  };
}

/** A series as the endpoint returns it; `id` is the family and the key joined by a dot. */
export function series(
  id: string,
  points: readonly PointSpec[],
  options: { direction?: string; repositoryId?: string | null; repositorySlug?: string | null } = {},
): WireSeries {
  return {
    id,
    key: id.slice(id.lastIndexOf('.') + 1),
    repositoryId: options.repositoryId ?? null,
    repositorySlug: options.repositorySlug ?? null,
    direction: options.direction ?? 'lower',
    definition: `Definition of ${id}`,
    points: points.map(point),
  };
}
