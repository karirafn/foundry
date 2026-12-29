import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, OnInit, Signal, computed, inject, signal, viewChild } from '@angular/core';
import { EmptyStateComponent } from '../../../shared/components/empty-state/empty-state';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { IssueService } from '../issue.service';
import { ResolvedOutcome } from '../resolved-filters';
import { DatePipe } from '@angular/common';
import { BoardRowComponent } from '../../board/board-row/board-row';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { postmortemLine, postmortemState } from '../../issue-page/pane-postmortem/postmortem-line';
import { IssueSummary } from '../issue.model';
import { AccountService } from '../../settings/accounts/account.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { formatHistoryMarker } from './history-marker.format';

const SEARCH_DEBOUNCE_MS = 300;
const NO_MATCH_MESSAGE = 'No completed issues match';
const EMPTY_MESSAGE = 'No completed issues yet. Issues appear here once Foundry finishes them.';

/** History: completed issues, newest first, each as the board's row. */
@Component({
  selector: 'fd-history-page',
  imports: [
    BoardRowComponent,
    LifecycleBarComponent,
    DatePipe,
    EmptyStateComponent,
    LoadErrorComponent,
    SkeletonComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './history-page.html',
  styleUrl: './history-page.scss',
})
export class HistoryPageComponent implements OnInit {
  protected readonly issueService = inject(IssueService);
  private readonly _accounts = inject(AccountService);
  private readonly _repositories = inject(RepositoryService);
  private readonly _destroyRef = inject(DestroyRef);
  private _searchTimer: ReturnType<typeof setTimeout> | null = null;
  private readonly _resolvedHeading = viewChild.required<ElementRef<HTMLHeadingElement>>('resolvedHeading');

  // The count before the latest Load more, so the announcement can name how many it added.
  private _preLoadMoreCount = 0;

  // The repository last chosen, kept so its option and name survive a list with no rows.
  private readonly _chosen = signal<{ id: string; slug: string } | null>(null);

  // The configured repositories plus any seen in a loaded row, so a removed repository can be chosen.
  protected readonly repositoryOptions: Signal<{ id: string; slug: string }[]> = computed(() => {
    const byId = new Map<string, string>();
    for (const r of this._repositories.repositories()) {
      byId.set(r.id, r.slug);
    }
    for (const i of this.issueService.resolvedIssues()) {
      if (!byId.has(i.repositoryId)) {
        byId.set(i.repositoryId, i.repositorySlug);
      }
    }
    const chosen = this._chosen();
    if (chosen !== null && !byId.has(chosen.id)) {
      byId.set(chosen.id, chosen.slug);
    }
    return [...byId].map(([id, slug]) => ({ id, slug })).sort((a, b) => a.slug.localeCompare(b.slug));
  });

  // What the field shows; the service holds what was last applied.
  protected readonly searchText = signal(this.issueService.resolvedSearch());

  protected readonly searchOrOutcomeSet: Signal<boolean> = computed(
    () => this.issueService.resolvedSearch().trim() !== '' || this.issueService.resolvedOutcome() !== 'all',
  );

  protected readonly chosenSlug: Signal<string | null> = computed(() => {
    const id = this.issueService.resolvedRepositoryId();
    return id === null ? null : (this.repositoryOptions().find((o) => o.id === id)?.slug ?? null);
  });

  protected readonly announcement: Signal<string> = computed(() => {
    if (this.issueService.resolvedLoading()) {
      return 'Loading resolved issues…';
    }
    if (this.issueService.resolvedError() !== null) {
      return '';
    }
    const count = this.issueService.resolvedIssues().length;
    if (count === 0) {
      if (this.searchOrOutcomeSet()) {
        return NO_MATCH_MESSAGE;
      }
      const slug = this.chosenSlug();
      return this.issueService.resolvedRepositoryId() === null ? EMPTY_MESSAGE : `No completed issues in ${slug ?? 'this repository'}`;
    }
    const added = count - this._preLoadMoreCount;
    if (this._preLoadMoreCount > 0 && added > 0) {
      return `Loaded ${added} more resolved issue${added === 1 ? '' : 's'} (${count} total)`;
    }
    return `Loaded ${count} resolved issue${count === 1 ? '' : 's'}`;
  });

  constructor() {
    this._destroyRef.onDestroy(() => this._cancelSearchTimer());
  }

  ngOnInit(): void {
    // Back from an issue's page finds the pages already loaded (live completions keep them current),
    // so the list keeps its length and the router can restore its scroll position.
    if (this.issueService.resolvedIssues().length === 0 || this.issueService.resolvedError() !== null) {
      this.issueService.loadResolved();
    }
    void this._loadRepositories();
  }

  // A failed load shows nothing: the options fall back to the repositories of the loaded rows.
  private async _loadRepositories(): Promise<void> {
    if ((await this._accounts.loadAccounts()) === 'failed') {
      return;
    }
    await this._repositories.loadAllRepositories(this._accounts.accounts().map((a) => a.id));
  }

  protected setRepository(value: string): void {
    this._preLoadMoreCount = 0;
    const option = this.repositoryOptions().find((o) => o.id === value);
    this._chosen.set(option ?? null);
    this._cancelSearchTimer();
    this.issueService.loadResolved(value === '' ? null : value, this.searchText());
  }

  protected onSearchInput(value: string): void {
    this.searchText.set(value);
    this._cancelSearchTimer();
    this._searchTimer = setTimeout(() => this.applySearch(), SEARCH_DEBOUNCE_MS);
  }

  protected applySearch(): void {
    this._cancelSearchTimer();
    if (this.searchText().trim() === this.issueService.resolvedSearch().trim()) {
      return;
    }
    this._preLoadMoreCount = 0;
    this.issueService.loadResolved(undefined, this.searchText());
  }

  protected setOutcome(value: string): void {
    this._preLoadMoreCount = 0;
    this._cancelSearchTimer();
    this.issueService.loadResolved(undefined, this.searchText(), value as ResolvedOutcome);
  }

  protected clearFilters(): void {
    this._preLoadMoreCount = 0;
    this._cancelSearchTimer();
    this._chosen.set(null);
    this.searchText.set('');
    this.issueService.loadResolved(null, '', 'all');
  }

  private _cancelSearchTimer(): void {
    if (this._searchTimer !== null) {
      clearTimeout(this._searchTimer);
      this._searchTimer = null;
    }
  }

  protected marker(issue: IssueSummary): string {
    return formatHistoryMarker(issue.enteredStateAt, new Date());
  }

  // Only a failed post-mortem earns a second line; the other outcomes are visible in the lifecycle bar.
  protected failureLine(issue: IssueSummary): string | null {
    const state = postmortemState(issue);
    return state.kind === 'failed' ? postmortemLine(state, null) : null;
  }

  protected loadMore(): void {
    this._preLoadMoreCount = this.issueService.resolvedIssues().length;
    this.issueService.loadMoreResolved();
  }

  protected retryLoad(): void {
    this._preLoadMoreCount = 0;
    this.issueService.retryResolvedFetch();
    this._resolvedHeading().nativeElement.focus();
  }

  protected retryLoadMore(): void {
    this.loadMore();
    this._resolvedHeading().nativeElement.focus();
  }
}
