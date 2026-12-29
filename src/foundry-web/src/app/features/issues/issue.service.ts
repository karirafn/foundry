import { DestroyRef, Injectable, Signal, WritableSignal, computed, inject, signal } from '@angular/core';
import { HttpClient, HttpErrorResponse, HttpParams } from '@angular/common/http';
import { Observable, Subscription, catchError, map, of, tap } from 'rxjs';
import { IssueSignalRService } from '../../core/services/issue-signalr.service';
import {
  IssueDetail,
  IssueStage,
  IssueState,
  IssueSummary,
  LIVE_STATES,
  PublishPhase,
  QUEUED_TIER_STATES,
  PostmortemSkippedReason,
  QuestionPostStatus,
  RevisionTriggerKind,
  RunKind,
  TokenTotal,
} from './issue.model';
import { RUN_KIND_LABELS } from '../../shared/utils/run-kind';
import { ResolvedOutcome, matchesResolvedFilters } from './resolved-filters';
import { RESOLVED_STATES, isKnownState, isResolvedState } from './issue-lifecycle.model';
import { toLifecycleStep } from './lifecycle.model';
import { components } from '../../api/schema';
import { LoadOutcome } from '../../core/models/load-outcome';

type PagedIssues = components['schemas']['PagedIssues'];
// publishPhase (#787) is read defensively until the generated schema carries it.
type GeneratedIssueSummary = components['schemas']['IssueSummary'] & { publishPhase?: string | null };
type GeneratedTokenTotal = components['schemas']['TokenTotal'];
/** A detail as served: its own fields are read as served, its summary is mapped as a board summary is. */
type ServedIssueDetail = Omit<IssueDetail, 'summary'> & { summary: GeneratedIssueSummary };

const LOAD_ISSUES_ERROR = "Couldn't load the board.";
const LOAD_RESOLVED_ERROR = "Couldn't load history.";
const LOAD_MORE_RESOLVED_ERROR = "Couldn't load more issues.";
const LOAD_DETAIL_ERROR = "Couldn't load the issue.";
const RETRY_ERROR = 'Failed to retry issue.';
const RETRY_FRESH_ERROR = 'Failed to retry issue from a fresh branch.';
const RETRY_FRESH_BRANCH_ERROR = 'Could not delete the branch on the provider. The issue was not requeued.';
const TRIAGE_FAILED_CONFLICT_ERROR = 'This issue is no longer in Triage failed.';

/** An operator action on an issue that POSTs to its own endpoint and reloads the detail. */
type IssueAction =
  | 'retry_triage'
  | 'skip_triage'
  | 'retriage'
  | 'continue_without_answer'
  | 'retry_post'
  | 'retry_review'
  | 'fix_checks'
  | 'run_checks_again';

const AWAITING_INPUT_CONFLICT_ERROR = 'This issue is no longer awaiting input.';

interface IssueActionCopy {
  readonly path: string;
  readonly conflictError: string;
  readonly error: string;
}

const ISSUE_ACTIONS: Readonly<Record<IssueAction, IssueActionCopy>> = {
  retry_triage: {
    path: 'retry-triage',
    conflictError: TRIAGE_FAILED_CONFLICT_ERROR,
    error: 'Failed to retry triage.',
  },
  skip_triage: {
    path: 'skip-triage',
    conflictError: TRIAGE_FAILED_CONFLICT_ERROR,
    error: 'Failed to skip triage.',
  },
  retriage: {
    path: 'retriage',
    conflictError:
      'Only queued or blocked issues can be re-triaged. It may have been dispatched already.',
    error: 'Failed to re-triage the issue.',
  },
  continue_without_answer: {
    path: 'continue-without-answer',
    conflictError: AWAITING_INPUT_CONFLICT_ERROR,
    error: 'Failed to continue without an answer.',
  },
  retry_post: {
    path: 'retry-post',
    conflictError: 'Only a question whose post failed can be posted again. It may have been posted already.',
    error: 'Failed to retry posting the questions.',
  },
  retry_review: {
    path: 'retry-review',
    conflictError: "This issue's review is no longer skipped.",
    error: 'Failed to retry review.',
  },
  fix_checks: {
    path: 'fix-checks',
    conflictError: "This issue's checks no longer need a fix.",
    error: 'Failed to queue the checks fix.',
  },
  run_checks_again: {
    path: 'run-checks-again',
    conflictError: "This issue's checks can no longer run again.",
    error: 'Failed to run the checks again.',
  },
};
// Issue ids are GUID-like; anything else (from the wire or a URL) is rejected before use.
export const SAFE_ID_RE = /^[\w-]+$/;
// Coalesces a burst of IssueUpdated events into one queue-order reconcile.
const RECONCILE_DEBOUNCE_MS = 300;
// Safety-net interval for queue-order reconcile — covers order inputs that raise no IssueUpdated
// event (e.g. repository Position changes in Settings). ADR 0067: bounded staleness is acceptable
// for these infrequent operator actions; 30 s is low enough to reflect a Position reorder within
// one interval and high enough that idle traffic is one GET /api/issues per 30 s.
const RECONCILE_SAFETY_NET_MS = 30_000;

