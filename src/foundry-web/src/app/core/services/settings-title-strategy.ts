import { Injectable, inject } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { TitleStrategy, RouterStateSnapshot } from '@angular/router';

const SETTINGS_SUFFIX = ' — Foundry Settings';
const APP_SUFFIX = ' — Foundry';
const SETTINGS_URL = /^\/settings(?:[/?#]|$)/;

@Injectable()
export class SettingsTitleStrategy extends TitleStrategy {
  private readonly _title = inject(Title);
  private _pageTitle: string | null = null;
  private _needsYouCount: number | null = null;

  override updateTitle(snapshot: RouterStateSnapshot): void {
    const pageTitle = this.buildTitle(snapshot);
    if (pageTitle !== undefined) {
      const suffix = SETTINGS_URL.test(snapshot.url) ? SETTINGS_SUFFIX : APP_SUFFIX;
      this._pageTitle = `${pageTitle}${suffix}`;
      this._writeTitle();
    }
  }

  /** Prefixes the title with the count of issues that need a person; null or 0 shows none. */
  setNeedsYouCount(count: number | null): void {
    this._needsYouCount = count;
    this._writeTitle();
  }

  private _writeTitle(): void {
    if (this._pageTitle === null) {
      return;
    }
    const count = this._needsYouCount;
    this._title.setTitle(count !== null && count > 0 ? `(${count}) ${this._pageTitle}` : this._pageTitle);
  }
}
