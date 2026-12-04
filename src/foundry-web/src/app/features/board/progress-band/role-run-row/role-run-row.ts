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
import { agentActivitySummary, isPreparing } from '../../../../core/models/agent-activity.model';
import { WorkerSignalRService } from '../../../../core/services/worker-signalr.service';
import { formatElapsed } from '../../../../shared/utils/agent-activity-format';
import { RoleRunItem, roleRunAccessibleName, roleRunLabel } from './role-run.model';

/**
 * A row in the In progress band for a run of an improvement role: a post-mortem opens its issue's pane, an
 * audit opens the Suggestions tab. The whole row is one button, like a lifecycle row's title.
 */
@Component({
  selector: 'fd-role-run-row',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './role-run-row.html',
  styleUrl: './role-run-row.scss',
})
export class RoleRunRowComponent {
  readonly item: InputSignal<RoleRunItem> = input.required<RoleRunItem>();
  /** The post-mortem's issue number; null for an audit or until it loads. */
  readonly issueNumber: InputSignal<number | null> = input<number | null>(null);
  /** The band's clock, for the time a run has been preparing. */
  readonly now: InputSignal<number> = input.required<number>();
  /** A post-mortem's row was pressed; carries the button, so focus returns to it when the pane closes. */
  readonly open: OutputEmitterRef<HTMLElement> = output<HTMLElement>();

  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _router = inject(Router);

  protected readonly label: Signal<string> = computed(() => roleRunLabel(this.item(), this.issueNumber()));
  protected readonly accessibleName: Signal<string> = computed(
    () => roleRunAccessibleName(this.item(), this.issueNumber()));

  protected readonly summary: Signal<string | null> = computed(() => {
    const activity = this._workerSignalR.agentActivityForRun(this.item().workerRunId);
    if (activity === null) {
      return null;
    }
    // Until its first event the run is starting its container and session; it holds its slot from the claim.
    return isPreparing(activity)
      ? `Preparing · ${formatElapsed(this.now() - Date.parse(activity.createdAt))}`
      : agentActivitySummary(activity);
  });

  protected pressed(button: HTMLElement): void {
    if (this.item().role === 'retrospective') {
      void this._router.navigateByUrl('/suggestions');
      return;
    }
    this.open.emit(button);
  }
}
