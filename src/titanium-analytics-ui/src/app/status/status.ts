import { ChangeDetectionStrategy, Component, OnInit, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../core/api.service';
import { AppInfo } from '../core/models';

/** About this installation: mode, settings files, AI and history status, and what is not in .NET yet. */
@Component({
  selector: 'app-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="card">
      <h2>About this installation</h2>
      @if (info(); as i) {
        <dl>
          <dt>Mode</dt><dd>{{ i.mode === 'server' ? 'Server (login required)' : 'Local (this PC, no login)' }}</dd>
          <dt>.NET runtime</dt><dd>{{ i.runtime }}</dd>
          @if (i.root) { <dt>Settings folder</dt><dd><code>{{ i.root }}</code></dd> }
          @if (i.config_files) { <dt>Settings read</dt><dd>@for (f of i.config_files; track f) { <code>{{ f }}</code><br> } @empty { none (built-in defaults) }</dd> }
          <dt>AI</dt><dd>{{ ai() }}</dd>
          <dt>Report history</dt><dd>{{ history() }}</dd>
        </dl>
        <h3>Not in the .NET version yet</h3>
        <p class="muted">These buttons answer "not in the .NET version yet" (HTTP 501). The original page is at
          <a href="/classic">/classic</a>; see PORTING_STATUS.md.</p>
        <ul>@for (p of i.not_ported; track p) { <li><code>{{ p }}</code></li> }</ul>
      }
    </section>`,
  styles: [`
    .card { background: #fff; border: 1px solid var(--line); border-radius: 8px; padding: 18px 20px; }
    h2 { font: 600 17px var(--display); margin: 0 0 14px; } h3 { font: 600 15px var(--display); margin: 18px 0 6px; }
    dl { display: grid; grid-template-columns: 160px 1fr; gap: 6px 14px; font-size: 13.5px; } dt { font-weight: 600; color: #3a4753; }
    .muted { color: var(--muted); font-size: 13px; } ul { columns: 2; font-size: 13px; }
  `],
})
export class Status implements OnInit {
  private readonly api = inject(ApiService);
  readonly info = signal<AppInfo | null>(null);
  readonly ai = signal('…');
  readonly history = signal('…');

  async ngOnInit(): Promise<void> {
    this.info.set(await firstValueFrom(this.api.appInfo()));
    this.api.aiStatus().subscribe({
      next: s => this.ai.set(s.ai_configured ? `${s.provider === 'azure' ? 'Azure OpenAI' : 'OpenAI'} · ${s.model}` : 'No API key set: built-in wording is used'),
      error: () => this.ai.set('unknown'),
    });
    this.api.historyStatus().subscribe({
      next: s => this.history.set(s.enabled ? `On (${s.auto_save ? 'saves every analysis' : 'saves on "Save to history"'})` : 'Off'),
      error: () => this.history.set('unknown'),
    });
  }
}