// Narrows the wire value to a known publish phase; anything else reads as no phase.
function toPublishPhase(value: string | null | undefined): PublishPhase | null {
  return value === 'publishing' || value === 'retrying' || value === 'held' ? value : null;
}

// Narrows the wire value to a known revision trigger kind; anything else reads as none.
function toRevisionTriggerKind(value: string | null | undefined): RevisionTriggerKind | null {
  return value === 'review_feedback' ||
    value === 'failed_checks' ||
    value === 'rebase_conflict' ||
    value === 'input_provided' ||
    value === 'review_findings'
    ? value
    : null;
}

// Narrows the wire value to a known post status; anything else reads as none.
function toQuestionPostStatus(value: string | null | undefined): QuestionPostStatus | null {
  return value === 'pending' || value === 'posted' || value === 'failed' ? value : null;
}

const POSTMORTEM_SKIPPED_REASONS: ReadonlySet<string> = new Set<PostmortemSkippedReason>([
  'no_friction',
  'switched_off',
  'untracked',
  'issue_removed',
]);

function toPostmortemSkippedReason(value: string | null | undefined): PostmortemSkippedReason | null {
  return value != null && POSTMORTEM_SKIPPED_REASONS.has(value) ? (value as PostmortemSkippedReason) : null;
}

const ISSUE_STAGES: ReadonlySet<string> = new Set<IssueStage>([
  'triage',
  'implement',
  'review',
  'merge',
  'done',
]);

// Narrows the wire value to a known stage; a stage this dashboard doesn't know reads as null, and
// the board leaves that card out rather than guess its column.
function toIssueStage(value: string | null | undefined): IssueStage | null {
  return value != null && ISSUE_STAGES.has(value) ? (value as IssueStage) : null;
}

const RUN_KINDS: ReadonlySet<string> = new Set<string>(Object.keys(RUN_KIND_LABELS));

// Narrows the wire value to a known run kind; a kind this dashboard doesn't know reads as null, and
// the board leaves that row out rather than guess its tag.
function toRunKind(value: string | null | undefined): RunKind | null {
  return value != null && RUN_KINDS.has(value) ? (value as RunKind) : null;
}

interface WirePlacement {
  stage?: string | null;
  needsAction?: boolean | null;
  awaitsDispatch?: boolean | null;
  waitsOnBlockers?: boolean | null;
  runKind?: string | null;
}

type Placement = Pick<IssueSummary, 'stage' | 'needsAction' | 'awaitsDispatch' | 'waitsOnBlockers' | 'runKind'>;

function toPlacement(wire: WirePlacement): Placement {
  return {
    stage: toIssueStage(wire.stage),
    needsAction: wire.needsAction === true,
    awaitsDispatch: wire.awaitsDispatch === true,
    waitsOnBlockers: wire.waitsOnBlockers === true,
    runKind: toRunKind(wire.runKind),
  };
}

function isDispatchableQueued(issue: IssueSummary): boolean {
  return (
    QUEUED_TIER_STATES.has(issue.state) &&
    issue.repositoryEligibilityStatus !== 'ineligible' &&
    issue.repositoryEligibilityStatus !== 'unreachable'
  );
}

const ALLOW_REVERTED_FILES_ERROR = 'Failed to allow the reverted files.';

@Injectable({ providedIn: 'root' })
export class IssueService {
  private readonly _http = inject(HttpClient);
  private readonly _signalR = inject(IssueSignalRService);
  private readonly _destroyRef = inject(DestroyRef);

  readonly issues: WritableSignal<IssueSummary[]> = signal([]);
  readonly selectedIssueId: WritableSignal<string | null> = signal(null);
  readonly issueDetail: WritableSignal<IssueDetail | null> = signal(null);
  readonly detailLoading: WritableSignal<boolean> = signal(false);
  readonly initialLoading: WritableSignal<boolean> = signal(true);

