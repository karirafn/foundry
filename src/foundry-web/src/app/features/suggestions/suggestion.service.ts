import { Injectable, inject } from '@angular/core';
import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Observable, catchError, of, throwError } from 'rxjs';
import {
  IssueDraft,
  IssueFiling,
  SuggestionDetail,
  SuggestionListItem,
  SuggestionPage,
  SuggestionState,
} from './suggestion.model';

export const SUGGESTION_PAGE_SIZE = 50;
export const SUGGESTION_PAGE_MAX = 100;

export interface SuggestionQuery {
  /** Empty for every state. */
  readonly states: readonly SuggestionState[];
  /** 'foundry', a repository id, or null for every target. */
  readonly target: string | null;
  readonly cursor: string | null;
  /** A worker run id: only the suggestions that run changed. */
  readonly run?: string | null;
  /**
   * Which of the run's changes (a SuggestionChange token). Passed through unchecked; the server
   * rejects it without a run or when it is not a known token.
   */
  readonly change?: string | null;
  readonly limit?: number;
}

const BASE = '/api/suggestions';

function path(id: string): string {
  return `${BASE}/${encodeURIComponent(id)}`;
}

/** The suggestion endpoints. Stateless: the page and the sheet own what they show. */
@Injectable({ providedIn: 'root' })
export class SuggestionService {
  private readonly _http = inject(HttpClient);

  /** One page of the server-ranked list; the order it returns is the order to show. */
  list(query: SuggestionQuery): Observable<SuggestionPage> {
    let params = new HttpParams();
    for (const state of query.states) {
      params = params.append('state', state);
    }
    if (query.target !== null) {
      params = params.set('target', query.target);
    }
    if (query.run) {
      params = params.set('run', query.run);
      if (query.change) {
        params = params.set('change', query.change);
      }
    }
    if (query.cursor !== null) {
      params = params.set('cursor', query.cursor);
    }
    params = params.set('limit', String(query.limit ?? SUGGESTION_PAGE_SIZE));
    return this._http.get<SuggestionPage>(BASE, { params });
  }

  detail(id: string): Observable<SuggestionDetail> {
    return this._http.get<SuggestionDetail>(path(id));
  }

  issuePreview(id: string): Observable<IssueDraft> {
    return this._http.get<IssueDraft>(`${path(id)}/issue-preview`);
  }

  /** Requests the issue; the server answers 202 and files it in the background. */
  createIssue(id: string, draft: IssueDraft): Observable<unknown> {
    return this._http.post(`${path(id)}/issue`, draft);
  }

  /** The filing of the suggestion's issue; null when none was ever requested (404). */
  filingStatus(id: string): Observable<IssueFiling | null> {
    return this._http
      .get<IssueFiling>(`${path(id)}/issue`)
      .pipe(
        catchError((err: HttpErrorResponse) =>
          err.status === 404 ? of(null) : throwError(() => err),
        ),
      );
  }

  dismiss(id: string, reason: string): Observable<SuggestionListItem> {
    return this._http.post<SuggestionListItem>(`${path(id)}/dismiss`, { reason });
  }

  /** Resets a failed vetting's attempt budget and requests a fresh vetting run. */
  retryVetting(id: string): Observable<SuggestionListItem> {
    return this._http.post<SuggestionListItem>(`${path(id)}/vetting/retry`, null);
  }
}
