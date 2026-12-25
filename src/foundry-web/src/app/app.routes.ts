import { Routes } from '@angular/router';
import { setupGuard } from './features/setup/setup.guard';
import { issueQueryGuard } from './features/issue-page/issue-query.guard';

export const routes: Routes = [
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
