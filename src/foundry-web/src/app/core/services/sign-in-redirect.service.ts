import { Injectable, InjectionToken, inject } from '@angular/core';

/** The part of `window.location` the redirect reads and drives; specs replace it. */
export type BrowserLocation = Pick<Location, 'pathname' | 'search' | 'assign'>;

export const BROWSER_LOCATION = new InjectionToken<BrowserLocation>('BrowserLocation', {
  providedIn: 'root',
  factory: () => window.location,
});

export const SIGN_IN_PATH = '/sign-in';

/**
 * Sends the browser to the sign-in page when the Operator Session is missing or expired. It is a full page load, so
 * the app initializer and the hubs start again with the new session afterwards. Many requests fail together when a
 * session expires; only the first one navigates.
 */
@Injectable({ providedIn: 'root' })
export class SignInRedirect {
  private readonly _location = inject(BROWSER_LOCATION);
  private _redirected = false;

  go(): void {
    if (this._redirected || this._location.pathname === SIGN_IN_PATH) {
      return;
    }
    this._redirected = true;
    const returnUrl = this._location.pathname + this._location.search;
    this._location.assign(`${SIGN_IN_PATH}?returnUrl=${encodeURIComponent(returnUrl)}`);
  }
}
