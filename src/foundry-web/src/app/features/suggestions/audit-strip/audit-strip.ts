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
} from '@angular/core';
import { formatDate } from '@angular/common';
import { RouterLink } from '@angular/router';
import { Subscription } from 'rxjs';
import { improvementWaitReason } from '../../../core/models/improvement-wait-reason';
import { AuditStatusService } from '../../../core/services/audit-status.service';
import { DispatchService } from '../../../core/services/dispatch.service';
import { SettingsService } from '../../../core/services/settings.service';
import { formatElapsed } from '../../../shared/utils/agent-activity-format';
import { getFailureCategoryDisplay } from '../../../shared/utils/failure-category';
import { PaneActivityComponent } from '../../issue-pane/pane-activity/pane-activity';
import { TranscriptLinkComponent } from '../transcript-link/transcript-link';
import { AuditPhaseRailComponent } from './audit-phase-rail/audit-phase-rail';
import {
  AuditPhase,
  CountPart,
  FAILED_PHASE_WORD,
  LastAudit,
  RetrospectiveSchedule,
  countParts,
  currentPhase,
  failedPhase,
  frictionCategoryText,
  sourceUnavailableText,
} from './audit-schedule.model';
import { AuditScheduleService } from './audit-schedule.service';

const ANNOUNCEMENTS: Readonly<Record<AuditPhase, string>> = {
  queued: 'Audit queued',
  preparing: 'Audit preparing',
  running: 'Audit running',
};

const RELATIVE_UNITS: readonly (readonly [Intl.RelativeTimeFormatUnit, number])[] = [
  ['day', 86_400_000],
  ['hour', 3_600_000],
  ['minute', 60_000],
];

/**
 * The audit's status at the top of the Suggestions tab, read from the live audit snapshot: a phase rail
 * while an audit is queued, preparing or running (kept as a record after a failure), then its full outcome,
 * when the next audit is due, whether it waits for a quiet queue, and Run audit now.
 */
@Component({
  selector: 'fd-audit-strip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, PaneActivityComponent, TranscriptLinkComponent, AuditPhaseRailComponent],
  templateUrl: './audit-strip.html',
  styleUrl: './audit-strip.scss',
})
export class AuditStripComponent implements OnInit {
  private readonly _schedules = inject(AuditScheduleService);
  private readonly _status = inject(AuditStatusService);
  private readonly _settings = inject(SettingsService);
  private readonly _dispatch = inject(DispatchService);

  protected readonly schedule: Signal<RetrospectiveSchedule | null> = this._status.schedule;
  protected readonly lastAudit: Signal<LastAudit | null> = this._status.lastAudit;

  /** Epoch milliseconds: ticks each second while an audit is unended, for the live elapsed times, and each minute otherwise, for the relative time. */
  protected readonly now: WritableSignal<number> = signal(Date.now());
  private readonly _currentYear = new Date().getFullYear();

  protected readonly phase: Signal<AuditPhase | null> = computed(() => {
    const last = this.lastAudit();
    return last === null ? null : currentPhase(last);
  });

  protected readonly running: Signal<boolean> = computed(() => this.phase() !== null);

  /** The rail shows while the audit is unended, and stays for a failed audit. */
  protected readonly showRail: Signal<boolean> = computed(
    () => this.running() || this.lastAudit()?.status === 'failed');

  /** True once an audit ended while the strip showed it, so the outcome enters then and not on every load. */
  protected readonly outcomeEnters: WritableSignal<boolean> = signal(false);
  private _sawUnended = false;

  protected readonly ended: Signal<LastAudit | null> = computed(() => {
    const last = this.lastAudit();
    return last !== null && !this.running() ? last : null;
  });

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

  /** Why a queued audit still has no Worker Slot. */
  protected readonly waitReason: Signal<string> = computed(() => {
    const last = this.lastAudit();
    return improvementWaitReason({
      selfImprovementEnabled: this._switchOn(),
      dispatchPaused: this._dispatch.isDispatchPaused(),
      usageLimitResetsAt: this._dispatch.usageLimitResetsAt(),
      pausedHosts: this._dispatch.pausedHosts(),
      sourceHost: last?.sourceHost ?? null,
      waitingSince: last?.startedAt ?? null,
      now: this.now(),
    });
  });

