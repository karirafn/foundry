import {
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
import { Subscription } from 'rxjs';
import { SuggestionSignalRService } from '../../../core/services/suggestion-signalr.service';
import { SideSheetComponent } from '../../../shared/components/side-sheet/side-sheet';
import { AccountService } from '../../settings/accounts/account.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { AuditStripComponent } from '../audit-strip/audit-strip';
import { SuggestionListComponent, SuggestionOpenRequest } from '../suggestion-list/suggestion-list';
import {
  SUGGESTION_SHEET_TITLE_ID,
  SuggestionSheetComponent,
} from '../suggestion-sheet/suggestion-sheet';
import {
  ALL_TARGETS,
  FOUNDRY_TARGET,
  STATE_FILTERS,
  STATE_LABELS,
  SuggestionListItem,
  SuggestionStateFilter,
  SuggestionTargetFilter,
  matchesFilters,
  stateParams,
} from '../suggestion.model';
import {
  SUGGESTION_PAGE_MAX,
  SUGGESTION_PAGE_SIZE,
  SuggestionQuery,
  SuggestionService,
} from '../suggestion.service';

const SKELETON_COUNT = 4;
const LOAD_ERROR = 'Failed to load suggestions';
const LOAD_MORE_ERROR = 'Failed to load more suggestions';
const EMPTY_MESSAGE =
  'No suggestions yet. The improvement roles raise them as they review finished work.';
const EMPTY_FILTERED_MESSAGE = 'No suggestions match these filters.';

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
  imports: [AuditStripComponent, SuggestionListComponent, SideSheetComponent, SuggestionSheetComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './suggestions-page.html',
  styleUrl: './suggestions-page.scss',
})
export class SuggestionsPageComponent implements OnInit {
  private readonly _service = inject(SuggestionService);
  private readonly _signalR = inject(SuggestionSignalRService);
  private readonly _accounts = inject(AccountService);
  private readonly _repositories = inject(RepositoryService);
  private readonly _host: HTMLElement = inject(ElementRef<HTMLElement>).nativeElement;

  protected readonly stateFilters = STATE_FILTERS;
  protected readonly skeletonPlaceholders = Array.from({ length: SKELETON_COUNT }, (_, i) => i);
  protected readonly sheetTitleId = SUGGESTION_SHEET_TITLE_ID;

  protected readonly stateFilter: WritableSignal<SuggestionStateFilter> = signal('all');
  protected readonly targetFilter: WritableSignal<SuggestionTargetFilter> = signal(ALL_TARGETS);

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

  protected readonly showStateReason: Signal<boolean> = computed(
    () => this.stateFilter() === 'withdrawn_stale',
  );
  protected readonly emptyMessage: Signal<string> = computed(() =>
    this.stateFilter() === 'all' && this.targetFilter() === ALL_TARGETS
      ? EMPTY_MESSAGE
      : EMPTY_FILTERED_MESSAGE,
  );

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

  private _listSub: Subscription | null = null;

  constructor() {
    this._signalR.updated.pipe(takeUntilDestroyed()).subscribe((item) => this.applyUpdate(item));
    this._signalR.reconnected.pipe(takeUntilDestroyed()).subscribe(() => this._refetchLoaded());
    inject(DestroyRef).onDestroy(() => this._listSub?.unsubscribe());
  }

  ngOnInit(): void {
    this._load();
    void this._loadRepositories();
  }

  protected setStateFilter(value: string): void {
    this.stateFilter.set(value as SuggestionStateFilter);
    this._load();
  }

  protected setTargetFilter(value: string): void {
    this.targetFilter.set(value);
    this._load();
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
    const items = this._items();
    const index = items.findIndex((i) => i.id === item.id);
    const matches = matchesFilters(item, this.stateFilter(), this.targetFilter());
    if (item.id === this._paneId()) {
      this._lastSummary.set(item);
    }

    if (index >= 0) {
      const previous = items[index];
      this._items.set(
        matches
          ? items.map((i) => (i.id === item.id ? item : i))
          : items.filter((i) => i.id !== item.id),
      );
      if (previous.state !== item.state) {
        this._announceState(item);
      }
      return;
    }

    // Ranking is the server's, so a suggestion new to this view is placed by refetching.
    if (matches && !this.loading()) {
      this._refetchLoaded();
      this._announceState(item);
    }
  }

  private _announceState(item: SuggestionListItem): void {
    this.announcement.set(
      `Suggestion "${item.title}" is now ${STATE_LABELS[item.state].toLowerCase()}`,
    );
  }

  private _query(): SuggestionQuery {
    const target = this.targetFilter();
    return {
      states: stateParams(this.stateFilter()),
      target: target === ALL_TARGETS ? null : target,
      cursor: null,
    };
  }

  private _load(): void {
    this._listSub?.unsubscribe();
    this._items.set([]);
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
        this.loading.set(false);
        const count = page.items.length;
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
  private _refetchLoaded(): void {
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
        this._items.set(page.items);
        this._nextCursor.set(page.nextCursor);
      },
      // The rows on screen stay; the next update or reconnect refetches again.
      error: () => undefined,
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
