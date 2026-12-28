import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of } from 'rxjs';
import { IssueTimeline, TimelineTimeBuckets } from './timeline.model';

/** What a Timeline request found: the Timeline, or a failed request (a 404 included: the page shows it gone). */
export type TimelineLookup = { readonly kind: 'loaded'; readonly timeline: IssueTimeline } | { readonly kind: 'failed' };

type ServedBuckets = { readonly [K in keyof TimelineTimeBuckets]: number | string };

// The int64 bucket fields may be served as strings (components['schemas']['TimelineTimeBuckets']).
type ServedTimeline = Omit<IssueTimeline, 'timeBuckets'> & { readonly timeBuckets: ServedBuckets | null };

function toBuckets(b: ServedBuckets): TimelineTimeBuckets {
  return {
    claudeWorking: Number(b.claudeWorking),
    foundryCode: Number(b.foundryCode),
    waiting: Number(b.waiting),
    you: Number(b.you),
    downtimeExcludedMs: Number(b.downtimeExcludedMs),
  };
}

@Injectable({ providedIn: 'root' })
export class TimelineService {
  private readonly _http = inject(HttpClient);

  getTimeline(issueId: string): Observable<TimelineLookup> {
    return this._http.get<ServedTimeline>(`/api/issues/${encodeURIComponent(issueId)}/timeline`).pipe(
      map((served): TimelineLookup => ({
        kind: 'loaded',
        timeline: { ...served, timeBuckets: served.timeBuckets === null ? null : toBuckets(served.timeBuckets) },
      })),
      catchError((err: HttpErrorResponse) => {
        console.error(err);
        return of<TimelineLookup>({ kind: 'failed' });
      }),
    );
  }
}
