import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  OnInit,
  Signal,
  WritableSignal,
  afterNextRender,
  computed,
  effect,
  inject,
  linkedSignal,
  signal,
  untracked,
} from '@angular/core';
import { DOCUMENT, Location } from '@angular/common';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { Subscription, map } from 'rxjs';
import { LoadOutcome, combineOutcomes } from '../../core/models/load-outcome';
import { ConnectionGateComponent } from '../../shared/components/connection-gate/connection-gate';
import { WORKING_STATES } from '../../shared/utils/issue-state';
import { buildBoardGroups } from '../board/board.model';
import { IssueDetail, IssueSummary } from '../issues/issue.model';
import { IssueService, SAFE_ID_RE } from '../issues/issue.service';
import { WorkerRunDetail } from '../workers/worker-run.model';
import { WorkerRunService } from '../workers/worker-run.service';
import { IssueOrigin, originOf } from './issue-origin';
import { PaneHeaderComponent } from './pane-header/pane-header';
import { PaneStatusComponent } from './pane-status/pane-status';
import { ClassificationGroupComponent } from './side-column/classification-group';
import { MergeRequestGroupComponent } from './side-column/merge-request-group';
import { RelationsGroupComponent } from './side-column/relations-group';
import { SpendGroupComponent } from './side-column/spend-group';
import { IssueTimelineComponent } from './timeline/issue-timeline';
import { IssueTimeline } from './timeline/timeline.model';

export const ISSUE_PAGE_TITLE_ID = 'issue-page-title';

const CHECKS_RUN_REFRESH_MS = 15_000;

const ORIGIN_LINKS: Readonly<Record<IssueOrigin, { readonly label: string; readonly route: string }>> = {
  board: { label: 'Board', route: '/' },
  history: { label: 'History', route: '/issues' },
};

/**
 * One issue's page at `/issues/:id`: the header, the lifecycle rail, the Now block with its actions,
 * then the Timeline beside the Merge request, Spend, Classification and Relations groups. It loads its own detail, so a deep link needs no board list, and
 * refetches it on the issue's updates, a reconnect and the tab becoming visible.
 */
