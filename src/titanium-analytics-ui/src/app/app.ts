import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';

/** The page frame: Titanium header and three tabs. Analysis is the full analysis page (all reports);
 *  History and About are Angular pages. */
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
  /** true on the Analysis tab ("/"). */
  readonly onAnalysis = () => (this.path() ?? '/').split(/[?#]/)[0].replace(/\/+$/, '') === '';
}
