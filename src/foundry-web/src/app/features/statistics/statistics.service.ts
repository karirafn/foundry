import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpParams } from '@angular/common/http';
import { Observable, map } from 'rxjs';
import type { components } from '../../api/schema';
import { RangePlan, SERIES_IDS, SeriesSet } from './statistics.model';

type SeriesResponse = components['schemas']['GetMetricSeriesResponse'];

/** Reads the stored metric snapshots of every figure the Statistics page shows, one request per range. */
@Injectable({ providedIn: 'root' })
export class StatisticsService {
  private readonly _http = inject(HttpClient);

  series(plan: RangePlan): Observable<SeriesSet> {
    const params = new HttpParams()
      .set('ids', SERIES_IDS.join(','))
      .set('bucket', plan.bucket)
      .set('from', plan.from.toISOString())
      .set('to', plan.to.toISOString());
    return this._http
      .get<SeriesResponse>('/api/statistics/series', { params })
      .pipe(map((response) => SeriesSet.fromResponse(response)));
  }
}
