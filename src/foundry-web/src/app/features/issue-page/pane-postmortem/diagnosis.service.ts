import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable, catchError, map, of } from 'rxjs';
import { Diagnosis, DiagnosisLookup } from './diagnosis.model';

@Injectable({ providedIn: 'root' })
export class DiagnosisService {
  private readonly _http = inject(HttpClient);

  /** The issue's newest diagnosis; a 404 means none is stored. */
  getDiagnosis(issueId: string): Observable<DiagnosisLookup> {
    return this._http.get<Diagnosis>(`/api/issues/${encodeURIComponent(issueId)}/diagnosis`).pipe(
      map((diagnosis): DiagnosisLookup => ({ kind: 'found', diagnosis })),
      catchError((err: HttpErrorResponse) => {
        if (err.status === 404) {
          return of<DiagnosisLookup>({ kind: 'none' });
        }
        console.error(err);
        return of<DiagnosisLookup>({ kind: 'failed' });
      }),
    );
  }
}