  private readonly _loadErrorSignal: WritableSignal<string | null> = signal(null);
  readonly loadError: Signal<string | null> = this._loadErrorSignal.asReadonly();

  private readonly _detailErrorSignal: WritableSignal<string | null> = signal(null);
  readonly detailError: Signal<string | null> = this._detailErrorSignal.asReadonly();

  // True when the selected issue's detail answered 404: the issue is not tracked (or no longer is).
  private readonly _detailMissingSignal: WritableSignal<boolean> = signal(false);
  readonly detailMissing: Signal<boolean> = this._detailMissingSignal.asReadonly();

  private readonly _resolvedIssuesSignal: WritableSignal<IssueSummary[]> = signal([]);
  readonly resolvedIssues: Signal<IssueSummary[]> = this._resolvedIssuesSignal.asReadonly();

  private readonly _resolvedCursor: WritableSignal<string | null> = signal(null);
  readonly hasMoreResolved: Signal<boolean> = computed(() => this._resolvedCursor() !== null);

  private readonly _resolvedErrorSignal: WritableSignal<string | null> = signal(null);
  readonly resolvedError: Signal<string | null> = this._resolvedErrorSignal.asReadonly();

  private readonly _resolvedLoadMoreErrorSignal: WritableSignal<string | null> = signal(null);
  readonly resolvedLoadMoreError: Signal<string | null> = this._resolvedLoadMoreErrorSignal.asReadonly();

  readonly resolvedLoading: WritableSignal<boolean> = signal(false);
  readonly resolvedLoadingMore: WritableSignal<boolean> = signal(false);

  // Set once the first resolved page arrives; until then a live completion is left to that page.
  private _resolvedLoaded = false;
  // Held here, beside the pages it describes, so going back from an issue keeps the filter.
  private readonly _resolvedRepositoryIdSignal = signal<string | null>(null);
  readonly resolvedRepositoryId: Signal<string | null> = this._resolvedRepositoryIdSignal.asReadonly();
  private readonly _resolvedSearchSignal = signal('');
  readonly resolvedSearch: Signal<string> = this._resolvedSearchSignal.asReadonly();
  private readonly _resolvedOutcomeSignal = signal<ResolvedOutcome>('all');
  readonly resolvedOutcome: Signal<ResolvedOutcome> = this._resolvedOutcomeSignal.asReadonly();
  private _resolvedRepositoryId(): string | null {
    return this._resolvedRepositoryIdSignal();
  }

  private readonly _queueOrderStaleSignal: WritableSignal<boolean> = signal(false);
  readonly queueOrderStale: Signal<boolean> = this._queueOrderStaleSignal.asReadonly();

  private _detailSub: Subscription | null = null;
  // A refresh asked for while a detail request was in flight, and who waits on each request.
  private _detailQueued = false;
  private _detailWaiters: ((outcome: LoadOutcome) => void)[] = [];
  private _queuedDetailWaiters: ((outcome: LoadOutcome) => void)[] = [];
  private _reconcileDebounceHandle: ReturnType<typeof setTimeout> | null = null;
  private _reconcileIntervalHandle: ReturnType<typeof setInterval> | null = null;
  private _resolvedRequestToken = 0;
  private _reconcileRequestToken = 0;

  readonly liveIssueCount: Signal<number> = computed(() =>
    this.issues().filter(i => LIVE_STATES.has(i.state)).length
  );

  // Read issues() (raw server order = DispatchOrderKey, ADR 0067).
  readonly eligibleQueuedIssues: Signal<IssueSummary[]> = computed(() =>
    this.issues().filter(isDispatchableQueued)
  );

  // Same rationale: filter issues() to preserve server dispatch order.
  readonly ineligibleQueuedIssues: Signal<IssueSummary[]> = computed(() =>
    this.issues().filter(i => QUEUED_TIER_STATES.has(i.state) && !isDispatchableQueued(i))
  );

  readonly nextUpIssueId: Signal<string | null> = computed(() => {
    const first = this.eligibleQueuedIssues()[0];
    return first?.id ?? null;
  });

  readonly nextUpAnnouncement: Signal<string> = computed(() => {
    const nextUpId = this.nextUpIssueId();
    if (nextUpId === null) {
      return '';
    }
    const nextUpIssue = this.issues().find(i => i.id === nextUpId);
    if (nextUpIssue === undefined) {
      return '';
    }
    return `Next up: issue #${nextUpIssue.issueNumber} — ${nextUpIssue.title}`;
  });

  readonly isEmpty: Signal<boolean> = computed(() => this.issues().length === 0);

