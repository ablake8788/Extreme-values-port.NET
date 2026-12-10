import { Routes } from '@angular/router';

export const routes: Routes = [
  { path: '', loadComponent: () => import('./analysis/analysis').then(m => m.Analysis), title: 'Analysis · Titanium Analytics' },
  { path: 'history', loadComponent: () => import('./history/history').then(m => m.History), title: 'History · Titanium Analytics' },
  { path: 'about', loadComponent: () => import('./status/status').then(m => m.Status), title: 'About · Titanium Analytics' },
  { path: '**', redirectTo: '' },
];
