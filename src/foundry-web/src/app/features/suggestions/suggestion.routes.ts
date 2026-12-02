import { Routes } from '@angular/router';

export const SUGGESTION_ROUTES: Routes = [
  {
    path: '',
    title: 'Suggestions',
    loadComponent: () =>
      import('./suggestions-page/suggestions-page').then((m) => m.SuggestionsPageComponent),
  },
];
