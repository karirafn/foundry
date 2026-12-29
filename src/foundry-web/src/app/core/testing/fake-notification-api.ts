import { Provider } from '@angular/core';
import { NOTIFICATION_API, NotificationApi, NotificationHandle } from '../services/browser-notifications.service';

/** A notification the fake shows; a spec clicks it through `onclick`. */
export class FakeNotification implements NotificationHandle {
  onclick: ((event: Event) => unknown) | null = null;
  closed = false;

  constructor(
    readonly title: string,
    readonly options: NotificationOptions,
  ) {}

  close(): void {
    this.closed = true;
  }
}

/** Stands in for the browser's Notification API, so a spec sets the permission and the prompt's answer by hand. */
export class FakeNotificationApi implements NotificationApi {
  permission: NotificationPermission = 'default';
  /** What the next permission prompt answers; `default` is a dismissed prompt. */
  promptAnswer: NotificationPermission = 'granted';
  prompts = 0;
  /** Set to make the constructor throw, as nearly all mobile browsers do. */
  constructorThrows = false;
  readonly shown: FakeNotification[] = [];

  requestPermission(): Promise<NotificationPermission> {
    this.prompts++;
    if (this.permission === 'default') {
      this.permission = this.promptAnswer;
    }
    return Promise.resolve(this.permission);
  }

  create(title: string, options: NotificationOptions): NotificationHandle {
    if (this.constructorThrows) {
      throw new TypeError("Failed to construct 'Notification': Illegal constructor.");
    }
    const notification = new FakeNotification(title, options);
    this.shown.push(notification);
    return notification;
  }
}

/** Provides the fake, or null for a browser without the API or a page outside a secure context. */
export function provideNotificationApi(api: FakeNotificationApi | null): Provider {
  return { provide: NOTIFICATION_API, useValue: api };
}
