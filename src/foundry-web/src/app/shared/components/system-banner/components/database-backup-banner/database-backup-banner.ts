import {
  ChangeDetectionStrategy,
  Component,
  Signal,
  WritableSignal,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { SystemSignalRService } from '../../../../../core/services/system-signalr.service';
import { SystemStatusService } from '../../../../../core/services/system-status.service';
import {
  DATABASE_BACKUP_NOTIFICATION_CATEGORY,
  SystemNotification,
} from '../../../../../core/models/system-notification.model';

export const DATABASE_BACKUP_CLEARED_ANNOUNCEMENT = 'Database backup warning cleared.';

@Component({
  selector: 'fd-database-backup-banner',
  standalone: true,
  templateUrl: './database-backup-banner.html',
  styleUrl: './database-backup-banner.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DatabaseBackupBannerComponent {
  private readonly _systemSignalR = inject(SystemSignalRService);
  // Injected for its construction side effect: seeds the banner from /api/system/status and re-seeds on reconnect. Do not remove.
  private readonly _systemStatusService = inject(SystemStatusService);

  private readonly _notification: Signal<SystemNotification | undefined> = computed(() =>
    this._systemSignalR.notifications().find((n) => n.category === DATABASE_BACKUP_NOTIFICATION_CATEGORY)
  );

  readonly isVisible: Signal<boolean> = computed(() => !!this._notification());

  /** The server-built copy; the client never formats it. */
  readonly message: Signal<string> = computed(() => this._notification()?.message ?? '');

  /** Visually-hidden one-shot announcement of a change in the banner. */
  private readonly _announcementSignal: WritableSignal<string> = signal('');
  readonly announcement: Signal<string> = this._announcementSignal.asReadonly();

  // Effects cannot read their previous run, so whether the first value was seen is kept here.
  private _seenFirstMessage = false;

  constructor() {
    effect(() => {
      const message = this.message();

      // The first value is the page-load state, which the visible banner already shows.
      if (!this._seenFirstMessage) {
        this._seenFirstMessage = true;
        return;
      }

      this._announcementSignal.set(message !== '' ? message : DATABASE_BACKUP_CLEARED_ANNOUNCEMENT);
      // Cleared straight away so a later re-render never re-announces the same message.
      setTimeout(() => this._announcementSignal.set(''), 0);
    });
  }
}
