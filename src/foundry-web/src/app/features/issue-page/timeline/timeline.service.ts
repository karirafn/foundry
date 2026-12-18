import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of } from 'rxjs';
import { IssueTimeline } from './timeline.model';

/** What a Timeline request found: the Timeline, or a failed request (a 404 included: the page shows it gone). */
export type TimelineLookup = { readonly kind: 'loaded'; readonly timeline: IssueTimeline } | { readonly kind: 'failed' };

@Injectable({ providedIn: 'root' })
export class TimelineService {
  private readonly _http = inject(HttpClient);

  getTimeline(issueId: string): Observable<TimelineLookup> {
    return this._http.get<IssueTimeline>(`/api/issues/${encodeURIComponent(issueId)}/timeline`).pipe(
      map((timeline): TimelineLookup => ({ kind: 'loaded', timeline })),
      catchError((err: HttpErrorResponse) => {
        console.error(err);
        return of<TimelineLookup>({ kind: 'failed' });
      }),
    );
  }
}
