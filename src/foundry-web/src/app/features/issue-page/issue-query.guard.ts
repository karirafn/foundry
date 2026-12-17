import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';

/** The query parameter the side pane once kept its issue in; old bookmarks still carry it. */
export const LEGACY_ISSUE_PARAM = 'issue';

/** Sends a Board or History URL carrying `?issue=<id>` to that issue's page. */
export const issueQueryGuard: CanActivateFn = (route) => {
  const id = route.queryParamMap.get(LEGACY_ISSUE_PARAM);
  return id === null ? true : inject(Router).createUrlTree(['/issues', id]);
};