  constructor() {
    this._signalR.on<IssueSummary>('IssueUpdated', (updated) => this._upsertIssue(updated));
    this._signalR.onReconnected(() => this.loadIssues());
    this._reconcileIntervalHandle = setInterval(() => {
      this._reconcileQueueOrder();
    }, RECONCILE_SAFETY_NET_MS);
    this._destroyRef.onDestroy(() => {
      if (this._reconcileDebounceHandle !== null) {
        clearTimeout(this._reconcileDebounceHandle);
      }
      if (this._reconcileIntervalHandle !== null) {
        clearInterval(this._reconcileIntervalHandle);
      }
    });
  }

  loadIssues(repositoryId?: string): Promise<LoadOutcome> {
    this._loadErrorSignal.set(null);

    let params = new HttpParams();
    if (repositoryId !== undefined) {
      params = params.set('repositoryId', repositoryId);
    }

    return new Promise<LoadOutcome>((resolve) => {
      this._http.get<PagedIssues>('/api/issues', { params }).subscribe({
        next: (response) => {
          this.issues.set(this._activeIssuesOnly(response.items));
          this._loadErrorSignal.set(null);
          this.initialLoading.set(false);
          resolve('loaded');
        },
        error: (err: HttpErrorResponse) => {
          console.error(err);
          this._loadErrorSignal.set(LOAD_ISSUES_ERROR);
          this.initialLoading.set(false);
          resolve('failed');
        },
      });
    });
  }

  /** Fetches the first page of resolved issues, discarding any pages loaded before. */
  loadResolved(
    repositoryId: string | null = this._resolvedRepositoryId(),
    search: string = this._resolvedSearchSignal(),
    outcome: ResolvedOutcome = this._resolvedOutcomeSignal(),
  ): void {
    this._resolvedRepositoryIdSignal.set(repositoryId);
    this._resolvedSearchSignal.set(search);
    this._resolvedOutcomeSignal.set(outcome);
    this._resolvedIssuesSignal.set([]);
    this._resolvedCursor.set(null);
    this._resolvedErrorSignal.set(null);
    this._resolvedLoadMoreErrorSignal.set(null);
    this._resolvedLoaded = false;
    this._resolvedRequestToken += 1;
    this.resolvedLoadingMore.set(false);
    this.resolvedLoading.set(true);
    this._fetchResolvedPage(null, true, this._resolvedRequestToken);
  }

  loadMoreResolved(): void {
    if (!this._resolvedCursor() || this.resolvedLoadingMore()) {
      return;
    }

    this._resolvedLoadMoreErrorSignal.set(null);
    this.resolvedLoadingMore.set(true);
    this._fetchResolvedPage(this._resolvedCursor(), false, this._resolvedRequestToken);
  }

  retryResolvedFetch(): void {
    this.loadResolved();
  }

  /** The issue's number, read from its detail without selecting it; null when it cannot be loaded. */
  fetchIssueNumber(id: string): Observable<number | null> {
    return this._http.get<IssueDetail>(`/api/issues/${encodeURIComponent(id)}`).pipe(
      map((detail) => detail.issueNumber),
      catchError(() => of(null)),
    );
  }

  /**
   * Loads the issue's detail, cancelling a detail request already in flight; the request it starts
   * also stands in for a refresh queued behind the cancelled one.
   */
  loadDetail(id: string): void {
    this._detailSub?.unsubscribe();
    this._detailQueued = false;
    this._detailWaiters.push(...this._queuedDetailWaiters);
    this._queuedDetailWaiters = [];
    this._detailErrorSignal.set(null);
    this.detailLoading.set(true);
    this._detailSub = this._getDetail(id).subscribe({
      next: (detail) => {
        const selected = this.selectedIssueId();
        if (selected !== null && selected !== id) {
          return;
        }
        this.issueDetail.set(detail);
        this.detailLoading.set(false);
        this._detailErrorSignal.set(null);
        this._detailMissingSignal.set(false);
        this._detailSettled(id, 'loaded');
      },
      error: (err: HttpErrorResponse) => {
        const selected = this.selectedIssueId();
        if (selected !== null && selected !== id) {
          return;
        }
        console.error(err);
        this.detailLoading.set(false);
        this._detailErrorSignal.set(LOAD_DETAIL_ERROR);
        this._detailMissingSignal.set(err.status === 404);
        this._detailSettled(id, 'failed');
      },
    });
  }

