import { HttpClient } from '@angular/common/http';
import { Injectable, Signal, WritableSignal, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import type {
  LastAudit,
  RetrospectiveSchedule,
} from '../../features/suggestions/audit-strip/audit-schedule.model';
import { SuggestionSignalRService } from './suggestion-signalr.service';

/**
 * The audit schedule and the latest audit's snapshot, kept live: loaded once, replaced by each
 * `AuditUpdated` push, and reloaded after the suggestions hub reconnects, since pushes may have been
 * missed while it was down. A push carries only the audit, so a status change also reloads the schedule:
 * when the next audit is due and whether it waits for a quiet queue follow the audit's start and end.
 */
@Injectable({ providedIn: 'root' })
export class AuditStatusService {
  private readonly _http = inject(HttpClient);
  private readonly _signalR = inject(SuggestionSignalRService);

  private readonly _schedule: WritableSignal<RetrospectiveSchedule | null> = signal(null);
  private readonly _lastAudit: WritableSignal<LastAudit | null> = signal(null);

  /** Null until loaded, or after a load failed. */
  readonly schedule: Signal<RetrospectiveSchedule | null> = this._schedule.asReadonly();
  /** The latest audit; null before the first audit or until anything is known of it. */
  readonly lastAudit: Signal<LastAudit | null> = this._lastAudit.asReadonly();

  constructor() {
    this._signalR.auditUpdated
      .pipe(takeUntilDestroyed())
      .subscribe((audit) => this._applyPush(audit));
    this._signalR.reconnected.pipe(takeUntilDestroyed()).subscribe(() => this._load());
    this._load();
  }

  private _load(): void {
    this._http.get<RetrospectiveSchedule>('/api/retrospective/schedule').subscribe({
      next: (schedule) => {
        this._schedule.set(schedule);
        this._lastAudit.set(schedule.lastAudit);
      },
      error: (err: unknown) => {
        console.error(err);
        this._schedule.set(null);
      },
    });
  }

  private _applyPush(audit: LastAudit): void {
    const statusChanged = this._lastAudit()?.status !== audit.status;
    this._lastAudit.set(audit);
    this._schedule.update((schedule) => (schedule === null ? null : { ...schedule, lastAudit: audit }));
    if (statusChanged) {
      this._load();
    }
  }
}
