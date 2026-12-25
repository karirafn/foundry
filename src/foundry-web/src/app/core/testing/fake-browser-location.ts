import { Provider } from '@angular/core';
import { BROWSER_LOCATION, BrowserLocation } from '../services/sign-in-redirect.service';

/** Stands in for `window.location`: it records each navigation instead of loading a page. */
export class FakeBrowserLocation implements BrowserLocation {
  readonly assigned: string[] = [];

  constructor(
    public pathname = '/',
    public search = ''
  ) {}

  assign(url: string | URL): void {
    this.assigned.push(String(url));
  }
}

export function provideFakeBrowserLocation(location: FakeBrowserLocation): Provider {
  return { provide: BROWSER_LOCATION, useValue: location };
}