  /**
   * Refetches the selected issue's detail, coalesced: with no request in flight it starts one;
   * with one in flight it queues a single follow-up, run once that request settles. Resolves once
   * a request started after this call has settled.
   */
  refreshDetail(): Promise<LoadOutcome> {
    const id = this.selectedIssueId();
    if (id === null) {
      return Promise.resolve('loaded');
    }
    return new Promise<LoadOutcome>((resolve) => {
      if (this._detailSub !== null && !this._detailSub.closed) {
        this._detailQueued = true;
        this._queuedDetailWaiters.push(resolve);
        return;
      }
      this._detailWaiters.push(resolve);
      this.loadDetail(id);
    });
  }

  // Nothing is left to load once the selection clears, so whoever waits is released.
  private _resolveDetailWaiters(): void {
    const waiters = [...this._detailWaiters, ...this._queuedDetailWaiters];
    this._detailWaiters = [];
    this._queuedDetailWaiters = [];
    waiters.forEach((resolve) => resolve('loaded'));
  }

  private _detailSettled(id: string, outcome: LoadOutcome): void {
    const waiters = this._detailWaiters;
    this._detailWaiters = [];
    if (this._detailQueued) {
      this.loadDetail(id);
    }
    waiters.forEach((resolve) => resolve(outcome));
  }

  /** The issue's detail, read without touching the page's; null when it cannot be loaded. */
  fetchDetail(id: string): Observable<IssueDetail | null> {
    return this._getDetail(id).pipe(
      catchError((err: HttpErrorResponse) => {
        console.error(err);
        return of(null);
      }),
    );
  }

  /**
   * Opens the detail of the issue with `id`, or closes it for `null`. Selecting the open issue again
   * keeps it open (and reloads its detail).
   */
  selectIssue(id: string | null): void {
    this._detailMissingSignal.set(false);

    if (id === null) {
      this._detailSub?.unsubscribe();
      this._detailQueued = false;
      this.selectedIssueId.set(null);
      this.issueDetail.set(null);
      this.detailLoading.set(false);
      this._resolveDetailWaiters();
      return;
    }

    this.issueDetail.set(null);
    this.detailLoading.set(true);
    this.selectedIssueId.set(id);
    this.loadDetail(id);
  }

  /**
   * Each action below POSTs to its endpoint and reloads the issue's detail once it succeeds. It
   * emits null on success or the message to show on failure, and sends nothing until subscribed.
   */
  retryIssue(id: string): Observable<string | null> {
    return this._postAction(id, 'retry', () => RETRY_ERROR);
  }

  /**
   * Discards a continuable failure's branch on the provider and requeues the issue fresh, so the
   * next worker starts from the default branch instead of the previous commits.
   */
  retryIssueFresh(id: string): Observable<string | null> {
    return this._postAction(id, 'retry-fresh', (err) =>
      err.status === 502 ? RETRY_FRESH_BRANCH_ERROR : RETRY_FRESH_ERROR);
  }

