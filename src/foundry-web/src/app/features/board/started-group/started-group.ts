import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  InputSignal,
  OutputEmitterRef,
  Signal,
    computed,
  effect,
  inject,
  input,
  output,
  untracked,
} from '@angular/core';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { DispatchCapacityService } from '../../../core/services/dispatch-capacity.service';
import { IssueService } from '../../issues/issue.service';
import { BoardBandComponent } from '../board-band/board-band';
import { AuditView, ItemView } from '../board-state.service';
import { AuditStartedItem, CardOpened, StartedItem, awaitsPostmortem, rowMarker } from '../board.model';
import { LifecycleBarComponent } from '../../../shared/components/lifecycle-bar/lifecycle-bar';
import { RunKindTagComponent } from '../../../shared/components/run-kind-tag/run-kind-tag';
import { AuditRowComponent } from '../audit-row/audit-row';
import { SlotPipComponent } from '../slot-pip/slot-pip';
import { currentStep } from '../../issues/lifecycle.model';
import { BoardRowComponent } from '../board-row/board-row';
import { lastEventLine } from './worker-activity/worker-activity.model';
import { improvementWaitReason } from '../../../core/models/improvement-wait-reason';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { formatElapsed } from '../../../shared/utils/agent-activity-format';
import { postmortemState } from '../../issue-pane/pane-postmortem/postmortem-line';

// Safety net for occupancy changes no live signal reports (reservations, lowered limits).
const CAPACITY_REFRESH_MS = 30_000;

/**
 * Every started issue that needs no person, in the order it started, then the audit; a finished issue
 * awaiting its post-mortem stays here until it ends; a row that holds a Worker Slot is emphasized. The heading shows the slots in use.
 * Stays mounted while empty, so capacity keeps refreshing, but renders nothing then.
 */
@Component({
  selector: 'fd-started-group',
  imports: [
    AuditRowComponent,
    BoardBandComponent,
    BoardRowComponent,
    LifecycleBarComponent,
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
  private readonly _settings = inject(SettingsService);
  private readonly _dispatch = inject(DispatchService);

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

    protected readonly empty: Signal<boolean> = computed(
    () => this.items().length === 0 && this.audit() === null,
  );

  protected isPostmortem(item: ItemView<StartedItem>): boolean {
    return awaitsPostmortem(item.issue);
  }

  protected marker(item: ItemView<StartedItem>): string {
    if (!awaitsPostmortem(item.issue)) {
      return rowMarker(item, this.now());
    }
    const state = postmortemState(item.issue);
    if (state.kind === 'running') {
      const run = this._workerSignalR
        .roleRuns()
        .find((r) => r.role === 'postmortem' && r.issueId === item.issue.id);
      return run === undefined
        ? 'Running the post-mortem'
        : `Running the post-mortem · ${formatElapsed(this.now() - Date.parse(run.createdAt))}`;
    }
    const settings = this._settings.settings();
    return improvementWaitReason({
      selfImprovementEnabled: settings === null ? null : (settings.selfImprovementEnabled ?? false),
      dispatchPaused: this._dispatch.isDispatchPaused(),
      usageLimitResetsAt: this._dispatch.usageLimitResetsAt(),
      pausedHosts: this._dispatch.pausedHosts(),
      sourceHost: null,
      waitingSince: item.issue.enteredStateAt,
      now: this.now(),
    });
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
