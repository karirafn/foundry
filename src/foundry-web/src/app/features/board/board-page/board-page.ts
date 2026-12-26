import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  OnInit,
  Signal,
  computed,
  inject,
  viewChild,
} from '@angular/core';
import { LoadOutcome, combineOutcomes } from '../../../core/models/load-outcome';
import { SettingsService } from '../../../core/services/settings.service';
import { EmptyStateComponent } from '../../../shared/components/empty-state/empty-state';
import { LoadErrorComponent } from '../../../shared/components/load-error/load-error';
import { SkeletonComponent } from '../../../shared/components/skeleton/skeleton';
import { ConnectionGateComponent } from '../../../shared/components/connection-gate/connection-gate';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { RepositoryService } from '../../settings/repositories/repository.service';
import { IssueService } from '../../issues/issue.service';
import { BoardRepositoriesService } from '../board-repositories.service';
import { BoardStateService } from '../board-state.service';
import { TRIGGER_LABEL, buildBoardGroups } from '../board.model';
import { DispatchControlsComponent } from '../dispatch-controls/dispatch-controls';
import { NeedsGroupComponent } from '../needs-group/needs-group';
import { QueueGroupComponent } from '../queue-group/queue-group';
import { StartedBarComponent } from '../started-bar/started-bar';
import { StartedGroupComponent } from '../started-group/started-group';

const EMPTY_MESSAGE = `Nothing is in flight. Add the ${TRIGGER_LABEL} label to an issue to start work.`;

const STALE_QUEUE_MESSAGE = 'Queue order may be out of date';

/**
 * The landing page: active issues in three groups (Needs you, Started, Queue); each row links to
 * its issue's page.
 */
@Component({
  selector: 'fd-board-page',
  imports: [
    ConnectionGateComponent,
    DispatchControlsComponent,
    EmptyStateComponent,
    LoadErrorComponent,
    SkeletonComponent,
    NeedsGroupComponent,
    StartedBarComponent,
    StartedGroupComponent,
    QueueGroupComponent,
  ],
  providers: [BoardStateService, BoardRepositoriesService],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './board-page.html',
  styleUrl: './board-page.scss',
})
export class BoardPageComponent implements OnInit {
  protected readonly issueService = inject(IssueService);
  protected readonly board = inject(BoardStateService);
  private readonly _repositories = inject(BoardRepositoriesService);
  private readonly _repositoryList = inject(RepositoryService);
  private readonly _capacity = inject(DispatchCapacityService);
  private readonly _settings = inject(SettingsService);
  // Absent while the connection gate hides the board.
  private readonly _heading = viewChild<ElementRef<HTMLElement>>('heading');

  protected readonly triggerLabel = TRIGGER_LABEL;

  /** The board's one shared clock, so every card ticks together. */
  protected readonly now: Signal<number> = this.board.now;

  protected readonly loading: Signal<boolean> = this.issueService.initialLoading;

  protected readonly empty: Signal<boolean> = computed(
    () => !this.loading() && this.issueService.loadError() === null && this.board.itemCount() === 0,
  );

  /** Issues on the board, not leaving it: the audit row and repository alerts are not issues. */
  protected readonly liveCounts: Signal<{ needs: number; started: number; queue: number }> =
    computed(() => {
      const groups = this.board.groups();
      const live = (items: readonly { phase: string }[]): number =>
        items.filter((i) => i.phase === 'live').length;
      return {
        needs: live(groups.needs),
        started: live(groups.started),
        queue: live(groups.queue),
      };
    });

  protected readonly emptyAnnouncement: Signal<string> = computed(() =>
    this.empty() ? EMPTY_MESSAGE : '',
  );
  protected readonly staleQueueAnnouncement: Signal<string> = computed(() =>
    this.issueService.queueOrderStale() ? STALE_QUEUE_MESSAGE : '',
  );

  private _destroyed = false;

  /** What the board shows, refetched after a reconnect: the connection gate waits on it. */
  protected readonly reload = async (): Promise<LoadOutcome> => {
    const outcome = combineOutcomes(
      await Promise.all([
        this.issueService.loadIssues(),
        this._capacity.load(),
        this._settings.loadSettings(),
        this._repositories.reload(),
      ]),
    );
    // The page may have been left while it loaded.
    if (outcome === 'loaded' && !this._destroyed) {
      this.board.resync();
    }
    return outcome;
  };

  protected readonly upToDate = (): string => {
    const groups = buildBoardGroups(
      this.issueService.issues(),
      this.issueService.eligibleQueuedIssues().map((i) => i.id),
      this._repositoryList.repositories(),
    );
    const needs = groups.alerts.length + groups.needs.length;
    return needs === 0
      ? 'Board is up to date. Nothing needs you.'
      : `Board is up to date. ${needs} ${needs === 1 ? 'needs' : 'need'} you.`;
  };

  constructor() {
    inject(DestroyRef).onDestroy(() => (this._destroyed = true));
  }

  ngOnInit(): void {
    void this.issueService.loadIssues();
    void this._repositories.reload();
  }

  protected retryLoad(): void {
    void this.issueService.loadIssues();
    this._heading()?.nativeElement.focus();
  }
}
