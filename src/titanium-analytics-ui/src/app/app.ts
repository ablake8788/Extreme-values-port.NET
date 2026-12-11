import { Component, computed, effect, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';

/** The page frame: Titanium header and three tabs. Analysis and History are the full pages (all reports and
 *  the history management buttons); About is an Angular page. */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive],
  templateUrl: './app.html',
  styleUrl: './app.scss',
})
export class App {
  private readonly router = inject(Router);
  private readonly path = toSignal(
    this.router.events.pipe(filter(e => e instanceof NavigationEnd), map(e => (e as NavigationEnd).urlAfterRedirects)),
    { initialValue: this.router.url },
  );
  /** Which tab is open: 'analysis' ("/"), 'history' ("/history") or 'other' (About). */
  readonly tab = computed(() => {
    const p = (this.path() ?? '/').split(/[?#]/)[0].replace(/\/+$/, '');
    return p === '' ? 'analysis' : p === '/history' ? 'history' : 'other';
  });
  /** The History page is loaded the first time its tab is opened, then kept. */
  readonly historyOpened = signal(false);
  constructor() {
    effect(() => { if (this.tab() === 'history') this.historyOpened.set(true); });
  }
}
