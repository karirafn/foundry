import {
  ChangeDetectionStrategy,
  Component,
  InputSignal,
  Signal,
  computed,
  inject,
  input,
} from '@angular/core';
import { Router } from '@angular/router';
import { isPreparing } from '../../../core/models/agent-activity.model';
import { improvementWaitReason } from '../../../core/models/improvement-wait-reason';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { formatElapsed } from '../../../shared/utils/agent-activity-format';
import { BoardRowComponent } from '../board-row/board-row';
import { AuditView } from '../board-state.service';
import { SlotPipComponent } from '../slot-pip/slot-pip';

/**
 * The audit as a board row: the Queue's last row while requested, the Started group's last row
 * once claimed. Its lead is a slot pip and an `audit` tag; pressing it opens Suggestions.
 */
@Component({
  selector: 'fd-audit-row',
  imports: [BoardRowComponent, SlotPipComponent],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './audit-row.html',
  styleUrl: './audit-row.scss',
})
export class AuditRowComponent {
  readonly audit: InputSignal<AuditView> = input.required<AuditView>();
  /** The board's clock, for the time the audit has waited or run. */
  readonly now: InputSignal<number> = input.required<number>();

  private readonly _settings = inject(SettingsService);
  private readonly _dispatch = inject(DispatchService);
  private readonly _workerSignalR = inject(WorkerSignalRService);
  private readonly _router = inject(Router);

  protected readonly holdsSlot: Signal<boolean> = computed(() => this.audit().band === 'started');

  protected readonly marker: Signal<string> = computed(() => {
    const audit = this.audit();
    if (audit.band === 'queue') {
      const settings = this._settings.settings();
      return improvementWaitReason({
        selfImprovementEnabled:
          settings === null ? null : (settings.selfImprovementEnabled ?? false),
        dispatchPaused: this._dispatch.isDispatchPaused(),
        usageLimitResetsAt: this._dispatch.usageLimitResetsAt(),
        pausedHosts: this._dispatch.pausedHosts(),
        sourceHost: audit.sourceHost,
        waitingSince: audit.startedAt,
        now: this.now(),
      });
    }
    const activity = this._workerSignalR.agentActivityForRun(audit.workerRunId);
    // The run holds its slot from the claim: the snapshot names it, else the activity's start.
    const claimedAt = audit.claimedAt ?? activity?.createdAt ?? null;
    const elapsed = claimedAt === null ? '' : ` · ${formatElapsed(this.now() - Date.parse(claimedAt))}`;
    const preparing = activity === null ? audit.claimedAt !== null : isPreparing(activity);
    return `${preparing ? 'Preparing source' : 'Running'}${elapsed}`;
  });

  protected pressed(): void {
    void this._router.navigateByUrl('/suggestions');
  }
}
