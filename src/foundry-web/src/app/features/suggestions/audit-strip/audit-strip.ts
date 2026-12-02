import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  OnInit,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { Subscription } from 'rxjs';
import { AgentActivity } from '../../../core/models/agent-activity.model';
import { SettingsService } from '../../../core/services/settings.service';
import { WorkerSignalRService } from '../../../core/services/worker-signalr.service';
import { PaneActivityComponent } from '../../issue-pane/pane-activity/pane-activity';
import { TranscriptLinkComponent } from '../transcript-link/transcript-link';
import { LastAudit, RetrospectiveSchedule, auditResultText } from './audit-schedule.model';
import { AuditScheduleService } from './audit-schedule.service';

/**
 * The audit's status at the top of the Suggestions tab: the live activity while an audit runs; otherwise the
 * last audit's time, result and transcript, when the next is due, whether it waits for a quiet queue, and Run
 * audit now. The schedule is read again whenever an audit starts or ends.
 */
@Component({
  selector: 'fd-audit-strip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, PaneActivityComponent, TranscriptLinkComponent],
  templateUrl: './audit-strip.html',
  styleUrl: './audit-strip.scss',
})
export class AuditStripComponent implements OnInit {
  private readonly _schedules = inject(AuditScheduleService);
  private readonly _settings = inject(SettingsService);
  private readonly _workerSignalR = inject(WorkerSignalRService);

  protected readonly schedule: WritableSignal<RetrospectiveSchedule | null> = signal(null);
  protected readonly loadFailed: WritableSignal<boolean> = signal(false);

  protected readonly liveAudit: Signal<AgentActivity | null> = computed(
    () => this._workerSignalR.roleRuns().find((r) => r.role === 'retrospective') ?? null);

  /** A live audit, or one the schedule says runs while its container starts. */
  protected readonly running: Signal<boolean> = computed(
    () => this.liveAudit() !== null || (this.schedule()?.running ?? false));

  /** Null until the settings load. */
  private readonly _switchOn: Signal<boolean | null> = computed(() => {
    const settings = this._settings.settings();
    return settings === null ? null : (settings.selfImprovementEnabled ?? false);
  });

  protected readonly switchOff: Signal<boolean> = computed(() => this._switchOn() === false);

  protected readonly starting: WritableSignal<boolean> = signal(false);
  protected readonly runError: WritableSignal<string | null> = signal(null);

  protected readonly runDisabled: Signal<boolean> = computed(
    () => this.running() || this._switchOn() !== true || this.starting());

  protected readonly lastAudit: Signal<LastAudit | null> = computed(() => this.schedule()?.lastAudit ?? null);

  protected readonly lastResult: Signal<string | null> = computed(() => {
    const last = this.lastAudit();
    return last === null ? null : auditResultText(last);
  });

  /** The ended audit's run, whose transcript the link opens. */
  protected readonly transcriptRunId: Signal<string | null> = computed(() => {
    const last = this.lastAudit();
    return last !== null && last.endedAt !== null ? last.workerRunId : null;
  });

  /** Polite live-region text: changes when an audit starts or finishes, never on its steps. */
  protected readonly announcement: Signal<string> = computed(() => {
    if (this.running()) {
      return 'Audit running';
    }
    return this.lastAudit() === null ? '' : 'Audit finished';
  });

  private _scheduleLoad: Subscription | null = null;
  private _runRequest: Subscription | null = null;

  constructor() {
    let previousRunId: string | null | undefined;
    effect(() => {
      const runId = this.liveAudit()?.workerRunId ?? null;
      if (previousRunId !== undefined && runId !== previousRunId) {
        untracked(() => this._loadSchedule());
      }
      previousRunId = runId;
    });

    inject(DestroyRef).onDestroy(() => {
      this._scheduleLoad?.unsubscribe();
      this._runRequest?.unsubscribe();
    });
  }

  ngOnInit(): void {
    this._loadSchedule();
    if (this._settings.settings() === null) {
      void this._settings.loadSettings();
    }
  }

  protected runNow(): void {
    if (this.runDisabled()) {
      return;
    }
    this.starting.set(true);
    this.runError.set(null);
    this._runRequest = this._schedules.runNow().subscribe((outcome) => {
      this.starting.set(false);
      if (outcome.kind === 'refused') {
        this.runError.set(outcome.detail);
      }
      this._loadSchedule();
    });
  }

  private _loadSchedule(): void {
    this._scheduleLoad?.unsubscribe();
    this._scheduleLoad = this._schedules.schedule().subscribe((schedule) => {
      this.loadFailed.set(schedule === null);
      if (schedule !== null) {
        this.schedule.set(schedule);
      }
    });
  }
}
