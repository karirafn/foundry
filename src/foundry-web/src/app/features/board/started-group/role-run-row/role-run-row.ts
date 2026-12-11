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

/** A row in the Started group for a post-mortem run; it opens its issue's pane. The whole row is one button. */
@Component({
  selector: 'fd-role-run-row',
  imports: [LastEventComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './role-run-row.html',
  styleUrl: './role-run-row.scss',
})
export class RoleRunRowComponent {
  readonly item: InputSignal<RoleRunItem> = input.required<RoleRunItem>();
  /** The post-mortem's issue number; null until it loads. */
  readonly issueNumber: InputSignal<number | null> = input<number | null>(null);
  /** The band's clock, for the time a run has held its slot. */
  readonly now: InputSignal<number> = input.required<number>();
  /** The row was pressed; carries the button, so focus returns to it when the pane closes. */
  readonly open: OutputEmitterRef<HTMLElement> = output<HTMLElement>();

  private readonly _workerSignalR = inject(WorkerSignalRService);

  protected readonly label: Signal<string> = computed(() => roleRunLabel(this.issueNumber()));
  protected readonly accessibleName: Signal<string> = computed(
    () => roleRunAccessibleName(this.issueNumber()));

  private readonly _activity: Signal<AgentActivity | null> = computed(() =>
    this._workerSignalR.agentActivityForRun(this.item().workerRunId));

  // The run holds its slot from the claim, which is the activity's start.
  private readonly _claimedAt: Signal<string | null> = computed(
    () => this._activity()?.createdAt ?? null,
  );

  /** Null while nothing is known of the run beyond its id. */
  protected readonly phase: Signal<RunPhase | null> = computed(() => {
    const activity = this._activity();
    if (activity === null) {
      return null;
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
    this.open.emit(button);
  }
}
