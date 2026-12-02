import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of } from 'rxjs';
import { RetrospectiveSchedule, RunAuditOutcome } from './audit-schedule.model';

const RUN_FAILED = 'Failed to start the audit';

@Injectable({ providedIn: 'root' })
export class AuditScheduleService {
  private readonly _http = inject(HttpClient);

  /** The schedule; null when it cannot be loaded. */
  schedule(): Observable<RetrospectiveSchedule | null> {
    return this._http.get<RetrospectiveSchedule>('/api/retrospective/schedule').pipe(
      catchError((err: unknown) => {
        console.error(err);
        return of(null);
      }),
    );
  }

  /** Starts an audit now; a refusal (409 while one runs or the switch is off) carries the server's reason. */
  runNow(): Observable<RunAuditOutcome> {
    return this._http.post('/api/retrospective/run', null).pipe(
      map((): RunAuditOutcome => ({ kind: 'started' })),
      catchError((err: HttpErrorResponse) => {
        const detail: unknown = err.error?.detail;
        if (err.status !== 409) {
          console.error(err);
        }
        return of<RunAuditOutcome>({
          kind: 'refused',
          detail: err.status === 409 && typeof detail === 'string' ? detail : RUN_FAILED,
        });
      }),
    );
  }
}
