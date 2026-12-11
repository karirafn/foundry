import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { IssueService } from '../../issues/issue.service';
import { BoardBandComponent } from '../board-band/board-band';
import { AuditView, ItemView } from '../board-state.service';
import { AuditProgressItem, CardOpened, StepItem, WorkerItem } from '../board.model';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { RunKindTagComponent } from '../../../shared/components/run-kind-tag/run-kind-tag';
import { stepCopy } from '../../../shared/components/lifecycle-rail/lifecycle-steps';
import { formatElapsed } from '../../../shared/utils/agent-activity-format';
import { currentStep } from '../../issues/lifecycle.model';
import { BoardRowComponent } from '../board-row/board-row';
import { lastEventLine } from './worker-activity/worker-activity.model';
import { RoleRunItem, roleRunItems } from './role-run-row/role-run.model';
import { RoleRunRowComponent } from './role-run-row/role-run-row';

// Safety net for occupancy changes no live signal reports (reservations, lowered limits).
const CAPACITY_REFRESH_MS = 30_000;

/**
 * What runs now: a lifecycle row per issue a worker or Foundry's own code is on, a row per post-mortem or
 * audit run, and the dispatch slots in use. Stays mounted while empty, so capacity keeps refreshing, but renders nothing then.
 */
@Component({
  selector: 'fd-progress-band',
  imports: [
    BoardBandComponent,
    BoardRowComponent,
    LifecycleBarComponent,
    RoleRunRowComponent,
    RunKindTagComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './progress-band.html',
  styleUrl: './progress-band.scss',
})
export class ProgressBandComponent {
  readonly workers: InputSignal<readonly ItemView<WorkerItem>[]> =
    input.required<readonly ItemView<WorkerItem>[]>();
  readonly steps: InputSignal<readonly ItemView<StepItem>[]> =
    input.required<readonly ItemView<StepItem>[]>();
  /** The audit its snapshot places here: claimed or running. */
  readonly audit: InputSignal<AuditView<AuditProgressItem> | null> =
    input<AuditView<AuditProgressItem> | null>(null);
  /** The current time, in epoch ms, from the page's shared tick. */
  readonly now: InputSignal<number> = input.required<number>();
  readonly open: OutputEmitterRef<CardOpened> = output<CardOpened>();

  private readonly _capacityService = inject(DispatchCapacityService);
  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _issueService = inject(IssueService);

  protected readonly capacity = this._capacityService.capacity;
  protected readonly capacityError = this._capacityService.loadError;

  /** One entry per slot of the maximum: true while busy. */
  protected readonly pips: Signal<readonly boolean[]> = computed(() => {
    const capacity = this.capacity();
    if (capacity === null) {
      return [];
    }
    return Array.from({ length: capacity.maxConcurrent }, (_, i) => i < capacity.occupiedSlots);
  });

  /** The live post-mortem and audit runs; each holds a slot, so each has a row. */
  protected readonly roleRuns: Signal<readonly RoleRunItem[]> = computed(() =>
    roleRunItems(this._workerSignalR.roleRuns(), this.audit()),
  );

  protected readonly empty: Signal<boolean> = computed(
    () => this.workers().length === 0 && this.steps().length === 0 && this.roleRuns().length === 0,
  );

  // A post-mortem's issue is finished, so it is rarely in the live list; its number is fetched once per issue.
  private readonly _fetchedIssueNumbers: WritableSignal<ReadonlyMap<string, number>> = signal(
    new Map(),
  );
  private readonly _requestedIssueNumbers = new Set<string>();

  // Running workers first, then the steps Foundry's code runs.
  protected readonly rows: Signal<readonly ItemView<WorkerItem | StepItem>[]> = computed(() => [
    ...this.workers(),
    ...this.steps(),
  ]);

  protected issueNumber(issueId: string | null): number | null {
    if (issueId === null) {
      return null;
    }
    const live = this._issueService.issues().find((i) => i.id === issueId);
    return live?.issueNumber ?? this._fetchedIssueNumbers().get(issueId) ?? null;
  }

  /** "<what it does now> · <time in this state>": the current step's wording, 'In progress' with no lifecycle. */
  protected marker(item: ItemView<WorkerItem | StepItem>): string {
    const current = currentStep(item.issue.lifecycle);
    const text = current === null ? 'In progress' : stepCopy(current.step).doing;
    return `${text} · ${formatElapsed(this.now() - Date.parse(item.issue.enteredStateAt))}`;
  }

  /** The row's left rule: warning while a running Claude step has gone silent, otherwise working. */
  protected tone(item: ItemView<WorkerItem | StepItem>): 'warning' | 'working' {
    if (item.band !== 'workers') {
      return 'working';
    }
    const current = currentStep(item.issue.lifecycle);
    if (current !== null && current.actor !== 'claude') {
      return 'working';
    }
    const activity = this._workerSignalR.agentActivityForIssue(item.issue.id);
    return lastEventLine(activity, this.now())?.kind === 'silent' ? 'warning' : 'working';
  }

  constructor() {
    effect(() => {
      for (const run of this.roleRuns()) {
        const issueId = run.issueId;
        if (issueId === null || this._requestedIssueNumbers.has(issueId)) {
          continue;
        }
        this._requestedIssueNumbers.add(issueId);
        this._issueService.fetchIssueNumber(issueId).subscribe((issueNumber) => {
          if (issueNumber === null) {
            // Lets a later row ask again rather than keep "#…" for good.
            this._requestedIssueNumbers.delete(issueId);
            return;
          }
          this._fetchedIssueNumbers.update((m) => new Map(m).set(issueId, issueNumber));
        });
      }
    });

    // Refetch capacity whenever a run starts or ends, so the pips and slot count stay current.
    effect(() => {
      void this._workerSignalR.activeAgentCount();
      void this._issueService.liveIssueCount();
      untracked(() => void this._capacityService.load());
    });
    const handle = setInterval(() => void this._capacityService.load(), CAPACITY_REFRESH_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(handle));
  }
}
