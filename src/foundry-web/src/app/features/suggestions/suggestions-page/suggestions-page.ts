import { DOCUMENT } from '@angular/common';
import {
  ApplicationRef,
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  OnInit,
  Signal,
  WritableSignal,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router } from '@angular/router';
import { Subscription } from 'rxjs';
import { SuggestionSignalRService } from '../../../core/services/suggestion-signalr.service';
import { EmptyStateComponent } from '../../../shared/components/empty-state/empty-state';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { SideSheetComponent } from '../../../shared/components/side-sheet/side-sheet';
import { AccountService } from '../../settings/accounts/account.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { AuditStripComponent } from '../audit-strip/audit-strip';
import { SuggestionCountService } from '../suggestion-count.service';
import { SuggestionListComponent, SuggestionOpenRequest } from '../suggestion-list/suggestion-list';
import {
  SUGGESTION_SHEET_TITLE_ID,
  SuggestionSheetComponent,
} from '../suggestion-sheet/suggestion-sheet';
import {
  ALL_TARGETS,
  FOUNDRY_TARGET,
  STATE_FILTERS,
  SuggestionChange,
  SuggestionListItem,
  SuggestionStateFilter,
  SuggestionTargetFilter,
  matchesFilters,
  stateLabel,
  stateParams,
} from '../suggestion.model';
import {
  SUGGESTION_PAGE_MAX,
  SUGGESTION_PAGE_SIZE,
  SuggestionQuery,
  SuggestionService,
} from '../suggestion.service';

const LOAD_ERROR = "Couldn't load suggestions.";
const LOAD_MORE_ERROR = "Couldn't load more suggestions.";
const EMPTY_DETAIL = 'No suggestions yet. The improvement roles raise them as they review finished work.';
const EMPTY_MESSAGE = 'No suggestions yet. The improvement roles raise them as they review finished work';
const EMPTY_FILTERED_MESSAGE = 'No suggestions match these filters';
const EMPTY_RUN_MESSAGE = "No suggestions match this audit's changes";
const EMPTY_PENDING_MESSAGE = 'Nothing waiting on you';

// Longer than --fd-motion-exit (180ms) and the 200ms reduced-motion fade of .fd-board-collapse and
// .fd-board-moved in styles/_motion.scss, so a row's animation has ended before its mark is dropped.
const MOTION_DONE_MS = 240;
// Longer than --fd-motion-enter (240ms) and the 200ms reduced-motion arrival fade, so a row's arrival
// animation has ended before its mark is dropped and a later fold can play.
const ENTER_DONE_MS = 280;
const CHANGE_CHIPS: Readonly<Record<SuggestionChange, string>> = {
  raised: 'Raised by one audit',
  resighted: 'Re-sighted by one audit',
  withdrawn: 'Withdrawn by one audit',
};
const CHANGED_CHIP = 'Changed by one audit';

function isChange(value: string): value is SuggestionChange {
  return Object.hasOwn(CHANGE_CHIPS, value);
}

export type SuggestionView = 'pending' | 'all';

function suggestions(count: number): string {
  return `${count} suggestion${count === 1 ? '' : 's'}`;
}

interface TargetOption {
  readonly value: SuggestionTargetFilter;
  readonly label: string;
}

/**
 * The audit's status strip, then the improvement roles' suggestions, in the server's ranking (the page never re-sorts), filtered
 * by state and target. Live `SuggestionUpdated` messages update rows in place; a row opens the
 * suggestion's side sheet, and closing the sheet returns focus to that row.
 */
