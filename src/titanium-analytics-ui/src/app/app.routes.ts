import { Routes } from '@angular/router';

export const routes: Routes = [
  // Analysis: the full analysis page is shown by the app frame (app.html), so this route has no component.
  { path: '', pathMatch: 'full', children: [], title: 'Analysis · Titanium Analytics' },
  { path: 'history', loadComponent: () => import('./history/history').then(m => m.History), title: 'History · Titanium Analytics' },
  { path: 'about', loadComponent: () => import('./status/status').then(m => m.Status), title: 'About · Titanium Analytics' },
  { path: '**', redirectTo: '' },
];
