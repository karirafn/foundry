import { Routes } from '@angular/router';
import { setupGuard } from './features/setup/setup.guard';
import { issueQueryGuard } from './features/issue-page/issue-query.guard';
import { ShellComponent } from './shell/shell';

/** The dashboard's pages, rendered inside the shell. */
export const shellRoutes: Routes = [
  {
    path: '',
    pathMatch: 'full',
    canActivate: [issueQueryGuard, setupGuard],
    loadChildren: () =>
      import('./features/board/board.routes').then((m) => m.BOARD_ROUTES),
  },
  {
    path: 'issues',
    canActivate: [issueQueryGuard, setupGuard],
    loadChildren: () =>
      import('./features/issues/issue.routes').then((m) => m.ISSUE_ROUTES),
  },
  {
    path: 'suggestions',
    canActivate: [setupGuard],
    loadChildren: () =>
      import('./features/suggestions/suggestion.routes').then((m) => m.SUGGESTION_ROUTES),
  },
  {
    path: 'statistics',
    canActivate: [setupGuard],
    loadChildren: () =>
      import('./features/statistics/statistics.routes').then((m) => m.STATISTICS_ROUTES),
  },
  {
    path: 'settings',
    canActivate: [setupGuard],
    loadChildren: () =>
      import('./features/settings/settings.routes').then((m) => m.SETTINGS_ROUTES),
  },
  {
    path: 'setup',
    loadChildren: () =>
      import('./features/setup/setup.routes').then((m) => m.SETUP_ROUTES),
  },
];

/**
 * Sign-in sits beside the shell rather than inside it, so it shows no header, banner or overlay and starts no hub
 * connection. It is outside the setup guard too: a fresh install signs in before the setup wizard.
 */
export const routes: Routes = [
  {
    path: 'sign-in',
    loadChildren: () =>
      import('./features/sign-in/sign-in.routes').then((m) => m.SIGN_IN_ROUTES),
  },
  { path: '', component: ShellComponent, children: shellRoutes },
];