@Component({
  selector: 'fd-suggestions-page',
  imports: [
    EmptyStateComponent,
    LoadErrorComponent,
    SkeletonComponent,
    AuditStripComponent,
    SuggestionListComponent,
    SideSheetComponent,
    SuggestionSheetComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './suggestions-page.html',
  styleUrl: './suggestions-page.scss',
})
export class SuggestionsPageComponent implements OnInit {
  private readonly _service = inject(SuggestionService);
  private readonly _signalR = inject(SuggestionSignalRService);
  private readonly _accounts = inject(AccountService);
  private readonly _repositories = inject(RepositoryService);
  private readonly _counts = inject(SuggestionCountService);
  private readonly _route = inject(ActivatedRoute);
  private readonly _router = inject(Router);
  private readonly _document = inject(DOCUMENT);
  private readonly _appRef = inject(ApplicationRef);
  private readonly _host: HTMLElement = inject(ElementRef<HTMLElement>).nativeElement;

  // Pending is the open view; the State select only narrows the All view, so it never offers 'open'.
  protected readonly stateFilters = STATE_FILTERS.filter((f) => f.value !== 'open');
  protected readonly pendingCount: Signal<number | null> = this._counts.pendingCount;
  protected readonly sheetTitleId = SUGGESTION_SHEET_TITLE_ID;

  protected readonly view: WritableSignal<SuggestionView> = signal('pending');
  protected readonly stateFilter: WritableSignal<SuggestionStateFilter> = signal('all');
  protected readonly targetFilter: WritableSignal<SuggestionTargetFilter> = signal(ALL_TARGETS);

  /** The worker run whose changes the list is filtered to; forces the All view. */
  protected readonly run: WritableSignal<string | null> = signal(null);
  /** The URL's change token, passed through as is: the server rejects one it does not know. */
  private readonly _change: WritableSignal<string | null> = signal(null);
  protected readonly runChip: Signal<string | null> = computed(() => {
    if (this.run() === null) {
      return null;
    }
    const change = this._change();
    return change !== null && isChange(change) ? CHANGE_CHIPS[change] : CHANGED_CHIP;
  });
  /** Rows that arrived through a live update; they enter once. */
  protected readonly arrivedIds: WritableSignal<ReadonlySet<string>> = signal(new Set());
  /** Rows that changed place in a refetch that could not glide; they fade in once. */
  protected readonly movedIds: WritableSignal<ReadonlySet<string>> = signal(new Set());
  /** Rows that left the Pending view and are folding away. */
  protected readonly leavingIds: WritableSignal<ReadonlySet<string>> = signal(new Set());

  protected readonly targetOptions: Signal<readonly TargetOption[]> = computed(() => [
    { value: ALL_TARGETS, label: 'All' },
    { value: FOUNDRY_TARGET, label: 'Foundry' },
    ...this._repositories.repositories().map((r) => ({ value: r.id, label: r.slug })),
  ]);

  private readonly _items: WritableSignal<SuggestionListItem[]> = signal([]);
  protected readonly items: Signal<SuggestionListItem[]> = this._items.asReadonly();
  private readonly _nextCursor: WritableSignal<string | null> = signal(null);
  protected readonly hasMore: Signal<boolean> = computed(() => this._nextCursor() !== null);
  protected readonly loading: WritableSignal<boolean> = signal(true);
  protected readonly loadError: WritableSignal<string | null> = signal(null);
  protected readonly loadingMore: WritableSignal<boolean> = signal(false);
  protected readonly loadMoreError: WritableSignal<string | null> = signal(null);

  private readonly _total: WritableSignal<number> = signal(0);
  private readonly _allTotal: WritableSignal<number | null> = signal(null);

  /** The one owner of which states the list shows. */
  private readonly _effectiveState: Signal<SuggestionStateFilter> = computed(() =>
    this.view() === 'pending' ? 'open' : this.stateFilter(),
  );

  protected readonly showStateReason: Signal<boolean> = computed(
    () => this._effectiveState() === 'withdrawn_stale',
  );
  protected readonly targetLabel: Signal<string | null> = computed(() => {
    const target = this.targetFilter();
    return target === ALL_TARGETS
      ? null
      : (this.targetOptions().find((o) => o.value === target)?.label ?? null);
  });
  protected readonly emptyMessage: Signal<string> = computed(() => {
    if (this.run() !== null) {
      return EMPTY_RUN_MESSAGE;
    }
    if (this.view() === 'pending') {
      return EMPTY_PENDING_MESSAGE;
    }
    return this.stateFilter() === 'all' && this.targetFilter() === ALL_TARGETS
      ? EMPTY_MESSAGE
      : EMPTY_FILTERED_MESSAGE;
  });
  /** Under an empty Pending view, where the other suggestions are; null until the all-states total arrives. */
  protected readonly emptyPendingDetail: Signal<string | null> = computed(() => {
    const total = this._allTotal();
    if (total === null) {
      return null;
    }
    const label = this.targetLabel();
    if (total > 0) {
      const noun = suggestions(total);
      return `${label === null ? noun : `${noun} for ${label}`} ${total === 1 ? 'is' : 'are'} under All`;
    }
    return label === null ? EMPTY_DETAIL : `No suggestions for ${label} yet.`;
  });
  protected readonly showAllAction: Signal<boolean> = computed(() => (this._allTotal() ?? 0) > 0);
  protected readonly targetResult: Signal<string | null> = computed(() => {
    const label = this.targetLabel();
    if (
      label === null ||
      this.loading() ||
      this.loadError() !== null ||
      this._items().length === 0
    ) {
      return null;
    }
    return this.view() === 'pending'
      ? `${this._total()} pending for ${label}`
      : `${suggestions(this._total())} for ${label}`;
  });

  // The hub dropped or failed to start, so live updates may have been missed. 'disconnected' is only
  // the moment before the first start, so the notice does not flash on load.
  protected readonly stale: Signal<boolean> = computed(
    () => this._signalR.connectionStatus() === 'reconnecting',
  );

  /** Always-mounted polite live region text. */
  protected readonly announcement: WritableSignal<string> = signal('');

  private readonly _openId: WritableSignal<string | null> = signal(null);
  protected readonly isOpen: Signal<boolean> = computed(() => this._openId() !== null);
  protected readonly selectedId: Signal<string | null> = this._openId.asReadonly();
  /** The sheet's suggestion: kept after closing, so the content stays while the sheet animates out. */
  private readonly _paneId: WritableSignal<string | null> = signal(null);
  protected readonly paneId: Signal<string | null> = this._paneId.asReadonly();
  private readonly _lastSummary: WritableSignal<SuggestionListItem | null> = signal(null);
  protected readonly paneSummary: Signal<SuggestionListItem | null> = computed(() => {
    const id = this._paneId();
    if (id === null) {
      return null;
    }
    const remembered = this._lastSummary();
    return this._items().find((i) => i.id === id) ?? (remembered?.id === id ? remembered : null);
  });
  private _invoker: HTMLElement | null = null;

  private _started = false;
  private readonly _timers = new Set<ReturnType<typeof setTimeout>>();
  private _listSub: Subscription | null = null;
  private _allTotalSub: Subscription | null = null;

  constructor() {
    this._signalR.updated.pipe(takeUntilDestroyed()).subscribe((item) => this.applyUpdate(item));
    this._signalR.reconnected.pipe(takeUntilDestroyed()).subscribe(() => {
      this._refetchLoaded();
      this._refreshAllTotalWhenEmpty();
    });
    this._route.queryParamMap.pipe(takeUntilDestroyed()).subscribe((params) => {
      const run = params.get('run');
      // A change without a run is ignored: the server rejects it.
      const change = run === null ? null : params.get('change');
      const first = !this._started;
      if (!first && run === this.run() && change === this._change()) {
        return;
      }
      this._started = true;
      this.run.set(run);
      this._change.set(change);
      if (run !== null) {
        this.view.set('all');
      }
      this._load();
    });
    inject(DestroyRef).onDestroy(() => {
      this._clearTimers();
      this._listSub?.unsubscribe();
      this._allTotalSub?.unsubscribe();
    });
  }

  ngOnInit(): void {
    void this._loadRepositories();
  }

  protected setView(view: SuggestionView): void {
    if (this.view() === view) {
      return;
    }
    this.view.set(view);
    this.stateFilter.set('all');
    if (view === 'pending' && this.run() !== null) {
      this._clearRunLocally();
      void this._setRunParams(null, null);
    }
    this._load();
  }

  protected clearRun(): void {
    this._clearRunLocally();
    void this._setRunParams(null, null);
    this._load();
  }

  protected setStateFilter(value: string): void {
    this.stateFilter.set(value as SuggestionStateFilter);
    this._load();
  }

  protected setTargetFilter(value: string): void {
    this.targetFilter.set(value);
    this._load();
  }

  private _clearRunLocally(): void {
    this.run.set(null);
    this._change.set(null);
  }

  private _setRunParams(run: string | null, change: string | null): Promise<boolean> {
    return this._router.navigate([], {
      relativeTo: this._route,
      queryParams: { run, change },
      queryParamsHandling: 'merge',
    });
  }

  protected retryLoad(): void {
    this._load();
  }

  protected loadMore(): void {
    const cursor = this._nextCursor();
    if (cursor === null || this.loadingMore()) {
      return;
    }
    this.loadingMore.set(true);
    this.loadMoreError.set(null);
    this._listSub?.unsubscribe();
    this._listSub = this._service.list({ ...this._query(), cursor }).subscribe({
      next: (page) => {
        const before = this._items().length;
        const known = new Set(this._items().map((i) => i.id));
        // A row that moved between pages since the first one loaded is shown once, where it was first seen.
        const added = page.items.filter((i) => !known.has(i.id));
        this._items.update((items) => [...items, ...added]);
        this._nextCursor.set(page.nextCursor);
        this._total.set(page.total);
        this.loadingMore.set(false);
        const total = before + added.length;
        this.announcement.set(
          `Loaded ${added.length} more suggestion${added.length === 1 ? '' : 's'} (${total} total)`,
        );
      },
      error: () => {
        this.loadingMore.set(false);
        this.loadMoreError.set(LOAD_MORE_ERROR);
      },
    });
  }

  protected open(request: SuggestionOpenRequest): void {
    this._invoker = request.invoker;
    this._lastSummary.set(this._items().find((i) => i.id === request.id) ?? null);
    this._openId.set(request.id);
    this._paneId.set(request.id);
  }

  protected close(): void {
    const id = this._openId();
    if (id === null) {
      return;
    }
    this._openId.set(null);
    this._returnFocus(id);
  }

  /** Applies a changed suggestion: a live update, or the result of an action in the sheet. */
  applyUpdate(item: SuggestionListItem): void {
    // matchesFilters cannot tell whether a pushed row belongs to the run, so the server decides.
    if (this.run() !== null) {
      if (item.id === this._paneId()) {
        this._lastSummary.set(item);
      }
      const shown = this._items().find((i) => i.id === item.id);
      if (shown !== undefined && shown.state !== item.state) {
        this._announceState(item);
      }
      this._refetchLoaded(true);
      return;
    }
    const items = this._items();
    const index = items.findIndex((i) => i.id === item.id);
    const matches = matchesFilters(item, this._effectiveState(), this.targetFilter());
    if (item.id === this._paneId()) {
      this._lastSummary.set(item);
    }

    if (index >= 0) {
      const previous = items[index];
      const leaves = !matches;
      // Under Pending a row that leaves folds away first; it is dropped once the fold is done.
      const folds = leaves && this.view() === 'pending';
      this._items.set(
        matches || folds
          ? items.map((i) => (i.id === item.id ? item : i))
          : items.filter((i) => i.id !== item.id),
      );
      if (leaves) {
        this._total.update((t) => Math.max(0, t - 1));
      }
      if (folds) {
        this._fold(item.id);
      }
      if (previous.state !== item.state) {
        this._announceState(item);
      }
      this._refreshAllTotalWhenEmpty();
      return;
    }

    // Ranking is the server's, so a suggestion new to this view is placed by refetching.
    if (matches && !this.loading()) {
      this._refetchLoaded(true);
      this._announceState(item);
    }
    this._refreshAllTotalWhenEmpty();
  }

  private _announceState(item: SuggestionListItem): void {
    this.announcement.set(
      `Suggestion "${item.title}" is now ${stateLabel(item.state).toLowerCase()}`,
    );
  }

  private _fold(id: string): void {
    this.leavingIds.update((ids) => new Set(ids).add(id));
    this._later(() => {
      this._items.update((items) => items.filter((i) => i.id !== id));
      this.leavingIds.update((ids) => new Set([...ids].filter((x) => x !== id)));
      this._refreshAllTotalWhenEmpty();
    }, MOTION_DONE_MS);
  }

  private _later(action: () => void, ms: number): void {
    const handle = setTimeout(() => {
      this._timers.delete(handle);
      action();
    }, ms);
    this._timers.add(handle);
  }

  private _clearTimers(): void {
    for (const handle of this._timers) {
      clearTimeout(handle);
    }
    this._timers.clear();
  }

  private _query(): SuggestionQuery {
    const target = this.targetFilter();
    return {
      run: this.run(),
      change: this._change(),
      states: stateParams(this._effectiveState()),
      target: target === ALL_TARGETS ? null : target,
      cursor: null,
    };
  }

  private _load(): void {
    this._clearTimers();
    this.leavingIds.set(new Set());
    this.arrivedIds.set(new Set());
    this.movedIds.set(new Set());
    this._listSub?.unsubscribe();
    this._allTotalSub?.unsubscribe();
    this._allTotal.set(null);
    this._items.set([]);
    this._total.set(0);
    this._nextCursor.set(null);
    this.loadError.set(null);
    this.loadMoreError.set(null);
    this.loadingMore.set(false);
    this.loading.set(true);
    this.announcement.set('Loading suggestions…');
    this._listSub = this._service.list(this._query()).subscribe({
      next: (page) => {
        this._items.set(page.items);
        this._nextCursor.set(page.nextCursor);
        this._total.set(page.total);
        this.loading.set(false);
        const count = page.items.length;
        this._refreshAllTotalWhenEmpty();
        this.announcement.set(
          count === 0 ? this.emptyMessage() : `Loaded ${count} suggestion${count === 1 ? '' : 's'}`,
        );
      },
      error: () => {
        this.loading.set(false);
        this.loadError.set(LOAD_ERROR);
        this.announcement.set('');
      },
    });
  }

  /** Refetches the range already shown, in one request, so the server's order holds without a skeleton. */
  private _refetchLoaded(live = false): void {
    if (this.loading() || this.loadError() !== null) {
      return;
    }
    const limit = Math.min(
      SUGGESTION_PAGE_MAX,
      Math.max(SUGGESTION_PAGE_SIZE, this._items().length + 1),
    );
    this._listSub?.unsubscribe();
    this.loadingMore.set(false);
    this._listSub = this._service.list({ ...this._query(), limit }).subscribe({
      next: (page) => {
        this._nextCursor.set(page.nextCursor);
        this._total.set(page.total);
        this._showRefetched(page.items, live);
      },
      // The rows on screen stay; the next update or reconnect refetches again.
      error: () => undefined,
    });
  }

  /**
   * Shows a refetched range. Rows that changed place glide in a View Transition when the browser and
   * the page allow it; otherwise the rows are set directly and the rows that changed place fade in. A
   * row new to a live refetch enters once.
   */
  private _showRefetched(next: SuggestionListItem[], live: boolean): void {
    const previous = this._items();
    const known = new Set(previous.map((i) => i.id));
    const arrived = live ? next.filter((i) => !known.has(i.id)).map((i) => i.id) : [];
    const reordered =
      previous.length > 0 && previous.map((i) => i.id).join() !== next.map((i) => i.id).join();
    if (reordered && this._canGlide()) {
      const transition = this._document.startViewTransition!(() => {
        this._items.set(next);
        this._appRef.tick();
      });
      transition.ready.catch(() => undefined);
      transition.updateCallbackDone.catch(() => undefined);
      transition.finished.catch(() => undefined);
      return;
    }
    if (arrived.length > 0) {
      this.arrivedIds.update((ids) => new Set([...ids, ...arrived]));
      this._later(
        () => this.arrivedIds.update((ids) => new Set([...ids].filter((x) => !arrived.includes(x)))),
        ENTER_DONE_MS,
      );
    }
    if (reordered) {
      this._markMoved(movedIds(previous, next));
    }
    this._items.set(next);
  }

  private _markMoved(ids: readonly string[]): void {
    if (ids.length === 0) {
      return;
    }
    this.movedIds.set(new Set(ids));
    this._later(() => this.movedIds.set(new Set()), MOTION_DONE_MS);
  }

  private _canGlide(): boolean {
    const view = this._document.defaultView;
    return (
      typeof this._document.startViewTransition === 'function' &&
      this._document.visibilityState === 'visible' &&
      !(
        typeof view?.matchMedia === 'function' &&
        view.matchMedia('(prefers-reduced-motion: reduce)').matches
      ) &&
      !this.isOpen()
    );
  }

  /**
   * An empty Pending view matches no update, so the count of suggestions under All is refetched on every
   * update and reconnect; the latest request wins, and a failed one leaves the count unknown.
   */
  private _refreshAllTotalWhenEmpty(): void {
    if (
      this.view() !== 'pending' ||
      this.loading() ||
      this.loadError() !== null ||
      this._items().length > 0
    ) {
      return;
    }
    const target = this.targetFilter();
    this._allTotalSub?.unsubscribe();
    this._allTotalSub = this._service
      .list({ states: [], target: target === ALL_TARGETS ? null : target, cursor: null, limit: 1 })
      .subscribe({
        next: (page) => this._allTotal.set(page.total),
        error: () => this._allTotal.set(null),
      });
  }

  private async _loadRepositories(): Promise<void> {
    if ((await this._accounts.loadAccounts()) === 'failed') {
      return;
    }
    await this._repositories.loadAllRepositories(this._accounts.accounts().map((a) => a.id));
  }

  // The invoking row may have re-rendered or left the list while the sheet was open; then the row's
  // new button takes focus, or the page heading.
  private _returnFocus(id: string): void {
    const invoker = this._invoker;
    this._invoker = null;
    const row =
      Array.from(this._host.querySelectorAll<HTMLElement>('[data-suggestion-id]'))
        .find((el) => el.dataset['suggestionId'] === id)
        ?.querySelector<HTMLElement>('button') ?? null;
    const target =
      (invoker?.isConnected ? invoker : null) ?? row ?? this._host.querySelector<HTMLElement>('h1');
    target?.focus();
  }
}

/**
 * The rows in both ranges whose order relative to each other changed. A row that only shifted because
 * another arrived or left above it has not moved.
 */
function movedIds(previous: readonly SuggestionListItem[], next: readonly SuggestionListItem[]): string[] {
  const nextIds = new Set(next.map((i) => i.id));
  const known = new Set(previous.map((i) => i.id));
  const before = previous.map((i) => i.id).filter((id) => nextIds.has(id));
  const after = next.map((i) => i.id).filter((id) => known.has(id));
  return after.filter((id, index) => before[index] !== id);
}
