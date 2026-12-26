import { Routes } from '@angular/router';

export const ISSUE_ROUTES: Routes = [
  {
    path: '',
    title: 'History',
    loadComponent: () =>
      import('./history-page/history-page').then((m) => m.HistoryPageComponent),
  },
  {
    path: ':id',
    title: 'Issue',
    loadComponent: () =>
      import('../issue-page/issue-page').then((m) => m.IssuePageComponent),
  },
];
