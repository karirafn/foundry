import { ChangeDetectionStrategy, Component, ElementRef, OnInit, Signal, computed, inject, viewChild } from '@angular/core';
import { EmptyStateComponent } from '../../../shared/components/empty-state/empty-state';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { IssueService } from '../issue.service';
import { DatePipe } from '@angular/common';
import { BoardRowComponent } from '../../board/board-row/board-row';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { postmortemLine, postmortemState } from '../../issue-page/pane-postmortem/postmortem-line';
import { IssueSummary } from '../issue.model';
import { formatHistoryMarker } from './history-marker.format';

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
  private readonly _resolvedHeading = viewChild.required<ElementRef<HTMLHeadingElement>>('resolvedHeading');

  // The count before the latest Load more, so the announcement can name how many it added.
  private _preLoadMoreCount = 0;

  protected readonly announcement: Signal<string> = computed(() => {
    if (this.issueService.resolvedLoading()) {
      return 'Loading resolved issues…';
    }
    if (this.issueService.resolvedError() !== null) {
      return '';
    }
    const count = this.issueService.resolvedIssues().length;
    if (count === 0) {
      return EMPTY_MESSAGE;
    }
    const added = count - this._preLoadMoreCount;
    if (this._preLoadMoreCount > 0 && added > 0) {
      return `Loaded ${added} more resolved issue${added === 1 ? '' : 's'} (${count} total)`;
    }
    return `Loaded ${count} resolved issue${count === 1 ? '' : 's'}`;
  });

  ngOnInit(): void {
    // Back from an issue's page finds the pages already loaded (live completions keep them current),
    // so the list keeps its length and the router can restore its scroll position.
    if (this.issueService.resolvedIssues().length === 0 || this.issueService.resolvedError() !== null) {
      this.issueService.loadResolved();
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
