import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  OutputEmitterRef,
  Signal,
  computed,
  inject,
  input,
  output,
} from '@angular/core';
import { Router } from '@angular/router';
import {
  AgentActivity,
  agentActivitySummary,
  isPreparing,
} from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { formatElapsed } from '../../../../shared/utils/agent-activity-format';
import { LastEventComponent } from '../worker-activity/last-event';
import { LastEventLine, lastEventLine } from '../worker-activity/worker-activity.model';
import { RoleRunItem, roleRunAccessibleName, roleRunLabel } from './role-run.model';

/** Starting its container and session before its first agent event, or working. */
type RunPhase = 'preparing' | 'running';

/**
 * A row in the In progress band for a run of an improvement role: a post-mortem opens its issue's pane, an
 * audit opens the Suggestions tab. The whole row is one button, like a lifecycle row's title.
 */
@Component({
  selector: 'fd-role-run-row',
  imports: [LastEventComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    // Only one audit exists at a time; the queued audit row has the same name, so a claim glides here.
    '[style.view-transition-name]': "item().role === 'retrospective' ? 'fd-card-audit' : null",
    '[style.view-transition-class]': "item().role === 'retrospective' ? 'fd-card' : null",
  },
  templateUrl: './role-run-row.html',
  styleUrl: './role-run-row.scss',
})
export class RoleRunRowComponent {
  readonly item: InputSignal<RoleRunItem> = input.required<RoleRunItem>();
  /** The post-mortem's issue number; null for an audit or until it loads. */
  readonly issueNumber: InputSignal<number | null> = input<number | null>(null);
  /** The band's clock, for the time a run has held its slot. */
  readonly now: InputSignal<number> = input.required<number>();
  /** The row changed band without a glide (reduced motion); it fades in instead. */
  readonly moved: InputSignal<boolean> = input<boolean>(false);
  /** A post-mortem's row was pressed; carries the button, so focus returns to it when the pane closes. */
  readonly open: OutputEmitterRef<HTMLElement> = output<HTMLElement>();

  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _router = inject(Router);

  protected readonly label: Signal<string> = computed(() => roleRunLabel(this.item(), this.issueNumber()));
  protected readonly accessibleName: Signal<string> = computed(
    () => roleRunAccessibleName(this.item(), this.issueNumber()));
  protected readonly audit: Signal<boolean> = computed(() => this.item().role === 'retrospective');

  private readonly _activity: Signal<AgentActivity | null> = computed(() =>
    this._workerSignalR.agentActivityForRun(this.item().workerRunId));

  // The run holds its slot from the claim: the snapshot names it for an audit, else the activity's start.
  private readonly _claimedAt: Signal<string | null> = computed(
    () => this.item().claimedAt ?? this._activity()?.createdAt ?? null,
  );

  /** Null while nothing is known of the run beyond its id. */
  protected readonly phase: Signal<RunPhase | null> = computed(() => {
    const activity = this._activity();
    if (activity === null) {
      return this.item().claimedAt === null ? null : 'preparing';
    }
    return isPreparing(activity) ? 'preparing' : 'running';
  });

  protected readonly elapsed: Signal<string> = computed(() => {
    const claimedAt = this._claimedAt();
    return claimedAt === null ? '' : formatElapsed(this.now() - Date.parse(claimedAt));
  });

  protected readonly summary: Signal<string | null> = computed(() => {
    const activity = this._activity();
    switch (this.phase()) {
      case 'preparing':
        return `Preparing · ${this.elapsed()}`;
      case 'running':
        return activity === null ? null : agentActivitySummary(activity);
      default:
        return null;
    }
  });

  protected readonly lastEvent: Signal<LastEventLine | null> = computed(() =>
    this.phase() === 'running' ? lastEventLine(this._activity(), this.now()) : null,
  );

  protected readonly silent: Signal<boolean> = computed(() => this.lastEvent()?.kind === 'silent');

  protected pressed(button: HTMLElement): void {
    if (this.audit()) {
      void this._router.navigateByUrl('/suggestions');
      return;
    }
    this.open.emit(button);
  }
}
