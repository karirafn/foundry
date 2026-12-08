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
import { improvementWaitReason } from '../../../../core/models/improvement-wait-reason';
import { DispatchService } from '../../../../core/services/dispatch.service';
import { SettingsService } from '../../../../core/services/settings.service';
import { AuditView } from '../../board-state.service';
import { AuditPipelineItem } from '../../board.model';

/**
 * The requested audit in the Pipeline band: it waits after every queued issue, since customer work
 * keeps priority for a Worker Slot, so it has no position. Pressing it opens the Suggestions tab.
 */
@Component({
  selector: 'fd-audit-pipeline-row',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    // The same name as the In progress audit row, so a claim glides the row between the bands.
    '[style.view-transition-name]': "'fd-card-audit'",
    '[style.view-transition-class]': "'fd-card'",
  },
  templateUrl: './audit-pipeline-row.html',
  styleUrl: './audit-pipeline-row.scss',
})
export class AuditPipelineRowComponent {
  readonly audit: InputSignal<AuditView<AuditPipelineItem>> =
    input.required<AuditView<AuditPipelineItem>>();
  /** The board's clock, for the time the audit has waited. */
  readonly now: InputSignal<number> = input.required<number>();

  private readonly _settings = inject(SettingsService);
  private readonly _dispatch = inject(DispatchService);
  private readonly _router = inject(Router);

  protected readonly waitReason: Signal<string> = computed(() => {
    const settings = this._settings.settings();
    const audit = this.audit();
    return improvementWaitReason({
      selfImprovementEnabled: settings === null ? null : (settings.selfImprovementEnabled ?? false),
      dispatchPaused: this._dispatch.isDispatchPaused(),
      usageLimitResetsAt: this._dispatch.usageLimitResetsAt(),
      pausedHosts: this._dispatch.pausedHosts(),
      sourceHost: audit.sourceHost,
      waitingSince: audit.startedAt,
      now: this.now(),
    });
  });

  protected pressed(): void {
    void this._router.navigateByUrl('/suggestions');
  }
}
