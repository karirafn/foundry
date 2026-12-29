import { DestroyRef, Injectable, InjectionToken, Signal, WritableSignal, computed, inject, signal } from '@angular/core';

/** A shown notification: the part this service drives. */
export interface NotificationHandle {
  onclick: ((event: Event) => unknown) | null;
  close(): void;
}

/** The browser's Notification API, reduced to what this service uses, so specs can replace it. */
export interface NotificationApi {
  readonly permission: NotificationPermission;
  requestPermission(): Promise<NotificationPermission>;
  create(title: string, options: NotificationOptions): NotificationHandle;
}

function browserNotificationApi(): NotificationApi | null {
  // MDN, Notification API: available only in secure contexts (HTTPS or localhost).
  if (typeof window === 'undefined' || typeof Notification === 'undefined' || !window.isSecureContext) {
    return null;
  }
  return {
    get permission() {
      return Notification.permission;
    },
    requestPermission: () => Notification.requestPermission(),
    create: (title, options) => new Notification(title, options),
  };
}

/** Null when the browser has no Notification API or the page is not a secure context. */
export const NOTIFICATION_API = new InjectionToken<NotificationApi | null>('NotificationApi', {
  providedIn: 'root',
  factory: browserNotificationApi,
});

export const NOTIFICATIONS_STORAGE_KEY = 'foundry.notifications';

/**
 * - `unsupported`: this browser can't show notifications here.
 * - `blocked`: the operator asked for them, but the browser's permission is not granted.
 * - `off` / `on`: the operator's choice, with the permission granted when on.
 */
export type BrowserNotificationsState = 'unsupported' | 'blocked' | 'off' | 'on';

export interface BrowserNotice {
  readonly title: string;
  readonly body: string;
  /** A second notification with the same tag replaces the first without alerting again, in any tab. */
  readonly tag: string;
  readonly onClick?: () => void;
}

function readStoredChoice(): boolean {
  try {
    return localStorage.getItem(NOTIFICATIONS_STORAGE_KEY) === 'on';
  } catch {
    return false;
  }
}

function storeChoice(on: boolean): void {
  try {
    localStorage.setItem(NOTIFICATIONS_STORAGE_KEY, on ? 'on' : 'off');
  } catch {
    // Without storage the in-memory choice lasts until the page reloads.
  }
}

/**
 * The operator's choice to get browser notifications in this browser, and the one way to show one. The choice is
 * per browser, as the permission is, so it lives in `localStorage` rather than on the server.
 */
@Injectable({ providedIn: 'root' })
export class BrowserNotificationsService {
  private readonly _api = inject(NOTIFICATION_API);

  private readonly _unsupported: WritableSignal<boolean> = signal(this._api === null);
  private readonly _stored: WritableSignal<boolean> = signal(readStoredChoice());
  private readonly _permission: WritableSignal<NotificationPermission> = signal(this._api?.permission ?? 'denied');
  /** The operator's last prompt this session was denied or dismissed. */
  private readonly _refused: WritableSignal<boolean> = signal(false);

  readonly state: Signal<BrowserNotificationsState> = computed(() => {
    if (this._unsupported()) {
      return 'unsupported';
    }
    const granted = this._permission() === 'granted';
    if (this._stored() && granted) {
      return 'on';
    }
    if (this._permission() === 'denied' || this._stored() || this._refused()) {
      return 'blocked';
    }
    return 'off';
  });

  constructor() {
    // The operator changes the permission in the browser's site settings, away from the page.
    const refresh = () => this._refreshPermission();
    window.addEventListener('focus', refresh);
    document.addEventListener('visibilitychange', refresh);
    inject(DestroyRef).onDestroy(() => {
      window.removeEventListener('focus', refresh);
      document.removeEventListener('visibilitychange', refresh);
    });
  }

  /** Must run from the operator's own action: browsers ignore or penalise a prompt that is not. */
  async turnOn(): Promise<void> {
    const api = this._api;
    if (api === null || this._unsupported()) {
      return;
    }
    // MDN, Notification.requestPermission(): `default` (a dismissed prompt) is treated as denied.
    const permission = api.permission === 'granted' ? 'granted' : await api.requestPermission();
    this._permission.set(permission);
    if (permission !== 'granted') {
      this._refused.set(true);
      return;
    }
    this._refused.set(false);
    this._setChoice(true);
  }

  turnOff(): void {
    this._refused.set(false);
    this._setChoice(false);
  }

  /** Shows the notice when the operator turned notifications on and the browser allows them; false otherwise. */
  show(notice: BrowserNotice): boolean {
    const api = this._api;
    this._refreshPermission();
    if (api === null || this.state() !== 'on') {
      return false;
    }
    let notification: NotificationHandle;
    try {
      notification = api.create(notice.title, { body: notice.body, tag: notice.tag });
    } catch (error) {
      // MDN, Notification(): the constructor throws a TypeError in nearly all mobile browsers.
      if (error instanceof TypeError) {
        this._unsupported.set(true);
        this._setChoice(false);
        return false;
      }
      throw error;
    }
    notification.onclick = () => {
      window.focus();
      notification.close();
      notice.onClick?.();
    };
    return true;
  }

  private _setChoice(on: boolean): void {
    this._stored.set(on);
    storeChoice(on);
  }

  private _refreshPermission(): void {
    if (this._api !== null) {
      this._permission.set(this._api.permission);
    }
  }
}
