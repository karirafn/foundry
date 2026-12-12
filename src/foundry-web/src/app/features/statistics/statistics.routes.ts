import { Routes } from '@angular/router';

export const STATISTICS_ROUTES: Routes = [
  {
    path: '',
    title: 'Statistics',
    loadComponent: () =>
      import('./statistics-page/statistics-page').then((m) => m.StatisticsPageComponent),
  },
];