  protected readonly countParts: Signal<readonly CountPart[]> = computed(() => {
    const counts = this.ended()?.counts;
    return counts === undefined || counts === null ? [] : countParts(counts);
  });

  /** The ended audit's run, whose transcript the link opens. */
  protected readonly transcriptRunId: Signal<string | null> = computed(() => {
    const last = this.ended();
    return last !== null && last.endedAt !== null ? last.workerRunId : null;
  });

  /** Count links need the run id state changes record, which audits before the claim was kept lack. */
  protected readonly linkRunId: Signal<string | null> = computed(() => {
    const last = this.ended();
    return last !== null && last.claimedAt !== null ? last.workerRunId : null;
  });

  /** "queued 8m · ran 1m"; null when the audit has no claim time. */
  protected readonly split: Signal<string | null> = computed(() => {
    const last = this.ended();
    if (last === null || last.claimedAt === null || last.endedAt === null) {
      return null;
    }
    const claimed = Date.parse(last.claimedAt);
    const queued = formatElapsed(claimed - Date.parse(last.startedAt));
    const ran = formatElapsed(Date.parse(last.endedAt) - Date.parse(last.runStartedAt ?? last.claimedAt));
    return `queued ${queued} · ran ${ran}`;
  });

  protected readonly failureText: Signal<string | null> = computed(() => {
    const last = this.ended();
    const phase = last === null ? null : failedPhase(last);
    if (last === null || phase === null) {
      return null;
    }
    const category = last.failureCategory;
    const label = category === null ? 'unknown' : (getFailureCategoryDisplay(category)?.label ?? frictionCategoryText(category));
    return `Failed while ${FAILED_PHASE_WORD[phase]} (${label})`;
  });

  protected readonly packetOnlyText: Signal<string | null> = computed(() => {
    const last = this.ended();
    return last !== null && last.status === 'completed' && last.sourceUnavailableReason !== null
      ? `Read the packet only (${sourceUnavailableText(last.sourceUnavailableReason)})`
      : null;
  });

  /** Polite live-region text: changes when the phase changes or the audit ends, never within a phase. */
  protected readonly announcement: Signal<string> = computed(() => {
    const phase = this.phase();
    if (phase !== null) {
      return ANNOUNCEMENTS[phase];
    }
    return this.lastAudit() === null ? '' : 'Audit finished';
  });

  private _runRequest: Subscription | null = null;

  constructor() {
    effect(() => {
      if (this.running()) {
        this._sawUnended = true;
        this.outcomeEnters.set(false);
      } else if (this._sawUnended) {
        this.outcomeEnters.set(true);
      }
    });

    effect((onCleanup) => {
      const period = this.running() ? 1000 : 60_000;
      this.now.set(Date.now());
      const timer = setInterval(() => this.now.set(Date.now()), period);
      onCleanup(() => clearInterval(timer));
    });

    inject(DestroyRef).onDestroy(() => this._runRequest?.unsubscribe());
  }

  ngOnInit(): void {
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
    });
  }

  /** "Dec 7, 12:12", with the year when it is not the current one. */
  protected shortTime(iso: string): string {
    const format = new Date(iso).getFullYear() === this._currentYear ? 'MMM d, HH:mm' : 'MMM d, y, HH:mm';
    return formatDate(iso, format, 'en-US');
  }

  /** "3 hours ago", in the largest whole unit. */
  protected relativeTime(iso: string): string {
    const diff = this.now() - Date.parse(iso);
    const rtf = new Intl.RelativeTimeFormat(undefined, { numeric: 'auto' });
    for (const [unit, ms] of RELATIVE_UNITS) {
      if (Math.abs(diff) >= ms) {
        return rtf.format(-Math.trunc(diff / ms), unit);
      }
    }
    return rtf.format(0, 'minute');
  }

  protected frictionCategory(category: string): string {
    return frictionCategoryText(category);
  }
}
