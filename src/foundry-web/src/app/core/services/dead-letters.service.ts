import { Injectable, inject } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable } from 'rxjs';

/** The operator's two actions on every undelivered internal event; each answers the number of events it acted on. */
@Injectable({ providedIn: 'root' })
export class DeadLettersService {
  private readonly _http = inject(HttpClient);

  replay(): Observable<number> {
    return this._http.post<number>('/api/system/dead-letters/replay', null);
  }

  discard(): Observable<number> {
    return this._http.delete<number>('/api/system/dead-letters');
  }
}