@Component({
  selector: 'fd-issue-page',
  imports: [
    RouterLink,
    ConnectionGateComponent,
    PaneHeaderComponent,
    PaneStatusComponent,
    IssueTimelineComponent,
    MergeRequestGroupComponent,
    SpendGroupComponent,
    ClassificationGroupComponent,
    RelationsGroupComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './issue-page.html',
  styleUrl: './issue-page.scss',
})
export class IssuePageComponent implements OnInit {
  protected readonly issueService = inject(IssueService);
  private readonly _workerRunService = inject(WorkerRunService);
  private readonly _route = inject(ActivatedRoute);
  private readonly _router = inject(Router);
  private readonly _location = inject(Location);
  private readonly _document = inject(DOCUMENT);
  private readonly _host: HTMLElement = inject(ElementRef<HTMLElement>).nativeElement;
  private readonly _injector = inject(Injector);
  private _destroyed = false;

  protected readonly titleId = ISSUE_PAGE_TITLE_ID;

  /** The `:id` route parameter. */
  protected readonly issueId: Signal<string> = toSignal(
    this._route.paramMap.pipe(map((params) => params.get('id') ?? '')),
    { initialValue: this._route.snapshot.paramMap.get('id') ?? '' },
  );

  private readonly _validId: Signal<boolean> = computed(() => SAFE_ID_RE.test(this.issueId()));

  /** The list the page was opened from, which the breadcrumb leads back to. */
  protected readonly origin = ORIGIN_LINKS[
    originOf(this._router.getCurrentNavigation()?.extras.state ?? this._location.getState())
  ];

  protected readonly originHref: string = this._location.prepareExternalUrl(this.origin.route);

  /**
   * A plain click on a breadcrumb whose history entry was opened from History goes back, so the list
   * keeps its scroll position as it does on browser Back; the router only restores it on a backward
   * navigation. The entry's state is read at click time because the component is reused when the id
   * changes, and then the entry before this one is not the list. Modified and middle clicks are left to the browser.
   */
  protected followOrigin(event: MouseEvent): void {
    if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    if (originOf(this._location.getState()) === 'history') {
      this._location.back();
      return;
    }
    void this._router.navigateByUrl(this.origin.route);
  }

  /** The loaded detail of this page's issue, or null while it loads. */
  protected readonly detail: Signal<IssueDetail | null> = computed(() => {
    const detail = this.issueService.issueDetail();
    return detail?.id === this.issueId() ? detail : null;
  });

  /** The issue's summary: the live one on the board when the list holds it, else the loaded detail's own. */
  protected readonly summary: Signal<IssueSummary | null> = computed(() => {
    const id = this.issueId();
    return this.issueService.issues().find((i) => i.id === id) ?? this.detail()?.summary ?? null;
  });

  /** The issues that need a person, in the Board's needs order, without the viewed one. */
  private readonly _othersNeedingYou: Signal<readonly IssueSummary[]> = computed(() => {
    const id = this.issueId();
    return buildBoardGroups(this.issueService.issues(), [], [], null)
      .needs.map((item) => item.issue)
      .filter((issue) => issue.needsAction && issue.id !== id);
  });

  /** The next issue that needs a person and how many more follow it; null when none does. */
  protected readonly nextNeedingYou: Signal<{ readonly issue: IssueSummary; readonly more: number } | null> = computed(() => {
    const [next, ...rest] = this._othersNeedingYou();
    return next === undefined ? null : { issue: next, more: rest.length };
  });

  protected readonly queuePosition: Signal<number | null> = computed(() => {
    const index = this.issueService.eligibleQueuedIssues().findIndex((i) => i.id === this.issueId());
    return index < 0 ? null : index + 1;
  });

  /** The Timeline the timeline component loaded, which the Spend group's bar reads; null while it loads. */
  protected readonly timeline: WritableSignal<IssueTimeline | null> = signal(null);

  private readonly _run: WritableSignal<WorkerRunDetail | null> = signal(null);
  protected readonly run: Signal<WorkerRunDetail | null> = this._run.asReadonly();

  protected readonly pullRequestUrl: Signal<string | null> = computed(
    () => this.summary()?.pullRequestUrl ?? this.run()?.publish?.pullRequestUrl ?? null);

  /** A worker runs only in a working state that is not publishing; the Timeline's open run is then live. */
  protected readonly showsActivity: Signal<boolean> = computed(() => {
    const detail = this.detail();
    if (detail === null || !WORKING_STATES.has(detail.state)) {
      return false;
    }
    return (this.summary()?.publishPhase ?? null) === null;
  });

  // Whether a detail of this id has loaded since the page opened on it: a 404 after one reads as
  // untracked, a 404 before one as not found.
  private readonly _loadedOnce: WritableSignal<boolean> = linkedSignal({
    source: this.issueId,
    computation: () => false,
  });

  private readonly _missing: Signal<boolean> = computed(
    () => this.issueService.selectedIssueId() === this.issueId() && this.issueService.detailMissing(),
  );

  protected readonly notFound: Signal<boolean> = computed(
    () => !this._validId() || (this._missing() && !this._loadedOnce()),
  );

  protected readonly untracked: Signal<boolean> = computed(() => this._missing() && this._loadedOnce());

  private readonly _checksRunInFlight: Signal<boolean> = computed(() => {
    const state = this.detail()?.checksRun?.state;
    return state === 'queued' || state === 'running';
  });

  /** Refetched after a reconnect: the connection gate waits on it. */
  protected readonly reload = async (): Promise<LoadOutcome> => {
    const [detail, list] = await Promise.all([
      this.issueService.refreshDetail(),
      this.issueService.initialLoading() ? this.issueService.loadIssues() : Promise.resolve<LoadOutcome>('loaded'),
    ]);
    // An issue that is gone is a state the page shows, not a failed load.
    return combineOutcomes([this.issueService.detailMissing() ? 'loaded' : detail, list]);
  };

  protected readonly upToDate = (): string => {
    const number = this.summary()?.issueNumber;
    return number === undefined ? 'Issue is up to date.' : `Issue #${number} is up to date.`;
  };

  constructor() {
    effect(() => {
      const id = this.issueId();
      const valid = this._validId();
      untracked(() => {
        if (valid) {
          if (this.issueService.selectedIssueId() !== id || this.issueService.issueDetail()?.id !== id) {
            this.issueService.selectIssue(id);
          }
        } else if (this.issueService.selectedIssueId() !== null) {
          this.issueService.selectIssue(null);
        }
        this._focusHeading();
      });
    });

    effect(() => {
      if (this.detail() !== null) {
        untracked(() => this._loadedOnce.set(true));
      }
    });

    // Each detail load refreshes the run, so its state follows the issue's.
    let runSub: Subscription | null = null;
    effect(() => {
      const detail = this.detail();
      const workerRunId = detail?.stateDetails?.workerRunId ?? null;
      runSub?.unsubscribe();
      runSub = null;
      if (workerRunId === null) {
        this._run.set(null);
        return;
      }
      if (untracked(() => this._run())?.workerRunId !== workerRunId) {
        this._run.set(null);
      }
      runSub = this._workerRunService.getDetail(workerRunId).subscribe((run) => this._run.set(run));
    });

    // A checks run starting or finishing changes no issue state, so no issue update announces it.
    effect((onCleanup) => {
      if (!this._checksRunInFlight()) {
        return;
      }
      const timer = setInterval(() => void this.issueService.refreshDetail(), CHECKS_RUN_REFRESH_MS);
      onCleanup(() => clearInterval(timer));
    });

    const onVisible = (): void => {
      if (this._document.visibilityState === 'visible') {
        void this.issueService.refreshDetail();
      }
    };
    this._document.addEventListener('visibilitychange', onVisible);

    inject(DestroyRef).onDestroy(() => {
      this._destroyed = true;
      runSub?.unsubscribe();
      this._document.removeEventListener('visibilitychange', onVisible);
      this.issueService.selectIssue(null);
    });
  }

  ngOnInit(): void {
    // A deep link arrives before any list: the queue position and the live summary need it.
    if (this.issueService.initialLoading()) {
      void this.issueService.loadIssues();
    }
  }

  protected retry(): void {
    this.issueService.loadDetail(this.issueId());
  }

  private _focusHeading(): void {
    afterNextRender(
      () => {
        if (!this._destroyed) {
          this._host.querySelector<HTMLElement>(`#${ISSUE_PAGE_TITLE_ID}`)?.focus({ preventScroll: true });
        }
      },
      { injector: this._injector },
    );
  }
}
