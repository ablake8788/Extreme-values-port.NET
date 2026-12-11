import { Routes } from '@angular/router';

export const routes: Routes = [
  // Analysis: the full analysis page is shown by the app frame (app.html), so this route has no component.
  { path: '', pathMatch: 'full', children: [], title: 'Analysis · Titanium Analytics' },
  // History: the full history page (tick runs, periods, rebuild a report, summary chart), shown by the app frame.
  { path: 'history', children: [], title: 'History · Titanium Analytics' },
  { path: 'about', loadComponent: () => import('./status/status').then(m => m.Status), title: 'About · Titanium Analytics' },
  { path: '**', redirectTo: '' },
];
