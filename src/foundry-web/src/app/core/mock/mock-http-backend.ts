import { Injectable, inject } from '@angular/core';
import {
  HttpBackend,
  HttpErrorResponse,
  HttpEvent,
  HttpHeaders,
  HttpRequest,
  HttpResponse,
  HttpStatusCode,
} from '@angular/common/http';
import { NEVER, Observable, of, throwError } from 'rxjs';
import {
  ACCOUNTS,
  ACTIVE_ISSUES,
  CAPACITY,
  CLAUDE_ACCOUNT,
  EMPTY_TIMELINE,
  ISSUE_WITH_ACTIONS_DETAIL,
  RATE_BUDGET,
  REPOSITORIES,
  RESOLVED_ISSUES,
  RETROSPECTIVE_SCHEDULE,
  SETTINGS,
  SYSTEM_STATUS,
  USAGE,
  NO_SUGGESTIONS,
  issueDetailFor,
  problem,
} from './mock-fixtures';
import { MOCK_SCENARIO } from './mock-scenario';
import { components } from '../../api/schema';

type Answer = Observable<HttpEvent<unknown>>;

const ISSUE_PATH = /^\/api\/issues\/([\w-]+)(?:\/([\w-]+))?$/;
const ACCOUNT_REPOSITORIES_PATH = /^\/api\/accounts\/[\w-]+\/repositories$/;

function ok(request: HttpRequest<unknown>, body: unknown): Answer {
  return of(new HttpResponse({ status: HttpStatusCode.Ok, statusText: 'OK', url: request.url, body }));
}

function fail(request: HttpRequest<unknown>, status: number, title: string): Answer {
  return throwError(() => new HttpErrorResponse({
    status,
    statusText: title,
    url: request.url,
    headers: new HttpHeaders({ 'Content-Type': 'application/problem+json' }),
    error: problem(status, title),
  }));
}

/**
 * Answers every request from fixtures instead of the network, so the dashboard renders with no backend. It stands
 * where the network backend stands, so the app's interceptors still run in front of it.
 */
@Injectable()
export class MockHttpBackend implements HttpBackend {
  private readonly _scenario = inject(MOCK_SCENARIO);
  private _settings = SETTINGS;

  handle(request: HttpRequest<unknown>): Answer {
    const path = new URL(request.url, 'http://mock.invalid').pathname;
    const answer = path.startsWith('/api/issues') ? this._issueRequest(request, path) : this._shellRequest(request, path);
    if (answer !== null) {
      return answer;
    }
    console.warn(`[mock] No fixture for ${request.method} ${request.urlWithParams}; answering 404.`);
    return fail(request, HttpStatusCode.NotFound, 'Not Found');
  }

  private _shellRequest(request: HttpRequest<unknown>, path: string): Answer | null {
    if (request.method === 'POST' && path === '/api/settings/dispatch/pause') {
      this._settings = { ...this._settings, isDispatchPaused: true };
      return ok(request, this._settings);
    }
    if (request.method === 'POST' && path === '/api/settings/dispatch/resume') {
      this._settings = { ...this._settings, isDispatchPaused: false };
      return ok(request, this._settings);
    }
    if (request.method !== 'GET') {
      return null;
    }
    if (ACCOUNT_REPOSITORIES_PATH.test(path)) {
      return ok(request, REPOSITORIES);
    }
    switch (path) {
      case '/api/settings': return ok(request, this._settings);
      case '/api/credentials': return ok(request, CLAUDE_ACCOUNT);
      case '/api/accounts': return ok(request, ACCOUNTS);
      case '/api/system/status': return ok(request, SYSTEM_STATUS);
      case '/api/credentials/usage': return ok(request, USAGE);
      case '/api/rate-budget': return ok(request, RATE_BUDGET);
      case '/api/workers/capacity': return ok(request, CAPACITY);
      case '/api/retrospective/schedule': return ok(request, RETROSPECTIVE_SCHEDULE);
      case '/api/suggestions': return ok(request, NO_SUGGESTIONS);
      default: return null;
    }
  }

  private _issueRequest(request: HttpRequest<unknown>, path: string): Answer | null {
    if (this._scenario === 'loading') {
      return NEVER;
    }
    if (this._scenario === 'error') {
      return fail(request, HttpStatusCode.InternalServerError, 'Internal Server Error');
    }
    if (request.method === 'GET' && path === '/api/issues') {
      return ok(request, this._issueList(request));
    }
    const match = ISSUE_PATH.exec(path);
    if (match === null) {
      return null;
    }
    const [, id, sub] = match;
    const summary = this._scenario === 'empty' ? undefined : [...ACTIVE_ISSUES, ...RESOLVED_ISSUES].find((i) => i.id === id);
    if (summary === undefined) {
      return fail(request, HttpStatusCode.NotFound, 'Not Found');
    }
    const detail = summary.id === ISSUE_WITH_ACTIONS_DETAIL.id ? ISSUE_WITH_ACTIONS_DETAIL : issueDetailFor(summary);
    if (request.method === 'POST' && sub !== undefined) {
      return ok(request, detail);
    }
    if (request.method !== 'GET') {
      return null;
    }
    switch (sub) {
      case undefined: return ok(request, detail);
      case 'timeline': return ok(request, EMPTY_TIMELINE);
      // A 404 is how the API says no diagnosis is stored.
      case 'diagnosis': return fail(request, HttpStatusCode.NotFound, 'Not Found');
      default: return null;
    }
  }

  // History asks for resolved states; Board asks without them.
  private _issueList(request: HttpRequest<unknown>): components['schemas']['PagedIssues'] {
    if (this._scenario === 'empty') {
      return { items: [], nextCursor: null };
    }
    const items = request.params.has('states') ? RESOLVED_ISSUES : ACTIVE_ISSUES;
    return { items: [...items], nextCursor: null };
  }
}
