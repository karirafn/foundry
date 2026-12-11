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
import { AuditStartedItem, CardOpened, StartedItem, rowMarker } from '../board.model';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { RunKindTagComponent } from '../../../shared/components/run-kind-tag/run-kind-tag';
import { AuditRowComponent } from '../audit-row/audit-row';
import { SlotPipComponent } from '../slot-pip/slot-pip';
import { currentStep } from '../../issues/lifecycle.model';
import { BoardRowComponent } from '../board-row/board-row';
import { lastEventLine } from './worker-activity/worker-activity.model';
import { RoleRunItem, roleRunItems } from './role-run-row/role-run.model';
import { RoleRunRowComponent } from './role-run-row/role-run-row';

// Safety net for occupancy changes no live signal reports (reservations, lowered limits).
const CAPACITY_REFRESH_MS = 30_000;

/**
 * Every started issue that needs no person, in the order it started, then a row per post-mortem run
 * and the audit; a row that holds a Worker Slot is emphasized. The heading shows the slots in use.
 * Stays mounted while empty, so capacity keeps refreshing, but renders nothing then.
 */
@Component({
  selector: 'fd-started-group',
  imports: [
    AuditRowComponent,
    BoardBandComponent,
    BoardRowComponent,
    LifecycleBarComponent,
    RoleRunRowComponent,
    RunKindTagComponent,
    SlotPipComponent,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './started-group.html',
  styleUrl: './started-group.scss',
})
export class StartedGroupComponent {
  readonly items: InputSignal<readonly ItemView<StartedItem>[]> =
    input.required<readonly ItemView<StartedItem>[]>();
  /** The audit its snapshot places here: claimed or running. */
  readonly audit: InputSignal<AuditView<AuditStartedItem> | null> =
    input<AuditView<AuditStartedItem> | null>(null);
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

  /** The live post-mortem runs; each holds a slot, so each has a row. */
  protected readonly roleRuns: Signal<readonly RoleRunItem[]> = computed(() =>
    roleRunItems(this._workerSignalR.roleRuns()),
  );

  protected readonly empty: Signal<boolean> = computed(
    () => this.items().length === 0 && this.roleRuns().length === 0 && this.audit() === null,
  );

  // A post-mortem's issue is finished, so it is rarely in the live list; its number is fetched once per issue.
  private readonly _fetchedIssueNumbers: WritableSignal<ReadonlyMap<string, number>> = signal(
    new Map(),
  );
  private readonly _requestedIssueNumbers = new Set<string>();

  protected issueNumber(issueId: string | null): number | null {
    if (issueId === null) {
      return null;
    }
    const live = this._issueService.issues().find((i) => i.id === issueId);
    return live?.issueNumber ?? this._fetchedIssueNumbers().get(issueId) ?? null;
  }

  protected marker(item: ItemView<StartedItem>): string {
    return rowMarker(item, this.now());
  }

  /**
   * The row's left rule: none without a slot; warning while a slot-holding Claude step has gone
   * silent, otherwise working.
   */
  protected tone(item: ItemView<StartedItem>): 'warning' | 'working' | null {
    if (!item.issue.holdsSlot) {
      return null;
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
