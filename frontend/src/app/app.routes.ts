import { Routes } from '@angular/router';

export const routes: Routes = [
  {
    path: '',
    redirectTo: 'draws',
    pathMatch: 'full',
  },
  {
    path: 'draws',
    loadComponent: () =>
      import('./features/draws/draws.component').then(m => m.DrawsComponent),
  },
  {
    path: 'live',
    loadComponent: () =>
      import('./features/live/live.component').then(m => m.LiveComponent),
  },
  {
    path: 'analysis',
    loadComponent: () =>
      import('./features/analysis/analysis.component').then(m => m.AnalysisComponent),
  },
  {
    path: 'system',
    loadComponent: () =>
      import('./features/system/system.component').then(m => m.SystemComponent),
  },
  {
    path: 'mina-system',
    loadComponent: () =>
      import('./features/mina-system/mina-system.component').then(m => m.MinaSystemComponent),
  },
  {
    path: 'oddset',
    loadComponent: () =>
      import('./features/oddset/oddset.component').then(m => m.OddsetComponent),
  },
  {
    path: 'lamna-in/:uid',
    loadComponent: () =>
      import('./features/handin/handin.component').then(m => m.HandinComponent),
  },
  {
    path: 'oddset/dagbok',
    loadComponent: () =>
      import('./features/oddset/oddset-diary.component').then(m => m.OddsetDiaryComponent),
  },
  {
    path: '**',
    redirectTo: 'draws',
  },
];
