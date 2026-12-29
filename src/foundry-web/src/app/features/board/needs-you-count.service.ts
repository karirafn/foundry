import { Injectable, Signal, computed, inject } from '@angular/core';
import { IssueService } from '../issues/issue.service';
import { groupFor } from './board.model';

/**
 * How many issues the Board lists in Needs you, for the tab title. Repository alerts are not issues, so
 * unlike the Board's own badge they are left out.
 */
@Injectable({ providedIn: 'root' })
export class NeedsYouCountService {
  private readonly _issues = inject(IssueService);

  /** Null until the list has loaded and after a failed load, so no stale number shows. */
  readonly count: Signal<number | null> = computed(() => {
    if (this._issues.initialLoading() || this._issues.loadError() !== null) {
      return null;
    }
    return this._issues.issues().filter((issue) => groupFor(issue) === 'needs').length;
  });
}
