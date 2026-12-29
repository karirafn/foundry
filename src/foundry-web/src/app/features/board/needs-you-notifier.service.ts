import { DOCUMENT, DestroyRef, Injectable, Injector, effect, inject, untracked } from '@angular/core';
import { Router } from '@angular/router';
import { BrowserNotificationsService } from '../../core/services/browser-notifications.service';
import { IssueService } from '../issues/issue.service';
import { IssueSummary } from '../issues/issue.model';
import { needsReason } from './board.model';

/** Entries that start needing action this close together share one notification. */
const BATCH_WINDOW_MS = 2000;
const COMBINED_BODY_LINES = 3;

/**
 * One period of an issue needing action. Needs action is fixed per state and every transition sets a new
 * `enteredStateAt`, so the pair names exactly one such period.
 */
function entryKey(issue: IssueSummary): string {
  return `${issue.id}:${issue.enteredStateAt}`;
}

/**
 * Tells the operator, through a browser notification while the dashboard is in a background tab, that an issue
 * started needing them. It keys on `needsAction`, not the Board's Needs you group, which also lists a
 * `review_failed` issue while its automatic retry waits.
 */
@Injectable({ providedIn: 'root' })
export class NeedsYouNotifierService {
  private readonly _issues = inject(IssueService);
  private readonly _notifications = inject(BrowserNotificationsService);
  private readonly _router = inject(Router);
  private readonly _document = inject(DOCUMENT);
  private readonly _injector = inject(Injector);

  private _started = false;
  /** Every entry met since the first load, notified or not; null until that load. */
  private _seen: Set<string> | null = null;
  private readonly _batch: string[] = [];
  private _timer: ReturnType<typeof setTimeout> | null = null;

  constructor() {
    inject(DestroyRef).onDestroy(() => this._clearTimer());
  }

  start(): void {
    if (this._started) {
      return;
    }
    this._started = true;
    effect(
      () => {
        if (this._issues.initialLoading() || this._issues.loadError() !== null) {
          return;
        }
        const issues = this._issues.issues();
        untracked(() => this._observe(issues));
      },
      { injector: this._injector },
    );
  }

  private _observe(issues: readonly IssueSummary[]): void {
    const keys = issues.filter((issue) => issue.needsAction).map(entryKey);
    if (this._seen === null) {
      this._seen = new Set(keys);
      return;
    }
    for (const key of keys) {
      if (this._seen.has(key)) {
        continue;
      }
      this._seen.add(key);
      if (this._mayNotify()) {
        this._enqueue(key);
      }
    }
  }

  private _mayNotify(): boolean {
    return this._document.visibilityState === 'hidden' && this._notifications.state() === 'on';
  }

  private _enqueue(key: string): void {
    this._batch.push(key);
    if (this._timer === null) {
      this._timer = setTimeout(() => this._flush(), BATCH_WINDOW_MS);
    }
  }

  private _flush(): void {
    this._timer = null;
    const keys = this._batch.splice(0);
    const current = new Map(
      this._issues
        .issues()
        .filter((issue) => issue.needsAction)
        .map((issue) => [entryKey(issue), issue] as const),
    );
    const entries = keys.flatMap((key) => {
      const issue = current.get(key);
      return issue === undefined ? [] : [{ key, issue }];
    });
    if (entries.length === 0 || this._document.visibilityState !== 'hidden') {
      return;
    }
    if (entries.length === 1) {
      const { key, issue } = entries[0];
      this._notifications.show({
        title: `#${issue.issueNumber} needs you: ${needsReason(issue)?.label}`,
        body: issue.title,
        tag: key,
        onClick: () => void this._router.navigateByUrl(`/issues/${issue.id}`),
      });
      return;
    }
    this._notifications.show({
      title: `${entries.length} issues need you`,
      body: entries
        .slice(0, COMBINED_BODY_LINES)
        .map(({ issue }) => `#${issue.issueNumber} ${issue.title}`)
        .join('\n'),
      tag: entries
        .map(({ key }) => key)
        .sort()
        .join('|'),
      onClick: () => void this._router.navigateByUrl('/'),
    });
  }

  private _clearTimer(): void {
    if (this._timer !== null) {
      clearTimeout(this._timer);
      this._timer = null;
    }
  }
}
