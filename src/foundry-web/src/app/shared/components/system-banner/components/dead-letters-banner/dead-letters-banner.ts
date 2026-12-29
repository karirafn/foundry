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
import { firstValueFrom } from 'rxjs';
import { SystemSignalRService } from '../../../../../core/services/system-signalr.service';
import { SystemStatusService } from '../../../../../core/services/system-status.service';
import { DeadLettersService } from '../../../../../core/services/dead-letters.service';
import { ToastService } from '../../../../../core/services/toast.service';
import { ConfirmDialogService } from '../../../confirm-dialog/confirm-dialog.service';
import {
  DEAD_LETTERS_NOTIFICATION_CATEGORY,
  SystemNotification,
} from '../../../../../core/models/system-notification.model';

export const DEAD_LETTERS_CLEARED_ANNOUNCEMENT = 'Undelivered events cleared.';
export const REPLAY_FAILED_TOAST = 'Could not replay the undelivered events. Try again.';
export const DISCARD_FAILED_TOAST = 'Could not discard the undelivered events. Try again.';

@Component({
  selector: 'fd-dead-letters-banner',
  standalone: true,
  templateUrl: './dead-letters-banner.html',
  styleUrl: './dead-letters-banner.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class DeadLettersBannerComponent {
  private readonly _systemSignalR = inject(SystemSignalRService);
  // Also seeds the banner from /api/system/status on construction and re-seeds on reconnect. Do not remove.
  private readonly _systemStatus = inject(SystemStatusService);
  private readonly _deadLetters = inject(DeadLettersService);
  private readonly _confirmDialog = inject(ConfirmDialogService);
  private readonly _toast = inject(ToastService);

  private readonly _notification: Signal<SystemNotification | undefined> = computed(() =>
    this._systemSignalR.notifications().find((n) => n.category === DEAD_LETTERS_NOTIFICATION_CATEGORY)
  );

  readonly isVisible: Signal<boolean> = computed(() => !!this._notification());

  /** The server-built copy; the client never formats it. */
  readonly message: Signal<string> = computed(() => this._notification()?.message ?? '');

  private readonly _busy: WritableSignal<boolean> = signal(false);
  /** True while a replay or a discard, including its confirmation, is in progress. */
  readonly busy: Signal<boolean> = this._busy.asReadonly();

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

      this._announcementSignal.set(message !== '' ? message : DEAD_LETTERS_CLEARED_ANNOUNCEMENT);
      // Cleared straight away so a later re-render never re-announces the same message.
      setTimeout(() => this._announcementSignal.set(''), 0);
    });
  }

  async replay(): Promise<void> {
    if (this._busy()) {
      return;
    }
    this._busy.set(true);
    try {
      try {
        await firstValueFrom(this._deadLetters.replay());
      } catch {
        this._toast.show(REPLAY_FAILED_TOAST);
        return;
      }
      await this._refreshQuietly();
    } finally {
      this._busy.set(false);
    }
  }

  async discard(): Promise<void> {
    if (this._busy()) {
      return;
    }
    this._busy.set(true);
    try {
      // A broadcast carries no count, so the dialog names the number read from the server now.
      let count: number;
      try {
        count = (await firstValueFrom(this._systemStatus.refresh())).deadLetterCount ?? 0;
      } catch {
        this._toast.show(DISCARD_FAILED_TOAST);
        return;
      }

      // The refresh has already hidden a banner whose events are gone.
      if (count === 0) {
        return;
      }

      const confirmed = await this._confirmDialog.confirm({
        title: count === 1 ? 'Discard 1 undelivered event?' : `Discard ${count} undelivered events?`,
        message: 'What they would have changed is lost.',
        confirmLabel: 'Discard',
        destructive: true,
      });
      if (!confirmed) {
        return;
      }

      try {
        await firstValueFrom(this._deadLetters.discard());
      } catch {
        this._toast.show(DISCARD_FAILED_TOAST);
        return;
      }
      await this._refreshQuietly();
    } finally {
      this._busy.set(false);
    }
  }

  // The action succeeded and the server broadcasts the change, so a failed read leaves that broadcast to update the banner.
  private async _refreshQuietly(): Promise<void> {
    try {
      await firstValueFrom(this._systemStatus.refresh());
    } catch {
      // Nothing to tell the operator: the action itself succeeded.
    }
  }
}