  /** Re-runs triage for an issue whose triage run failed (`triage_failed`). */
  retryTriage(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'retry_triage');
  }

  /** Queues a `triage_failed` issue without a readiness check. */
  skipTriage(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'skip_triage');
  }

  /** Sends a `queued` or `blocked` issue back through triage. */
  retriage(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'retriage');
  }

  /** Closes an `awaiting_input` issue's open questions as unanswered and resumes its work. */
  continueWithoutAnswer(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'continue_without_answer');
  }

  /** Sends an `awaiting_input` issue's failed question post back to pending, so it is posted again. */
  retryQuestionPost(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'retry_post');
  }

  /** Queues the review of a `review` issue whose review was skipped again, for the same commit. */
  retryReview(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'retry_review');
  }

  /** Queues a checks-fix revision with a fresh fix budget for a `review` issue whose checks still fail. */
  fixChecks(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'fix_checks');
  }

  /** Runs Foundry's checks of a `review` issue's verified head once more after they could not run. */
  runChecksAgain(id: string): Observable<string | null> {
    return this._runIssueAction(id, 'run_checks_again');
  }

  /**
   * Asks Foundry to allow the named reverted files, against the head the person saw. Null on success; the
   * server's message on 400 or 409, which also reloads a detail that moved on.
   */
  allowRevertedFiles(id: string, paths: readonly string[], headSha: string): Observable<string | null> {
    return this._http
      .post(`/api/issues/${encodeURIComponent(id)}/allow-reverted-files`, { paths, headSha })
      .pipe(
        tap(() => this._reloadIfOpen(id)),
        map(() => null),
        catchError((err: HttpErrorResponse) => {
          console.error(err);
          if (err.status === 409) {
            this._reloadIfOpen(id);
          }
          const detail = (err.error as { detail?: unknown } | null)?.detail;
          return of(typeof detail === 'string' && detail !== '' ? detail : ALLOW_REVERTED_FILES_ERROR);
        }),
      );
  }

  private _runIssueAction(id: string, action: IssueAction): Observable<string | null> {
    const copy = ISSUE_ACTIONS[action];
    return this._postAction(id, copy.path, (err) => (err.status === 409 ? copy.conflictError : copy.error));
  }

  private _postAction(
    id: string,
    path: string,
    errorMessage: (err: HttpErrorResponse) => string,
  ): Observable<string | null> {
    return this._http.post<IssueDetail>(`/api/issues/${encodeURIComponent(id)}/${path}`, {}).pipe(
      tap(() => this._reloadIfOpen(id)),
      map(() => null),
      catchError((err: HttpErrorResponse) => {
        console.error(err);
        return of(errorMessage(err));
      }),
    );
  }

  // A board row acts on issues the page does not show; reloading those would replace the page's detail
  // request, and IssueUpdated delivers the row's new summary anyway.
  private _reloadIfOpen(id: string): void {
    if (this.selectedIssueId() === id) {
      void this.refreshDetail();
    }
  }

  private _upsertIssue(updated: IssueSummary): void {
    if (!SAFE_ID_RE.test(updated.id)) {
      console.warn('IssueService: rejected IssueUpdated event with invalid id');
      return;
    }

    if (!isKnownState(updated.state)) {
      console.warn('IssueService: rejected IssueUpdated event with unknown state');
      return;
    }

    // The hub payload is the server summary as sent, so its placement is narrowed here as the
    // mapper narrows a loaded one.
    updated = {
      ...updated,
      ...toPlacement(updated),
      ...(updated.questionPostStatus === undefined
        ? {}
        : { questionPostStatus: toQuestionPostStatus(updated.questionPostStatus) }),
      ...(updated.postmortemSkippedReason === undefined
        ? {}
        : { postmortemSkippedReason: toPostmortemSkippedReason(updated.postmortemSkippedReason) }),
    };

    const current = this.issues();
    const index = current.findIndex((i) => i.id === updated.id);

    if (isResolvedState(updated.state) && !(updated.state === 'completed' && updated.awaitsPostmortem === true)) {
      if (index >= 0) {
        this.issues.set(current.filter((i) => i.id !== updated.id));
      }
      this._prependToResolvedIfLoaded(updated);
    } else {
      if (index >= 0) {
        const next = [...current];
        next[index] = updated;
        this.issues.set(next);
      } else {
        this.issues.set([...current, updated]);
      }
      if (isResolvedState(updated.state)) {
        this._prependToResolvedIfLoaded(updated);
      } else {
        this._removeFromResolved(updated.id);
      }
    }

    if (this.selectedIssueId() === updated.id) {
      void this.refreshDetail();
    }

    this._scheduleDebouncedReconcile();
  }

  private _prependToResolvedIfLoaded(issue: IssueSummary): void {
    if (!this._resolvedLoaded) {
      return;
    }
    const chosen = this._resolvedRepositoryId();
    if (chosen !== null && chosen !== issue.repositoryId) {
      return;
    }
    if (!matchesResolvedFilters(issue, this._resolvedSearchSignal(), this._resolvedOutcomeSignal())) {
      return;
    }
    const existing = this._resolvedIssuesSignal();
    const withoutDuplicate = existing.filter((i) => i.id !== issue.id);
    this._resolvedIssuesSignal.set([issue, ...withoutDuplicate]);
  }

  private _removeFromResolved(id: string): void {
    const current = this._resolvedIssuesSignal();
    const next = current.filter(i => i.id !== id);
    if (next.length !== current.length) {
      this._resolvedIssuesSignal.set(next);
    }
  }

  private _scheduleDebouncedReconcile(): void {
    if (this._reconcileDebounceHandle !== null) {
      clearTimeout(this._reconcileDebounceHandle);
    }
    this._reconcileDebounceHandle = setTimeout(() => {
      this._reconcileDebounceHandle = null;
      this._reconcileQueueOrder();
    }, RECONCILE_DEBOUNCE_MS);
  }

  // Filters and narrows the server response to active (non-resolved) issues with valid IDs and
  // known states — the same invariant enforced by loadIssues so that resolved states never enter
  // issues() and _reconcileQueueOrder cannot drift from loadIssues behaviour. Narrows the generated
  // schema type to the domain IssueSummary without a cast; the isKnownState type guard provides the
  // IssueState narrowing within the loop body.
  private _activeIssuesOnly(items: GeneratedIssueSummary[]): IssueSummary[] {
    const result: IssueSummary[] = [];
    for (const i of items) {
      if (!SAFE_ID_RE.test(i.id) || !isKnownState(i.state)) {
        continue;
      }
      if (isResolvedState(i.state) && !(i.state === 'completed' && i.awaitsPostmortem === true)) {
        continue;
      }
      result.push(this._toDomainIssueSummary(i, i.state));
    }
    return result;
  }

  private _getDetail(id: string): Observable<IssueDetail> {
    return this._http.get<ServedIssueDetail>(`/api/issues/${encodeURIComponent(id)}`).pipe(
      map((detail) => ({ ...detail, summary: this._toDomainIssueSummary(detail.summary, detail.state) })),
    );
  }

  // Maps a generated schema IssueSummary to the domain IssueSummary. Callers must pass the state
  // already narrowed to IssueState (via isKnownState type guard) to avoid an unsafe cast.
  // The generated schema uses number | string for numeric fields (openapi-typescript widens integer
  // formats); _toFiniteNumber normalizes them to the domain's stricter number type.
  private _toDomainIssueSummary(i: GeneratedIssueSummary, state: IssueState): IssueSummary {
    return {
      id: i.id,
      issueNumber: this._toFiniteNumber(i.issueNumber),
      title: i.title,
      state,
      repositorySlug: i.repositorySlug,
      detectedAt: i.detectedAt,
      url: i.url,
      failureClassification: i.failureClassification ?? undefined,
      // null is a valid domain value here (unknown eligibility), passed through intentionally;
      // unlike failureClassification, null is NOT coerced to undefined.
      repositoryEligibilityStatus: i.repositoryEligibilityStatus,
      runStats: i.runStats == null ? null : {
        runCount: this._toFiniteNumber(i.runStats.runCount),
        durationMs: i.runStats.durationMs === null ? null : this._toFiniteNumber(i.runStats.durationMs),
        numTurns: i.runStats.numTurns === null ? null : this._toFiniteNumber(i.runStats.numTurns),
        totalCostUsd: i.runStats.totalCostUsd === null ? null : this._toFiniteNumber(i.runStats.totalCostUsd),
        inputTokens: this._toTokenTotal(i.runStats.inputTokens),
        outputTokens: this._toTokenTotal(i.runStats.outputTokens),
      },
      pullRequestUrl: i.pullRequestUrl ?? null,
      providerType: i.providerType ?? null,
      publishPhase: toPublishPhase(i.publishPhase),
      checksOutcome: i.checksOutcome ?? null,
      reviewOutcome: i.reviewOutcome ?? null,
      reviewSkippedReason: i.reviewSkippedReason ?? null,
      mergeOutcome: i.mergeOutcome ?? null,
      mergeSkippedReason: i.mergeSkippedReason ?? null,
      rebaseOutcome: i.rebaseOutcome ?? null,
      rebaseSkippedReason: i.rebaseSkippedReason ?? null,
      revisionTriggerKind: toRevisionTriggerKind(i.revisionTriggerKind),
      repositoryId: i.repositoryId,
      enteredStateAt: i.enteredStateAt,
      round: this._toRound(i.round),
      questionPostStatus: toQuestionPostStatus(i.questionPostStatus),
      questionCommentUrl: i.questionCommentUrl ?? null,
      postmortemSkippedReason: toPostmortemSkippedReason(i.postmortemSkippedReason),
      postmortemFailureCategory: i.postmortemFailureCategory ?? null,
      startedAt: i.startedAt ?? null,
      holdsSlot: i.holdsSlot === true,
      pullRequestMerged: i.pullRequestMerged ?? null,
      blockedBy: (i.blockedBy ?? []).map((n) => this._toFiniteNumber(n)),
      awaitsPostmortem: i.awaitsPostmortem === true,
      conflictWaitsFor: i.conflictWaitsFor == null ? null : this._toFiniteNumber(i.conflictWaitsFor),
      pullRequestMarkedReady: i.pullRequestMarkedReady,
      failingCheckNames: i.failingCheckNames ?? null,
      ...(i.lifecycle ? { lifecycle: i.lifecycle.map(toLifecycleStep) } : {}),
      ...toPlacement(i),
    };
  }

  // A round starts at 1; a value that is not a positive integer (or none, from an older server) reads as the first.
  private _toRound(value: number | string | undefined): number {
    const n = Number(value);
    return Number.isInteger(n) && n >= 1 ? n : 1;
  }

  // Coerces a number | string to a finite number. Non-finite results (NaN, Infinity) degrade to 0
  // so that domain state never contains NaN — which is typed as number but renders as "NaN" in the UI.
  private _toFiniteNumber(value: number | string): number {
    const n = Number(value);
    return Number.isFinite(n) ? n : 0;
  }

  private _toTokenTotal(tokens: GeneratedTokenTotal): TokenTotal {
    return {
      total: this._toFiniteNumber(tokens.total),
      knownRunCount: this._toFiniteNumber(tokens.knownRunCount),
      unknownRunCount: this._toFiniteNumber(tokens.unknownRunCount),
    };
  }

  // Filters generated schema items to those with valid IDs and known states, then maps to domain
  // IssueSummary. Used by the resolved page path where state may be resolved (unlike _activeIssuesOnly).
  private _toSafeDomainItems(items: GeneratedIssueSummary[]): IssueSummary[] {
    const result: IssueSummary[] = [];
    for (const i of items) {
      if (!SAFE_ID_RE.test(i.id) || !isKnownState(i.state)) {
        continue;
      }
      result.push(this._toDomainIssueSummary(i, i.state));
    }
    return result;
  }

  // Refetches GET /api/issues and replaces issues() with the server's array order, treating that
  // order as authoritative for dispatch priority (ADR 0067). Does NOT touch initialLoading or
  // _loadErrorSignal — those are owned by the initial-load path (loadIssues). A failed reconcile
  // sets _queueOrderStaleSignal to disclose bounded staleness; a successful reconcile clears it.
  // A latest-wins _reconcileRequestToken guards against a stale late response installing a wrong
  // order — the one defect that would silently recreate the drift bug this method was added to fix.
  private _reconcileQueueOrder(): void {
    this._reconcileRequestToken += 1;
    const token = this._reconcileRequestToken;

    this._http.get<PagedIssues>('/api/issues').subscribe({
      next: (response) => {
        if (token !== this._reconcileRequestToken) {
          return;
        }
        this.issues.set(this._activeIssuesOnly(response.items));
        this._queueOrderStaleSignal.set(false);
      },
      error: (err: HttpErrorResponse) => {
        if (token !== this._reconcileRequestToken) {
          return;
        }
        if (!this.initialLoading()) {
          console.error(err);
          this._queueOrderStaleSignal.set(true);
        }
      },
    });
  }

  private _fetchResolvedPage(
    cursor: string | null,
    isFirstPage: boolean,
    requestToken: number,
  ): void {
    let params = new HttpParams();
    for (const s of RESOLVED_STATES) {
      params = params.append('states', s);
    }
    if (cursor !== null) {
      params = params.set('cursor', cursor);
    }
    const repositoryId = this._resolvedRepositoryId();
    if (repositoryId !== null) {
      params = params.set('repositoryId', repositoryId);
    }
    const search = this._resolvedSearchSignal().trim();
    if (search !== '') {
      params = params.set('search', search);
    }
    const outcome = this._resolvedOutcomeSignal();
    if (outcome !== 'all') {
      params = params.set('merged', outcome === 'merged');
    }

    this._http.get<PagedIssues>('/api/issues', { params }).subscribe({
      next: (page) => {
        if (requestToken !== this._resolvedRequestToken) {
          return;
        }
        const items = page.items ?? [];
        const safeItems = this._toSafeDomainItems(items);
        if (isFirstPage) {
          this._resolvedIssuesSignal.set(safeItems);
        } else {
          const existing = this._resolvedIssuesSignal();
          const existingIds = new Set(existing.map(i => i.id));
          const newItems = safeItems.filter(i => !existingIds.has(i.id));
          this._resolvedIssuesSignal.set([...existing, ...newItems]);
        }
        this._resolvedCursor.set(page.nextCursor);
        if (isFirstPage) {
          this._resolvedLoaded = true;
          this.resolvedLoading.set(false);
        } else {
          this.resolvedLoadingMore.set(false);
        }
      },
      error: (err: HttpErrorResponse) => {
        console.error(err);
        if (isFirstPage) {
          this._resolvedErrorSignal.set(LOAD_RESOLVED_ERROR);
          this.resolvedLoading.set(false);
        } else {
          this._resolvedLoadMoreErrorSignal.set(LOAD_MORE_RESOLVED_ERROR);
          this.resolvedLoadingMore.set(false);
        }
      },
    });
  }
}
