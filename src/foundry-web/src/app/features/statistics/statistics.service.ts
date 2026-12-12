import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import type { components } from '../../api/schema';
import { BucketKind, RangePlan, WEEKLY_SERIES_IDS, SeriesSet, seriesIds } from './statistics.model';

type SeriesResponse = components['schemas']['GetMetricSeriesResponse'];

/** Reads the stored metric snapshots of every figure the Statistics page shows, one request per range. */
@Injectable({ providedIn: 'root' })
export class StatisticsService {
  private readonly _http = inject(HttpClient);

  series(plan: RangePlan): Observable<SeriesSet> {
    return this.fetch(seriesIds(plan.bucket), plan, plan.bucket);
  }

  /** The percentile figures at weekly buckets over the same range; used when the page buckets by day. */
  weeklySeries(plan: RangePlan): Observable<SeriesSet> {
    return this.fetch(WEEKLY_SERIES_IDS, plan, 'week');
  }

  private fetch(ids: readonly string[], plan: RangePlan, bucket: BucketKind): Observable<SeriesSet> {
    const params = new HttpParams()
      .set('ids', ids.join(','))
      .set('bucket', bucket)
      .set('from', plan.from.toISOString())
      .set('to', plan.to.toISOString());
    return this._http
      .get<SeriesResponse>('/api/statistics/series', { params })
      .pipe(map((response) => SeriesSet.fromResponse(response)));
  }
}
